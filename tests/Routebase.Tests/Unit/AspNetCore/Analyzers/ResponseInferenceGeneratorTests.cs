using System.Collections.Immutable;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Routebase.AspNetCore.Analyzers;

namespace Routebase.Tests.Unit.AspNetCore.Analyzers;

/// <summary>
/// The response inference generator writes one interceptor per Map call whose handler returns
/// untyped IResult, declares nothing and has only known Results calls on its paths. The runtime test loads
/// the generated app and reads the Produces metadata from its endpoints, the same metadata ApiExplorer gives
/// the OpenAPI generators.
/// </summary>
[Trait("Category", "Unit")]
public class ResponseInferenceGeneratorTests
{
    private static string App(string body) => RoslynTestSetup.Usings + $$"""
        public static class Endpoints
        {
            public static void Map(WebApplication app, List<Product> products)
            {
        {{body}}
            }
        }
        """ + RoslynTestSetup.Types;

    private const string Inferable = """
                app.MapGet("/products", () => Results.Json(products)).WithTags("Products");
                app.MapGet("/products/{id}", (int id) =>
                    products.FirstOrDefault(p => p.Id == id) is { } product
                        ? Results.Ok(product)
                        : Results.NotFound(new ApiError("NOT_FOUND", "Product not found.")));
                app.MapPost("/products", async (Product p) => { await Task.Yield(); return Results.Created($"/products/{p.Id}", p); });
                var orders = app.MapGroup("/orders");
                orders.MapDelete("/{id}", Delete);
                app.MapMethods("/orders/{id}", ["PUT", "PATCH"], (string id) => id.Length > 0 ? Results.Problem(statusCode: 409) : Results.ValidationProblem(new Dictionary<string, string[]>()));
                static IResult Delete(string id) => Results.NoContent();
        """;

    [Fact]
    public async Task InferableEndpoints_GetOneInterceptorEach_AndCompile()
    {
        var run = await RunAsync(App(Inferable), RoslynTestSetup.ParseOptions(inference: true));

        run.Errors.Should().BeEmpty();
        run.Generated.Should().NotBeNull();
        run.Generated.Should().Contain("Produces<global::System.Collections.Generic.List<global::Product>>(builder, 200)")
            .And.Contain("Produces<global::Product>(builder, 200)")
            .And.Contain("Produces<global::ApiError>(builder, 404)")
            .And.Contain("Produces<global::Product>(builder, 201)")
            .And.Contain("Produces(builder, 204)")
            .And.Contain("ProducesProblem(builder, 409)")
            .And.Contain("ProducesValidationProblem(builder, 400)");
        CountOf(run.Generated!, "[global::System.Runtime.CompilerServices.InterceptsLocation(").Should().Be(5);
        // F11 on a Map line steps over the interceptor into the handler's own code.
        run.Generated.Should().MatchRegex(@"\[global::System\.Diagnostics\.DebuggerNonUserCode\]\r?\n\s*file static class RoutebaseInferredResponses");
    }

    [Fact]
    public async Task GeneratedApp_EndpointsCarryTheInferredResponses()
    {
        var run = await RunAsync(App(Inferable), RoslynTestSetup.ParseOptions(inference: true));
        run.Errors.Should().BeEmpty();
        using var image = new MemoryStream();
        run.Output.Emit(image).Success.Should().BeTrue();
        var assembly = Assembly.Load(image.ToArray());
        var product = assembly.GetType("Product")!;
        var error = assembly.GetType("ApiError")!;
        var products = Activator.CreateInstance(typeof(List<>).MakeGenericType(product))!;

        var app = WebApplication.CreateSlimBuilder().Build();
        assembly.GetType("Endpoints")!.GetMethod("Map")!.Invoke(null, [app, products]);
        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(d => d.Endpoints).OfType<RouteEndpoint>().ToList();

        Responses(endpoints, "/products/{id}").Should().BeEquivalentTo([(200, product), (404, error)]);
        Responses(endpoints, "/products", "GET").Should().BeEquivalentTo([(200, typeof(List<>).MakeGenericType(product))]);
        Responses(endpoints, "/products", "POST").Should().BeEquivalentTo([(201, product)]);
        Responses(endpoints, "/orders/{id}", "DELETE").Should().BeEquivalentTo([(204, (Type?)typeof(void))]);
    }

