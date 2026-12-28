using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Routebase.AspNetCore.Analyzers;

/// <summary>RBA0001: a minimal API endpoint returns untyped IResult, declares no responses, and the response
/// inference does not cover it (a path it cannot read, the inference off, or Microsoft's RDG running).</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MinimalApiResponseAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [Descriptors.UndeclaredEndpointResponses];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (KnownSymbols.Create(start.Compilation) is not { } known)
                return;
            start.RegisterOperationAction(operation => Analyze(operation, known), OperationKind.Invocation);
        });
    }

    private static void Analyze(OperationAnalysisContext context, KnownSymbols known)
    {
        var invocation = (IInvocationOperation)context.Operation;
        if (!EndpointInference.MapMethods.ContainsKey(invocation.TargetMethod.Name))
            return;
        var model = invocation.SemanticModel;
        // A method group whose method lives in another file needs that file's model. Only then, and
        // only for a Map call whose handler returns IResult.
#pragma warning disable RS1030
        var analysis = EndpointInference.Analyze(invocation, known,
            tree => model is not null && tree == model.SyntaxTree ? model : known.Compilation.GetSemanticModel(tree),
            context.CancellationToken);
#pragma warning restore RS1030
        // An endpoint left out of the document has no operation, so the message would be wrong there.
        if (analysis is not { IsUndeclared: true, Excluded: false })
            return;
        if (analysis.Responses is not null && InferenceSwitch.IsOn(invocation.Syntax.SyntaxTree.Options))
            return;

        context.ReportDiagnostic(Diagnostic.Create(Descriptors.UndeclaredEndpointResponses, NameLocation(invocation),
            analysis.HttpMethod, analysis.Route ?? "(route)"));
    }

    internal static Location NameLocation(IInvocationOperation invocation) =>
        invocation.Syntax is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax member }
            ? member.Name.GetLocation()
            : invocation.Syntax.GetLocation();
}
