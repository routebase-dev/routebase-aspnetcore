using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Testing;

namespace Routebase.Tests.Unit.AspNetCore.Analyzers;

/// <summary>Compilations against the .NET 10 and ASP.NET Core 10 reference packs, with the
/// response inference switched on or off the way the package targets do it.</summary>
internal static class RoslynTestSetup
{
    public static readonly ReferenceAssemblies Net10AspNetCore =
        new ReferenceAssemblies("net10.0", new PackageIdentity("Microsoft.NETCore.App.Ref", "10.0.0"), Path.Combine("ref", "net10.0"))
            .AddPackages([new PackageIdentity("Microsoft.AspNetCore.App.Ref", "10.0.0")]);

    public const string Usings = """
        using System.Collections.Generic;
        using System.Linq;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Routing;

        """;

    public const string Types = """

        public record Product(int Id, string Name);
        public record ApiError(string Code, string Message);
        """;

    /// <summary>The package targets add the generator's namespace unless RoutebaseInferResponses is false;
    /// Microsoft's RDG adds its own when it runs.</summary>
    public static CSharpParseOptions ParseOptions(bool inference, bool requestDelegateGenerator = false)
    {
        var namespaces = new List<string>();
        if (inference)
            namespaces.Add("Routebase.AspNetCore.Generated");
        if (requestDelegateGenerator)
            namespaces.Add("Microsoft.AspNetCore.Http.Generated");
        var options = new CSharpParseOptions(LanguageVersion.Latest);
        return namespaces.Count == 0 ? options : options.WithFeatures([new KeyValuePair<string, string>("InterceptorsNamespaces", string.Join(";", namespaces))]);
    }

    public static async Task<ImmutableArray<MetadataReference>> ReferencesAsync() =>
        await Net10AspNetCore.ResolveAsync(LanguageNames.CSharp, CancellationToken.None);

}

/// <summary>An analyzer test against ASP.NET Core 10 with the inference switch.</summary>
internal sealed class AnalyzerTest<TAnalyzer> : CSharpAnalyzerTest<TAnalyzer, DefaultVerifier>
    where TAnalyzer : DiagnosticAnalyzer, new()
{
    public AnalyzerTest(string source, bool inference = false, bool requestDelegateGenerator = false)
    {
        ReferenceAssemblies = RoslynTestSetup.Net10AspNetCore;
        TestCode = source;
        TestState.OutputKind = OutputKind.DynamicallyLinkedLibrary;
        SolutionTransforms.Add((solution, projectId) =>
            solution.WithProjectParseOptions(projectId, RoslynTestSetup.ParseOptions(inference, requestDelegateGenerator)));
    }
}

/// <summary>A code-fix test against ASP.NET Core 10, inference off unless set.</summary>
internal sealed class CodeFixTest<TAnalyzer, TCodeFix> : CSharpCodeFixTest<TAnalyzer, TCodeFix, DefaultVerifier>
    where TAnalyzer : DiagnosticAnalyzer, new()
    where TCodeFix : CodeFixProvider, new()
{
    public CodeFixTest(string source, string fixedSource, bool inference = false, int? codeActionIndex = null)
    {
        ReferenceAssemblies = RoslynTestSetup.Net10AspNetCore;
        TestCode = source;
        FixedCode = fixedSource;
        CodeActionIndex = codeActionIndex;
        TestState.OutputKind = OutputKind.DynamicallyLinkedLibrary;
        FixedState.OutputKind = OutputKind.DynamicallyLinkedLibrary;
        SolutionTransforms.Add((solution, projectId) =>
            solution.WithProjectParseOptions(projectId, RoslynTestSetup.ParseOptions(inference)));
    }
}