    [Fact]
    public async Task HelperReturningIResult_IsFollowedIntoItsPaths()
    {
        var run = await RunAsync(App("""
                    app.MapGet("/orders", (HttpContext http) =>
                    {
                        if (http.Request.Headers.Authorization.Count == 0) return Auth.Unauthorized();
                        return Results.Json(products);
                    });
            """) + """

            public static class Auth
            {
                public static IResult Unauthorized() => Denied("UNAUTHENTICATED");
                private static IResult Denied(string code) => Results.Json(new ApiError(code, "Authentication required."), statusCode: 401);
            }
            """, RoslynTestSetup.ParseOptions(inference: true));

        run.Errors.Should().BeEmpty();
        run.Generated.Should().Contain("Produces<global::System.Collections.Generic.List<global::Product>>(builder, 200);")
            .And.Contain("Produces<global::ApiError>(builder, 401);");
        run.Generated!.IndexOf("(builder, 200)", StringComparison.Ordinal).Should().BeLessThan(run.Generated.IndexOf("(builder, 401)", StringComparison.Ordinal),
            "responses are ordered by status code");
    }

    [Theory]
    [InlineData("""app.MapGet("/a", () => Results.Ok(new { a = 1 }));""")]
    [InlineData("""app.MapGet("/a", () => Helper()); static IResult Helper() => Results.Content("<p>x</p>", "text/html");""")]
    [InlineData("""app.MapGet("/a", (int id) => id > 0 ? Results.Ok(products) : Results.Ok(products.First()));""")]
    [InlineData("""app.MapGet("/a", () => Results.Ok(products)).Produces<List<Product>>();""")]
    [InlineData("""var endpoint = app.MapGet("/a", () => Results.Ok(products));""")]
    [InlineData("""app.MapGet("/a", () => Results.Text("x"));""")]
    [InlineData("""app.MapGet("/a", (int code) => Results.StatusCode(code));""")]
    [InlineData("""app.MapGet("/a", () => TypedResults.Ok(products));""")]
    public async Task NotInferableDeclaredOrTyped_GeneratesNothing(string mapping)
    {
        var run = await RunAsync(App("        " + mapping), RoslynTestSetup.ParseOptions(inference: true));

        run.Errors.Should().BeEmpty();
        run.Generated.Should().BeNull();
    }

    [Fact]
    public async Task FileLocalType_GeneratesNothing()
    {
        // Generated code in another file cannot name a file type (CS0400 before the fix).
        var run = await RunAsync(App("""        app.MapGet("/ping", () => Results.Ok(new Pong("ok")));""") + """

            file record Pong(string Status);
            """, RoslynTestSetup.ParseOptions(inference: true));

        run.Errors.Should().BeEmpty();
        run.Generated.Should().BeNull();
    }

    [Theory]
    // A type nested in a generic type carries the outer type's arguments. With a type parameter
    // among them the interceptor read Produces<global::Page<T>.Item>, and T does not exist there (CS0246).
    [InlineData("""app.MapGet("/page", () => Results.Ok(new Page<T>.Item(default)));""")]
    [InlineData("""app.MapGet("/pages", () => Results.Ok(new Page<T>.Item[0]));""")]
    [InlineData("""app.MapGet("/nested", () => Results.Ok(new Page<List<T>>.Item(default)));""")]
    public async Task TypeNestedInAGenericTypeOverATypeParameter_GeneratesNothing(string mapping)
    {
        var run = await RunAsync(RoslynTestSetup.Usings + $$"""
            public static class Crud
            {
                public static void Map<T>(WebApplication app) where T : class
                {
                    {{mapping}}
                }
            }

            public static class Page<T>
            {
                public record Item(T? Value);
            }
            """, RoslynTestSetup.ParseOptions(inference: true));

        run.Errors.Should().BeEmpty();
        run.Generated.Should().BeNull();
    }

    [Fact]
    public async Task TypeNestedInItsOwnGenericType_GeneratesNothing()
    {
        // Inside GenericHost<T>, Wrapper is GenericHost<T>.Wrapper.
        var run = await RunAsync(RoslynTestSetup.Usings + """
            public static class GenericHost<T> where T : class
            {
                public record Wrapper(IReadOnlyList<T> Items, int Total);

                public static void Map(WebApplication app)
                {
                    app.MapGet("/items", () => Results.Ok(new Wrapper(new List<T>(), 0)));
                }
            }
            """, RoslynTestSetup.ParseOptions(inference: true));

        run.Errors.Should().BeEmpty();
        run.Generated.Should().BeNull();
    }

