using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Routebase.AspNetCore.Analyzers;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Routebase.AspNetCore.CodeFixes;

/// <summary>RBA0002: adds one [ProducesResponseType] per status code the action returns, read from its
/// <c>Ok(x)</c>, <c>NotFound()</c>, <c>CreatedAtAction(…, x)</c> and similar calls. Error codes without a
/// body stay without a type, because an [ApiController] describes them as ProblemDetails. Not offered when a
/// path is no such call.</summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ProducesResponseTypeCodeFixProvider)), Shared]
public sealed class ProducesResponseTypeCodeFixProvider : CodeFixProvider
{
    public const string Title = "Declare responses with ProducesResponseType";

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = [Descriptors.UndeclaredActionResponses.Id];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        foreach (var diagnostic in context.Diagnostics)
        {
            if (await FindAsync(context.Document, diagnostic.Location.SourceSpan, context.CancellationToken).ConfigureAwait(false) is null)
                continue;
            context.RegisterCodeFix(CodeAction.Create(Title, ct => FixAsync(context.Document, diagnostic.Location.SourceSpan, ct), equivalenceKey: nameof(ProducesResponseTypeCodeFixProvider)), diagnostic);
        }
    }

    private static async Task<(MethodDeclarationSyntax Method, InferredResponse[] Responses, Compilation Compilation)?> FindAsync(Document document, Microsoft.CodeAnalysis.Text.TextSpan span, CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root?.FindToken(span.Start).Parent?.AncestorsAndSelf().OfType<MethodDeclarationSyntax>().FirstOrDefault() is not { } method
            || model is null
            || KnownSymbols.Create(model.Compilation) is not { } known
            || model.GetDeclaredSymbol(method, cancellationToken) is not { } symbol
            || !ControllerInference.IsUndeclaredAction(symbol, known)
            || ReturnPaths.Combine(ControllerInference.Leaves(symbol, known, model, cancellationToken)) is not { } responses)
            return null;
        return (method, FixSyntax.Ordered(responses), model.Compilation);
    }

    private static async Task<Document> FixAsync(Document document, Microsoft.CodeAnalysis.Text.TextSpan span, CancellationToken cancellationToken)
    {
        if (await FindAsync(document, span, cancellationToken).ConfigureAwait(false) is not { } found)
            return document;
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var method = found.Method;
        var eol = FixSyntax.EndOfLine(root!);
        var indent = FixSyntax.Indentation(method.AttributeLists.Count > 0 ? method.AttributeLists[0] : method);

        var lists = found.Responses
            .Select(r => AttributeList(SingletonSeparatedList(Attribute(r, found.Compilation))).WithLeadingTrivia(indent).WithTrailingTrivia(eol))
            .ToList();
        MethodDeclarationSyntax updated;
        if (method.AttributeLists.Count == 0)
        {
            lists[0] = lists[0].WithLeadingTrivia(method.GetLeadingTrivia());
            updated = method.WithLeadingTrivia(indent).WithAttributeLists(List(lists));
        }
        else
        {
            updated = method.WithAttributeLists(method.AttributeLists.AddRange(lists));
        }
        return await FixSyntax.CleanupAsync(document.WithSyntaxRoot(root!.ReplaceNode(method, updated)), cancellationToken).ConfigureAwait(false);
    }

    private static AttributeSyntax Attribute(InferredResponse response, Compilation compilation)
    {
        var bodyType = response.Kind switch
        {
            ResponseKind.Body => response.Type!.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            ResponseKind.ValidationProblem => "global::Microsoft.AspNetCore.Mvc.ValidationProblemDetails",
            _ => null,
        };
        NameSyntax name = bodyType is null
            ? FixSyntax.Annotate(ParseName("global::Microsoft.AspNetCore.Mvc.ProducesResponseType"))
            : FixSyntax.Annotate(ParseName($"global::Microsoft.AspNetCore.Mvc.ProducesResponseType<{bodyType}>"));
        return SyntaxFactory.Attribute(name, AttributeArgumentList(SingletonSeparatedList(AttributeArgument(FixSyntax.Status(response.Status, compilation)))));
    }
}
