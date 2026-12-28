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
using Microsoft.CodeAnalysis.Operations;
using Routebase.AspNetCore.Analyzers;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Routebase.AspNetCore.CodeFixes;

/// <summary>
/// RBA0001: turns every <c>Results.X(...)</c> return path into <c>TypedResults.X(...)</c>, whose result
/// types describe themselves to the OpenAPI generator. One result type replaces an explicit IResult return
/// type; two to six become <c>Results&lt;T1, …&gt;</c> (in Task or ValueTask when async), because a lambda
/// cannot infer one type from different results. Works for lambdas and for method groups, also in another
/// file. Not offered when a path is no Results call or sits in a helper method, or for more than six result kinds (the largest
/// <c>Results&lt;&gt;</c> has six), when a call has no TypedResults overload of its shape, or when the handler is a
/// method that implements an interface member or is virtual, abstract or an override.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(TypedResultsCodeFixProvider)), Shared]
public sealed class TypedResultsCodeFixProvider : CodeFixProvider
{
    public const string Title = "Use TypedResults";
    private const int MaxResultKinds = 6;
    private static readonly SyntaxAnnotation LeafAnnotation = new("Routebase.TypedResults.Leaf");
    private static readonly SyntaxAnnotation HandlerAnnotation = new("Routebase.TypedResults.Handler");