    [Fact]
    public async Task TypeNestedInAClosedGenericType_IsInferredWithItsArguments()
    {
        var run = await RunAsync(App("""        app.MapGet("/page", () => Results.Ok(new Page<Product>.Item(products.First())));""") + """

            public static class Page<T>
            {
                public record Item(T? Value);
            }
            """, RoslynTestSetup.ParseOptions(inference: true));

        run.Errors.Should().BeEmpty();
        run.Generated.Should().Contain("Produces<global::Page<global::Product>.Item>(builder, 200)");
    }

    [Fact]
    public async Task ObsoleteTypeBehindPragma_CompilesWithoutDiagnosticsInTheGeneratedFile()
    {
        // The handler silences CS0618 for itself, the interceptor names the type again.
        var run = await RunAsync(App("""
            #pragma warning disable CS0618
                    app.MapGet("/orders/v1", () => Results.Ok(new OrderV1("a")));
            #pragma warning restore CS0618
            """) + """

            [System.Obsolete("Use Order.")]
            public record OrderV1(string Id);
            """, RoslynTestSetup.ParseOptions(inference: true));

        run.Errors.Should().BeEmpty();
        run.Generated.Should().Contain("Produces<global::OrderV1>(builder, 200)");
        run.GeneratedDiagnostics.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task InferenceOffOrRequestDelegateGenerator_GeneratesNothing(bool inference, bool requestDelegateGenerator)
    {
        var run = await RunAsync(App(Inferable), RoslynTestSetup.ParseOptions(inference, requestDelegateGenerator));

        run.Errors.Should().BeEmpty();
        run.Generated.Should().BeNull();
    }

    [Fact]
    public async Task DesignTimeBuild_GeneratesNothing()
    {
        // The package's design-time globalconfig sets the key only in the editor's build.
        var run = await RunAsync(App(Inferable), RoslynTestSetup.ParseOptions(inference: true),
            new Dictionary<string, string> { ["routebase_design_time"] = "true" });

        run.Errors.Should().BeEmpty();
        run.Generated.Should().BeNull();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public async Task NoDesignTimeKey_GeneratesTheInterceptors(string? value)
    {
        var options = new Dictionary<string, string>();
        if (value is not null)
            options["routebase_design_time"] = value;

        var run = await RunAsync(App(Inferable), RoslynTestSetup.ParseOptions(inference: true), options);

        run.Errors.Should().BeEmpty();
        CountOf(run.Generated!, "[global::System.Runtime.CompilerServices.InterceptsLocation(").Should().Be(5);
    }

    private static IEnumerable<(int, Type?)> Responses(List<RouteEndpoint> endpoints, string route, string? method = null) =>
        endpoints
            .Where(e => e.RoutePattern.RawText == route && (method is null || e.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Contains(method)))
            .SelectMany(e => e.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>())
            .Select(m => (m.StatusCode, m.Type));

    private static int CountOf(string text, string value) => (text.Length - text.Replace(value, "").Length) / value.Length;

    private sealed record GeneratorRun(string? Generated, Compilation Output, ImmutableArray<Diagnostic> Errors, ImmutableArray<Diagnostic> GeneratedDiagnostics);

    private static async Task<GeneratorRun> RunAsync(string source, CSharpParseOptions options, IReadOnlyDictionary<string, string>? globalOptions = null)
    {
        var references = await RoslynTestSetup.ReferencesAsync();
        var tree = CSharpSyntaxTree.ParseText(source, options, path: "Endpoints.cs");
        var compilation = CSharpCompilation.Create("GeneratedApp", [tree], references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new ResponseInferenceGenerator().AsSourceGenerator()], parseOptions: options,
            optionsProvider: globalOptions is null ? null : new GlobalOptionsProvider(globalOptions));
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
        var generated = output.SyntaxTrees.FirstOrDefault(t => t != tree)?.ToString();
        var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToImmutableArray();
        var inGenerated = output.GetDiagnostics()
            .Where(d => d.Severity >= DiagnosticSeverity.Warning && d.Location.SourceTree is { } t && t != tree)
            .ToImmutableArray();
        return new GeneratorRun(generated, output, errors, inGenerated);
    }

    /// <summary>The global analyzer config keys, as an editorconfig with is_global gives them.</summary>
    private sealed class GlobalOptionsProvider(IReadOnlyDictionary<string, string> values) : AnalyzerConfigOptionsProvider
    {
        private static readonly AnalyzerConfigOptions None = new Options(new Dictionary<string, string>());

        public override AnalyzerConfigOptions GlobalOptions { get; } = new Options(values);

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => None;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => None;

        private sealed class Options(IReadOnlyDictionary<string, string> values) : AnalyzerConfigOptions
        {
            public override bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value) =>
                values.TryGetValue(key, out value);
        }
    }
}
