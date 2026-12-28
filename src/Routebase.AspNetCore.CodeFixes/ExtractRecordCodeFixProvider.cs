using System.Collections.Generic;
using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Simplification;
using Routebase.AspNetCore.Analyzers;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Routebase.AspNetCore.CodeFixes;

/// <summary>
/// RBA0001: an endpoint that returns <c>Results.Json(new { status = "ok" })</c> cannot be described,
/// because generated code cannot name an anonymous type. The fix declares a positional record per shape,
/// named after the route (<c>GET /health</c> gives <c>HealthResponse</c>), and creates it with named
/// arguments in place of the anonymous object. The record keeps the member names as written, so the JSON
/// stays the same under any naming policy. After the fix the response inference describes the path.
/// Offered when a path passes an anonymous object whose members all have nameable types, in a handler of
/// the same file.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ExtractRecordCodeFixProvider)), Shared]
public sealed class ExtractRecordCodeFixProvider : CodeFixProvider
{
    public const string Title = "Extract a record for the anonymous response";
    private static readonly SyntaxAnnotation Target = new("Routebase.ExtractRecord.Target");

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = [Descriptors.UndeclaredEndpointResponses.Id];

    public override FixAllProvider GetFixAllProvider() => SequentialFixAll.Instance;

    /// <summary>Fixes the documents of the scope one after the other, each in the solution the
    /// previous ones produced, so a record name another file just declared counts as taken. The
    /// document-based provider fixed every file against the original solution, and two files with
    /// <c>/v1/status</c> and <c>/v2/status</c> both declared <c>StatusResponse</c> (CS0101).</summary>
    private sealed class SequentialFixAll : FixAllProvider
    {
        public static readonly SequentialFixAll Instance = new();

        public override IEnumerable<FixAllScope> GetSupportedFixAllScopes() => [FixAllScope.Document, FixAllScope.Project, FixAllScope.Solution];

        public override Task<CodeAction?> GetFixAsync(FixAllContext context)
        {
            var documents = (context.Scope switch
            {
                FixAllScope.Document => context.Document is { } document ? [document] : [],
                FixAllScope.Project => context.Project.Documents,
                FixAllScope.Solution => context.Solution.Projects.SelectMany(p => p.Documents),
                _ => [],
            }).OrderBy(d => d.FilePath ?? d.Name, System.StringComparer.Ordinal).ThenBy(d => d.Name, System.StringComparer.Ordinal).ToList();
            return Task.FromResult<CodeAction?>(CodeAction.Create(Title, async ct =>
            {
                var solution = context.Solution;
                foreach (var original in documents)
                {
                    var diagnostics = await context.GetDocumentDiagnosticsAsync(original).ConfigureAwait(false);
                    if (diagnostics.IsEmpty || solution.GetDocument(original.Id) is not { } current)
                        continue;
                    solution = (await FixDocumentAsync(current, diagnostics, ct).ConfigureAwait(false)).Project.Solution;
                }
                return solution;
            }, equivalenceKey: context.CodeActionEquivalenceKey));
        }
    }