    public override ImmutableArray<string> FixableDiagnosticIds { get; } = [Descriptors.UndeclaredEndpointResponses.Id];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        foreach (var diagnostic in context.Diagnostics)
        {
            if (await EndpointFix.FindAsync(context.Document, diagnostic.Location.SourceSpan, context.CancellationToken).ConfigureAwait(false) is not { } found
                || Leaves(found.Analysis, found.Model.Compilation) is null)
                continue;
            context.RegisterCodeFix(
                CodeAction.Create(Title, ct => FixAsync(context.Document, diagnostic.Location.SourceSpan, ct), equivalenceKey: nameof(TypedResultsCodeFixProvider)),
                diagnostic);
        }
    }

    /// <summary>The Results calls of every path, or null when the fix does not apply.</summary>
    private static List<InvocationExpressionSyntax>? Leaves(EndpointAnalysis analysis, Compilation compilation)
    {
        if (analysis.HandlerSyntax is not (ParenthesizedLambdaExpressionSyntax or MethodDeclarationSyntax or LocalFunctionStatementSyntax)
            || analysis.Leaves.Count == 0
            || compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Http.TypedResults") is not { } typedResults)
            return null;
        // The return type of a method that implements an interface member or takes part in
        // overriding is a contract; changing it broke the build with CS0738 (measured in Visual Studio).
        if (analysis.HandlerSyntax is MethodDeclarationSyntax method
            && compilation.ContainsSyntaxTree(method.SyntaxTree)
            && compilation.GetSemanticModel(method.SyntaxTree).GetDeclaredSymbol(method) is { } symbol
            && (symbol.IsOverride || symbol.IsVirtual || symbol.IsAbstract || !symbol.ExplicitInterfaceImplementations.IsEmpty || ImplementsInterfaceMember(symbol)))
            return null;
        var calls = new List<InvocationExpressionSyntax>();
        var kinds = new HashSet<string>();
        var anonymous = false;
        foreach (var leaf in analysis.Leaves)
        {
            // A path inside a helper method stays: the helper returns IResult to other callers too.
            if (leaf.Via is not null
                || leaf.Value is not IInvocationOperation { Syntax: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax } syntax } call
                || !SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType, analysis.Invocation.SemanticModel?.Compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Http.Results"))
                || typedResults.GetMembers(call.TargetMethod.Name).IsEmpty)
                return null;
            // A member of the same name is not enough; Results.CreatedAtRoute(string, object,
            // object) has no TypedResults overload of that shape, and the fix was offered and changed nothing.
            if (!compilation.ContainsSyntaxTree(syntax.SyntaxTree)
                || compilation.GetSemanticModel(syntax.SyntaxTree).GetSpeculativeTypeInfo(syntax.SpanStart, ToTypedResults(syntax), SpeculativeBindingOption.BindAsExpression).Type is null or { TypeKind: TypeKind.Error })
                return null;
            calls.Add(syntax);
            kinds.Add(call.TargetMethod.Name + "(" + string.Join(",", call.Arguments.Select(a => ReturnPaths.Unwrap(a.Value).Type?.ToDisplayString())) + ")");
            anonymous |= call.Arguments.Any(a => ReturnPaths.Unwrap(a.Value).Type is INamedTypeSymbol { IsAnonymousType: true });
        }
        // A return type cannot name an anonymous type; such a handler needs Extract record first.
        var needsReturnType = analysis.HandlerSyntax is not ParenthesizedLambdaExpressionSyntax { ReturnType: null } || kinds.Count > 1;
        return kinds.Count <= MaxResultKinds && !(anonymous && needsReturnType) ? calls : null;
    }

    private static bool ImplementsInterfaceMember(IMethodSymbol method) =>
        method.ContainingType.AllInterfaces.Any(i => i.GetMembers().OfType<IMethodSymbol>().Any(member =>
            SymbolEqualityComparer.Default.Equals(method.ContainingType.FindImplementationForInterfaceMember(member), method)));

    private static async Task<Solution> FixAsync(Document document, Microsoft.CodeAnalysis.Text.TextSpan span, CancellationToken cancellationToken)
    {
        var solution = document.Project.Solution;
        if (await EndpointFix.FindAsync(document, span, cancellationToken).ConfigureAwait(false) is not { } found
            || Leaves(found.Analysis, found.Model.Compilation) is not { } leaves
            || solution.GetDocument(found.Analysis.HandlerSyntax!.SyntaxTree) is not { } handlerDocument)
            return solution;

        // 1. Results.X(...) → TypedResults.X(...), with the handler and the calls marked.
        var root = await handlerDocument.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false);
        var handler = found.Analysis.HandlerSyntax;
        var nodes = leaves.Cast<SyntaxNode>().Append(handler);
        root = root!.ReplaceNodes(nodes, (original, rewritten) => original == handler
            ? rewritten.WithAdditionalAnnotations(HandlerAnnotation)
            : ToTypedResults((InvocationExpressionSyntax)rewritten).WithAdditionalAnnotations(LeafAnnotation));
        var rewrittenDocument = handlerDocument.WithSyntaxRoot(root);
        root = (await rewrittenDocument.GetSyntaxRootAsync(cancellationToken).ConfigureAwait(false))!;

        // 2. Read the result types the TypedResults calls now have.
        var model = await rewrittenDocument.GetSemanticModelAsync(cancellationToken).ConfigureAwait(false);
        var types = new List<ITypeSymbol>();
        foreach (var leaf in root.GetAnnotatedNodes(LeafAnnotation))
        {
            if (model!.GetTypeInfo(leaf, cancellationToken).Type is not { TypeKind: not TypeKind.Error } type)
                return solution;
            if (!types.Contains(type, SymbolEqualityComparer.Default))
                types.Add(type);
        }

        // 3. The return type: needed for a method, for a lambda that already names one, and for several kinds.
        var handlerNode = root.GetAnnotatedNodes(HandlerAnnotation).Single();
        var declared = handlerNode switch
        {
            ParenthesizedLambdaExpressionSyntax lambda => lambda.ReturnType,
            MethodDeclarationSyntax method => method.ReturnType,
            LocalFunctionStatementSyntax local => local.ReturnType,
            _ => null,
        };
        if (declared is not null || types.Count > 1)
        {
            var isAsync = handlerNode.ChildTokens().Any(t => t.IsKind(SyntaxKind.AsyncKeyword))
                || handlerNode is ParenthesizedLambdaExpressionSyntax { AsyncKeyword.RawKind: (int)SyntaxKind.AsyncKeyword };
            var returnType = ReturnType(types, isAsync, declared, model!, cancellationToken);
            root = root.ReplaceNode(handlerNode, handlerNode switch
            {
                ParenthesizedLambdaExpressionSyntax lambda => lambda.WithReturnType(returnType.WithTrailingTrivia(Space)),
                MethodDeclarationSyntax method => method.WithReturnType(returnType.WithTriviaFrom(method.ReturnType)),
                LocalFunctionStatementSyntax local => local.WithReturnType(returnType.WithTriviaFrom(local.ReturnType)),
                _ => handlerNode,
            });
            rewrittenDocument = rewrittenDocument.WithSyntaxRoot(root);
        }

        rewrittenDocument = await FixSyntax.CleanupAsync(rewrittenDocument, cancellationToken).ConfigureAwait(false);
        return rewrittenDocument.Project.Solution;
    }

    /// <summary><c>Results.Ok(x)</c> → <c>TypedResults.Ok(x)</c>, also when <c>Results</c> is qualified.</summary>
    private static InvocationExpressionSyntax ToTypedResults(InvocationExpressionSyntax call)
    {
        var member = (MemberAccessExpressionSyntax)call.Expression;
        ExpressionSyntax receiver = member.Expression switch
        {
            IdentifierNameSyntax name => name.WithIdentifier(Identifier(name.Identifier.LeadingTrivia, "TypedResults", name.Identifier.TrailingTrivia)),
            MemberAccessExpressionSyntax qualified => qualified.WithName(IdentifierName("TypedResults")),
            AliasQualifiedNameSyntax alias => alias.WithName(IdentifierName("TypedResults")),
            QualifiedNameSyntax qualified => qualified.WithRight(IdentifierName("TypedResults")),
            var other => other,
        };
        return call.WithExpression(member.WithExpression(receiver));
    }

    private static TypeSyntax ReturnType(List<ITypeSymbol> types, bool isAsync, TypeSyntax? declared, SemanticModel model, CancellationToken cancellationToken)
    {
        var result = types.Count == 1
            ? FixSyntax.Type(types[0])
            : FixSyntax.Type("global::Microsoft.AspNetCore.Http.HttpResults.Results<"
                + string.Join(", ", types.Select(t => t.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat))) + ">");
        if (!isAsync)
            return result;
        // Keep Task or ValueTask as declared; a lambda without a declared type gets Task.
        var wrapper = declared is null ? null : model.GetTypeInfo(declared, cancellationToken).Type as INamedTypeSymbol;
        var wrapperName = wrapper is { IsGenericType: true }
            ? wrapper.OriginalDefinition.ContainingNamespace.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + "." + wrapper.Name
            : "global::System.Threading.Tasks.Task";
        return FixSyntax.Type(wrapperName + "<" + result.ToString() + ">");
    }
}
