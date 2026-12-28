using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using Routebase.AspNetCore.Analyzers;

namespace Routebase.AspNetCore.CodeFixes;

/// <summary>Finds the endpoint an RBA0001 diagnostic points at and analyzes it again.</summary>
internal static class EndpointFix
{
    public static async Task<(EndpointAnalysis Analysis, InvocationExpressionSyntax Syntax, SemanticModel Model)?> FindAsync(Document document, Microsoft.CodeAnalysis.Text.TextSpan span, CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || model is null || KnownSymbols.Create(model.Compilation) is not { } known)
            return null;
        var invocation = root.FindNode(span, getInnermostNodeForTie: true).AncestorsAndSelf().OfType<InvocationExpressionSyntax>().FirstOrDefault();
        return Analyze(invocation, model, known, cancellationToken);
    }

    /// <summary>The same for the Map call marked with <paramref name="annotation"/>, which survives edits of
    /// the document (Fix All applies one endpoint after the other).</summary>
    public static async Task<(EndpointAnalysis Analysis, InvocationExpressionSyntax Syntax, SemanticModel Model)?> FindAsync(Document document, SyntaxAnnotation annotation, CancellationToken cancellationToken)
    {
        var root = await document.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var model = await document.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        if (root is null || model is null || KnownSymbols.Create(model.Compilation) is not { } known)
            return null;
        return Analyze(root.GetAnnotatedNodes(annotation).OfType<InvocationExpressionSyntax>().FirstOrDefault(), model, known, cancellationToken);
    }

    private static (EndpointAnalysis Analysis, InvocationExpressionSyntax Syntax, SemanticModel Model)? Analyze(InvocationExpressionSyntax? invocation, SemanticModel model, KnownSymbols known, CancellationToken cancellationToken)
    {
        if (invocation is null || model.GetOperation(invocation, cancellationToken) is not IInvocationOperation operation)
            return null;
        var analysis = EndpointInference.Analyze(operation, known,
            tree => tree == model.SyntaxTree ? model : model.Compilation.GetSemanticModel(tree), cancellationToken);
        return analysis is { IsUndeclared: true } ? (analysis, invocation, model) : null;
    }
}
