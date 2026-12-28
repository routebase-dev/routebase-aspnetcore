using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Routebase.AspNetCore.Analyzers;

/// <summary>
/// Infers the responses of minimal API handlers that return untyped IResult and declare none,
/// from the <c>Results.X(...)</c> calls on their return paths, and appends them as Produces metadata.
/// Each such <c>Map*</c> call gets an interceptor that calls the original method and then the
/// shared-framework <c>Produces</c> extensions, which ApiExplorer reads, so Microsoft.AspNetCore.OpenApi,
/// Swashbuckle and NSwag describe the responses at runtime and in the build-time document.
///
/// All or nothing per endpoint: one path it cannot read, or two bodies for one status code, and the
/// endpoint stays as it is (RBA0001 reports it). Runs only where <see cref="InferenceSwitch"/> is on, and
/// not in the editor's design-time build.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ResponseInferenceGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var enabled = context.ParseOptionsProvider.Select(static (options, _) => InferenceSwitch.IsOn(options));
        // The package's design-time globalconfig sets this key in the editor's design-time build
        // only, where the interceptors went stale with every unsaved edit (CS9234). The real build still
        // generates them; InferenceSwitch stays on, so RBA0001 judges the endpoints the same in both.
        var designTime = context.AnalyzerConfigOptionsProvider.Select(static (options, _) =>
            options.GlobalOptions.TryGetValue("routebase_design_time", out var value)
            && string.Equals(value, "true", System.StringComparison.OrdinalIgnoreCase));
        var endpoints = context.SyntaxProvider
            .CreateSyntaxProvider(
                static (node, _) => node is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name: IdentifierNameSyntax name } }
                    && EndpointInference.MapMethods.ContainsKey(name.Identifier.ValueText),
                static (syntax, cancellationToken) => Transform(syntax, cancellationToken))
            .Where(static e => e is not null)
            .Select(static (e, _) => e!);

        context.RegisterSourceOutput(endpoints.Collect().Combine(enabled).Combine(designTime), static (output, input) =>
        {
            var ((models, on), inEditor) = input;
            if (!on || inEditor || models.IsDefaultOrEmpty)
                return;
            output.AddSource("RoutebaseInferredResponses.g.cs", Emit(models));
        });
    }

    private static InterceptedEndpoint? Transform(GeneratorSyntaxContext context, CancellationToken cancellationToken)
    {
        var model = context.SemanticModel;
        if (model.GetOperation(context.Node, cancellationToken) is not IInvocationOperation invocation
            || KnownSymbols.Create(model.Compilation) is not { } known)
            return null;
        var analysis = EndpointInference.Analyze(invocation, known,
            tree => tree == model.SyntaxTree ? model : model.Compilation.GetSemanticModel(tree), cancellationToken);
        if (analysis is not { IsUndeclared: true, Responses: { } responses })
            return null;
        if (model.GetInterceptableLocation((InvocationExpressionSyntax)context.Node, cancellationToken) is not { } location)
            return null;

        var method = invocation.TargetMethod;
        var parameters = method.Parameters
            .Select(p => new InterceptedParameter(p.Type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) + (p.NullableAnnotation == NullableAnnotation.Annotated && !p.Type.IsValueType ? "?" : ""), "@" + p.Name))
            .ToImmutableArray();
        var produces = responses
            .OrderBy(r => r.Status)
            .Select(r => new InferredProduces(r.Status, r.Kind, r.Type?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)))
            .ToImmutableArray();
        return new InterceptedEndpoint(
            location.Version,
            location.Data,
            location.GetDisplayLocation(),
            method.Name,
            method.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            method.ReturnType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            new EquatableArray<InterceptedParameter>(parameters),
            new EquatableArray<InferredProduces>(produces),
            Message(method, "System.Diagnostics.CodeAnalysis.RequiresUnreferencedCodeAttribute"),
            Message(method, "System.Diagnostics.CodeAnalysis.RequiresDynamicCodeAttribute"));
    }

    /// <summary>The message of a trimming attribute on the original method, so the interceptor keeps the
    /// warning a trimmed or AOT build would show at the call.</summary>
    private static string? Message(IMethodSymbol method, string attribute) =>
        method.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == attribute) is { } data
            ? data.ConstructorArguments.FirstOrDefault().Value as string ?? ""
            : null;

    internal static string Emit(ImmutableArray<InterceptedEndpoint> endpoints)
    {
        var source = new StringBuilder();
        source.AppendLine("// <auto-generated/>");
        source.AppendLine("// Routebase.AspNetCore: responses inferred from the Results calls of handlers that return IResult.");
        source.AppendLine("// Turn it off with <RoutebaseInferResponses>false</RoutebaseInferResponses> in the project file.");
        // The interceptors name the handler's types, so an [Obsolete] (CS0618, CS0612) or
        // [Experimental] type the handler uses behind its own #pragma would warn here, an error under
        // TreatWarningsAsErrors. No ID list, because [Experimental] brings IDs of its own.
        source.AppendLine("#pragma warning disable");
        source.AppendLine("#nullable enable");
        source.AppendLine();
        source.AppendLine($"namespace {InferenceSwitch.Namespace}");
        source.AppendLine("{");
        // F11 on a Map line stepped into the interceptor instead of over it to the handler.
        source.AppendLine("    [global::System.Diagnostics.DebuggerNonUserCode]");
        source.AppendLine("    file static class RoutebaseInferredResponses");
        source.AppendLine("    {");
        var index = 0;
        foreach (var endpoint in endpoints.Distinct())
        {
            source.AppendLine($"        // {endpoint.DisplayLocation}");
            source.AppendLine($"        [global::System.Runtime.CompilerServices.InterceptsLocation({endpoint.Version}, \"{endpoint.Data}\")]");
            if (endpoint.RequiresUnreferencedCode is { } unreferenced)
                source.AppendLine($"        [global::System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode({Literal(unreferenced)})]");
            if (endpoint.RequiresDynamicCode is { } dynamic)
                source.AppendLine($"        [global::System.Diagnostics.CodeAnalysis.RequiresDynamicCode({Literal(dynamic)})]");
            var parameters = endpoint.Parameters.Items;
            var signature = string.Join(", ", parameters.Select((p, i) => (i == 0 ? "this " : "") + p.Type + " " + p.Name));
            var arguments = string.Join(", ", parameters.Select(p => p.Name));
            source.AppendLine($"        internal static {endpoint.ReturnType} {endpoint.MethodName}{index++}({signature})");
            source.AppendLine("        {");
            source.AppendLine($"            var builder = {endpoint.ContainingType}.{endpoint.MethodName}({arguments});");
            foreach (var produces in endpoint.Produces)
                source.AppendLine($"            {Produces(produces)};");
            source.AppendLine("            return builder;");
            source.AppendLine("        }");
            source.AppendLine();
        }
        source.AppendLine("    }");
        source.AppendLine("}");
        source.AppendLine();
        source.AppendLine("namespace System.Runtime.CompilerServices");
        source.AppendLine("{");
        source.AppendLine("    [global::System.AttributeUsage(global::System.AttributeTargets.Method, AllowMultiple = true)]");
        source.AppendLine("    file sealed class InterceptsLocationAttribute : global::System.Attribute");
        source.AppendLine("    {");
        source.AppendLine("        public InterceptsLocationAttribute(int version, string data)");
        source.AppendLine("        {");
        source.AppendLine("        }");
        source.AppendLine("    }");
        source.AppendLine("}");
        return source.ToString();
    }

    private const string Extensions = "global::Microsoft.AspNetCore.Http.OpenApiRouteHandlerBuilderExtensions";

    private static string Produces(InferredProduces produces) => produces.Kind switch
    {
        ResponseKind.Body => $"{Extensions}.Produces<{produces.Type}>(builder, {produces.Status})",
        ResponseKind.NoBody => $"{Extensions}.Produces(builder, {produces.Status})",
        ResponseKind.Problem => $"{Extensions}.ProducesProblem(builder, {produces.Status})",
        ResponseKind.ValidationProblem => $"{Extensions}.ProducesValidationProblem(builder, {produces.Status})",
        _ => throw new ArgumentOutOfRangeException(nameof(produces)),
    };

    private static string Literal(string value) => SymbolDisplay.FormatLiteral(value, quote: true);
}

internal sealed record InterceptedParameter(string Type, string Name);

internal sealed record InferredProduces(int Status, ResponseKind Kind, string? Type);

internal sealed record InterceptedEndpoint(
    int Version,
    string Data,
    string DisplayLocation,
    string MethodName,
    string ContainingType,
    string ReturnType,
    EquatableArray<InterceptedParameter> Parameters,
    EquatableArray<InferredProduces> Produces,
    string? RequiresUnreferencedCode,
    string? RequiresDynamicCode);
