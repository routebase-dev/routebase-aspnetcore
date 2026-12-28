using System.Collections.Generic;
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

/// <summary>RBA0001: appends the inferred responses to the endpoint's chain as Produces calls, one line
/// each. Offered when every return path is known, which is the case when the diagnostic shows only because
/// the inference is off or Microsoft's RDG runs.</summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(ProducesCodeFixProvider)), Shared]
public sealed class ProducesCodeFixProvider : CodeFixProvider
{
    public const string Title = "Declare responses with Produces";

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = [Descriptors.UndeclaredEndpointResponses.Id];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        foreach (var diagnostic in context.Diagnostics)
        {
            if (await EndpointFix.FindAsync(context.Document, diagnostic.Location.SourceSpan, context.CancellationToken).ConfigureAwait(false) is not { Analysis.Responses: { } } found)
                continue;
            context.RegisterCodeFix(CodeAction.Create(Title, ct => FixAsync(context.Document, diagnostic.Location.SourceSpan, ct), equivalenceKey: nameof(ProducesCodeFixProvider)), diagnostic);
        }
    }

    private static async Task<Document> FixAsync(Document document, Microsoft.CodeAnalysis.Text.TextSpan span, CancellationToken cancellationToken)
    {
        if (await EndpointFix.FindAsync(document, span, cancellationToken).ConfigureAwait(false) is not { Analysis.Responses: { } responses } found)
            return document;
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var outer = Outermost(found.Syntax);
        var eol = FixSyntax.EndOfLine(root!);
        var indent = Whitespace(FixSyntax.Indentation(outer).ToString() + "    ");

        ExpressionSyntax chain = outer.WithoutTrailingTrivia();
        foreach (var response in FixSyntax.Ordered(responses))
        {
            var (name, arguments) = Call(response, found.Model.Compilation);
            chain = InvocationExpression(
                MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, chain, Token(SyntaxKind.DotToken).WithLeadingTrivia(eol, indent), name),
                ArgumentList(SeparatedList(arguments.Select(Argument))));
        }
        chain = chain.WithTrailingTrivia(outer.GetTrailingTrivia());
        return await FixSyntax.CleanupAsync(document.WithSyntaxRoot(root!.ReplaceNode(outer, chain)), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The last call of the fluent chain that starts with the Map call.</summary>
    private static ExpressionSyntax Outermost(InvocationExpressionSyntax map)
    {
        ExpressionSyntax current = map;
        while (current.Parent is MemberAccessExpressionSyntax member && member.Expression == current && member.Parent is InvocationExpressionSyntax call)
            current = call;
        return current;
    }

    private static (SimpleNameSyntax Name, IReadOnlyList<ExpressionSyntax> Arguments) Call(InferredResponse response, Compilation compilation)
    {
        var status = FixSyntax.Status(response.Status, compilation);
        return response.Kind switch
        {
            ResponseKind.Body => (GenericName(Identifier("Produces"), TypeArgumentList(SingletonSeparatedList(FixSyntax.Type(response.Type!)))),
                response.Status == 200 ? [] : [status]),
            ResponseKind.NoBody => (IdentifierName("Produces"), [status]),
            ResponseKind.Problem => (IdentifierName("ProducesProblem"), [status]),
            _ => (IdentifierName("ProducesValidationProblem"), response.Status == 400 ? [] : [status]),
        };
    }
}
