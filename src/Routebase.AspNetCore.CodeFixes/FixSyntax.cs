using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Editing;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Simplification;
using Routebase.AspNetCore.Analyzers;

namespace Routebase.AspNetCore.CodeFixes;

/// <summary>Syntax helpers shared by the fixes: fully qualified names the simplifier shortens and imports.</summary>
internal static class FixSyntax
{
    public static TypeSyntax Type(ITypeSymbol type) => Annotate(SyntaxFactory.ParseTypeName(type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));

    public static TypeSyntax Type(string fullyQualified) => Annotate(SyntaxFactory.ParseTypeName(fullyQualified));

    public static T Annotate<T>(T node) where T : SyntaxNode =>
        node.WithAdditionalAnnotations(Simplifier.Annotation, Simplifier.AddImportsAnnotation);

    /// <summary><c>StatusCodes.Status404NotFound</c> for a known code, else the number.</summary>
    public static ExpressionSyntax Status(int status, Compilation compilation)
    {
        var field = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Http.StatusCodes")?.GetMembers()
            .OfType<IFieldSymbol>()
            .FirstOrDefault(f => f.HasConstantValue && f.ConstantValue is int value && value == status);
        return field is null
            ? SyntaxFactory.LiteralExpression(SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(status))
            : Annotate(SyntaxFactory.ParseExpression("global::Microsoft.AspNetCore.Http.StatusCodes." + field.Name));
    }

    /// <summary>The line ending the document already uses.</summary>
    public static SyntaxTrivia EndOfLine(SyntaxNode root) =>
        root.DescendantTrivia().FirstOrDefault(t => t.IsKind(SyntaxKind.EndOfLineTrivia)) is { } eol && eol.IsKind(SyntaxKind.EndOfLineTrivia)
            ? eol
            : SyntaxFactory.CarriageReturnLineFeed;

    /// <summary>The whitespace in front of the first token of the line the node starts on.</summary>
    public static SyntaxTrivia Indentation(SyntaxNode node)
    {
        var line = node.SyntaxTree.GetText().Lines.GetLineFromPosition(node.SpanStart);
        var text = line.ToString();
        return SyntaxFactory.Whitespace(text.Substring(0, text.Length - text.TrimStart().Length));
    }

    /// <summary>Adds the imports the annotated names need, then shortens and formats them.</summary>
    public static async Task<Document> CleanupAsync(Document document, CancellationToken cancellationToken)
    {
        document = await ImportAdder.AddImportsAsync(document, Simplifier.AddImportsAnnotation, cancellationToken: cancellationToken).ConfigureAwait(false);
        document = await Simplifier.ReduceAsync(document, Simplifier.Annotation, cancellationToken: cancellationToken).ConfigureAwait(false);
        return await Formatter.FormatAsync(document, Formatter.Annotation, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public static InferredResponse[] Ordered(System.Collections.Generic.IEnumerable<InferredResponse> responses) =>
        responses.OrderBy(r => r.Status).ToArray();
}