    /// <summary>Applies one endpoint after the other, so record names stay unique and match the result of
    /// fixing the endpoints one by one.</summary>
    private static async Task<Document> FixDocumentAsync(Document document, ImmutableArray<Diagnostic> diagnostics, CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null)
            return document;
        var annotations = new List<SyntaxAnnotation>();
        var targets = new Dictionary<SyntaxNode, SyntaxAnnotation>();
        foreach (var diagnostic in diagnostics.OrderBy(d => d.Location.SourceSpan.Start))
        {
            if (MapCall(root, diagnostic.Location.SourceSpan) is { } call && !targets.ContainsKey(call))
            {
                var annotation = new SyntaxAnnotation("Routebase.ExtractRecord.FixAll");
                targets[call] = annotation;
                annotations.Add(annotation);
            }
        }
        document = document.WithSyntaxRoot(root.ReplaceNodes(targets.Keys, (original, rewritten) => rewritten.WithAdditionalAnnotations(targets[original])));
        foreach (var annotation in annotations)
            document = await ApplyAsync(document, annotation, cancellationToken).ConfigureAwait(false);
        return document;
    }

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        foreach (var diagnostic in context.Diagnostics)
        {
            if (await EndpointFix.FindAsync(context.Document, diagnostic.Location.SourceSpan, context.CancellationToken).ConfigureAwait(false) is not { } found
                || Candidates(found.Analysis, found.Syntax, found.Model.Compilation).Count == 0)
                continue;
            context.RegisterCodeFix(CodeAction.Create(Title, ct => FixAsync(context.Document, diagnostic.Location.SourceSpan, ct), equivalenceKey: nameof(ExtractRecordCodeFixProvider)), diagnostic);
        }
    }

    private static InvocationExpressionSyntax? MapCall(SyntaxNode root, Microsoft.CodeAnalysis.Text.TextSpan span) =>
        root.FindNode(span, getInnermostNodeForTie: true).AncestorsAndSelf().OfType<InvocationExpressionSyntax>().FirstOrDefault();

    private static async Task<Document> FixAsync(Document document, Microsoft.CodeAnalysis.Text.TextSpan span, CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || MapCall(root, span) is not { } call)
            return document;
        return await ApplyAsync(document.WithSyntaxRoot(root.ReplaceNode(call, call.WithAdditionalAnnotations(Target))), Target, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>An anonymous object a known Results call returns, with the status code of that call.</summary>
    private sealed record Candidate(IAnonymousObjectCreationOperation Creation, AnonymousObjectCreationExpressionSyntax Syntax, int Status);

    private static List<Candidate> Candidates(EndpointAnalysis analysis, InvocationExpressionSyntax map, Compilation compilation)
    {
        var candidates = new List<Candidate>();
        if (analysis.HandlerSyntax is null || analysis.HandlerSyntax.SyntaxTree != map.SyntaxTree || KnownSymbols.Create(compilation) is not { } known)
            return candidates;
        foreach (var leaf in analysis.Leaves)
        {
            if (leaf.Response is not null || leaf.Via is not null || leaf.Value is not IInvocationOperation call
                || EndpointInference.BodyStatus(call, known) is not { } status)
                continue;
            var value = ReturnPaths.Argument(call, "value", "data", "error");
            if (value is IAnonymousObjectCreationOperation { Syntax: AnonymousObjectCreationExpressionSyntax syntax } creation
                && creation.Type is INamedTypeSymbol type
                && type.GetMembers().OfType<IPropertySymbol>().All(p => ReturnPaths.IsNameable(p.Type)))
                candidates.Add(new Candidate(creation, syntax, status));
        }
        return candidates;
    }

    private static async Task<Document> ApplyAsync(Document document, SyntaxAnnotation target, CancellationToken cancellationToken)
    {
        if (await EndpointFix.FindAsync(document, target, cancellationToken).ConfigureAwait(false) is not { } found)
            return document;
        var candidates = Candidates(found.Analysis, found.Syntax, found.Model.Compilation);
        if (candidates.Count == 0)
            return document;
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var baseName = BaseName(found.Analysis.Route);
        var taken = new HashSet<string>(found.Model.Compilation.GetSymbolsWithName(_ => true, SymbolFilter.Type).Select(t => t.Name));

        // One record per shape: the members with their types, in order.
        var shapes = new List<(string Key, string Name, IPropertySymbol[] Members)>();
        var replacements = new Dictionary<SyntaxNode, SyntaxNode>();
        foreach (var candidate in candidates)
        {
            var members = ((INamedTypeSymbol)candidate.Creation.Type!).GetMembers().OfType<IPropertySymbol>().ToArray();
            var key = string.Join(",", members.Select(m => m.Name + ":" + m.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));
            var shape = shapes.FirstOrDefault(s => s.Key == key);
            if (shape.Name is null)
            {
                shape = (key, Unique(shapes.Count == 0 ? baseName + "Response" : baseName + candidate.Status + "Response", taken), members);
                taken.Add(shape.Name);
                shapes.Add(shape);
            }
            replacements[candidate.Syntax] = Creation(candidate.Syntax, shape.Name, members);
        }

        // The records go to the end of the Map call's namespace, or of the file when it has none (after
        // top-level statements, where C# allows type declarations).
        var container = found.Syntax.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().FirstOrDefault();
        var records = Spaced(shapes.Select(s => Record(s.Name, s.Members)).ToArray(),
            container?.Members.LastOrDefault() ?? ((CompilationUnitSyntax)root!).Members.LastOrDefault(), FixSyntax.EndOfLine(root!));
        var nodes = replacements.Keys.Concat(container is null ? [] : [container]);
        root = root!.ReplaceNodes(nodes, (original, rewritten) => original == container
            ? ((BaseNamespaceDeclarationSyntax)rewritten).WithMembers(((BaseNamespaceDeclarationSyntax)rewritten).Members.AddRange(records))
            : replacements[original]);
        if (container is null && root is CompilationUnitSyntax unit)
            root = unit.WithMembers(unit.Members.AddRange(records));
        return await FixSyntax.CleanupAsync(document.WithSyntaxRoot(root), cancellationToken).ConfigureAwait(false);
    }

    /// <summary><c>new HealthResponse(status: "ok")</c> in place of <c>new { status = "ok" }</c>, keeping
    /// the line breaks of an object written over several lines; the formatter evens out the spaces.</summary>
    private static ExpressionSyntax Creation(AnonymousObjectCreationExpressionSyntax anonymous, string name, IPropertySymbol[] members)
    {
        var initializers = anonymous.Initializers;
        var arguments = initializers.Select((initializer, i) =>
            Argument(initializer.Expression.WithoutTrivia())
                .WithNameColon(NameColon(IdentifierName(Escape(members[i].Name))))
                .WithLeadingTrivia(initializer.GetLeadingTrivia())).ToList();
        var separators = initializers.GetSeparators().Take(initializers.Count - 1).ToList();
        // A trailing comma is not allowed in an argument list; its line break moves to the last argument.
        if (initializers.SeparatorCount == initializers.Count && initializers.Count > 0)
            arguments[arguments.Count - 1] = arguments[arguments.Count - 1].WithTrailingTrivia(initializers.GetSeparator(initializers.Count - 1).TrailingTrivia);
        var list = ArgumentList(
            Token(anonymous.OpenBraceToken.LeadingTrivia, SyntaxKind.OpenParenToken, anonymous.OpenBraceToken.TrailingTrivia),
            SeparatedList(arguments, separators),
            Token(anonymous.CloseBraceToken.LeadingTrivia, SyntaxKind.CloseParenToken, anonymous.CloseBraceToken.TrailingTrivia));
        return ObjectCreationExpression(Token(SyntaxKind.NewKeyword).WithTrailingTrivia(Space), IdentifierName(name), list, null)
            .WithLeadingTrivia(anonymous.GetLeadingTrivia())
            .WithAdditionalAnnotations(Formatter.Annotation);
    }

    /// <summary>Line breaks as the file has them: a blank line after a type with a body or a statement,
    /// none between one-line records, and the file keeps or lacks its final line break.</summary>
    private static MemberDeclarationSyntax[] Spaced(MemberDeclarationSyntax[] records, MemberDeclarationSyntax? last, SyntaxTrivia eol)
    {
        var endsWithBreak = last is null || last.GetTrailingTrivia().Any(t => t.IsKind(SyntaxKind.EndOfLineTrivia));
        var afterBody = last is not null && !(last is RecordDeclarationSyntax record && record.SemicolonToken.IsKind(SyntaxKind.SemicolonToken));
        for (var i = 0; i < records.Length; i++)
        {
            var leading = new List<SyntaxTrivia>();
            if (!endsWithBreak)
                leading.Add(eol);
            if (i == 0 && afterBody)
                leading.Add(eol);
            records[i] = records[i].WithLeadingTrivia(leading).WithTrailingTrivia(endsWithBreak ? TriviaList(eol) : TriviaList());
        }
        return records;
    }

    private static MemberDeclarationSyntax Record(string name, IPropertySymbol[] members)
    {
        var parameters = string.Join(", ", members.Select(m =>
            m.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier))
            + " " + Escape(m.Name)));
        var record = (MemberDeclarationSyntax)ParseMemberDeclaration($"public record {name}({parameters});")!;
        return record.WithAdditionalAnnotations(Simplifier.Annotation, Simplifier.AddImportsAnnotation, Formatter.Annotation);
    }

    /// <summary><c>GET /v2/status/probe</c> gives <c>StatusProbe</c>: the literal segments without route
    /// parameters and version segments, in PascalCase; <c>/</c> gives <c>Root</c>.</summary>
    internal static string BaseName(string? route)
    {
        var name = new StringBuilder();
        foreach (var segment in (route ?? "").Split('/'))
        {
            if (segment.Length == 0 || segment.StartsWith("{") || (segment.Length > 1 && segment[0] == 'v' && segment.Skip(1).All(char.IsDigit)))
                continue;
            foreach (var word in segment.Split(['-', '_', '.'], System.StringSplitOptions.RemoveEmptyEntries))
            {
                var letters = new string(word.Where(char.IsLetterOrDigit).ToArray());
                if (letters.Length > 0)
                    name.Append(char.ToUpperInvariant(letters[0])).Append(letters.Substring(1));
            }
        }
        if (name.Length == 0)
            return "Root";
        return char.IsDigit(name[0]) ? "Endpoint" + name : name.ToString();
    }

    private static string Unique(string name, HashSet<string> taken)
    {
        var candidate = name;
        for (var i = 2; taken.Contains(candidate); i++)
            candidate = name + i;
        return candidate;
    }

    private static string Escape(string name) => SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;
}
