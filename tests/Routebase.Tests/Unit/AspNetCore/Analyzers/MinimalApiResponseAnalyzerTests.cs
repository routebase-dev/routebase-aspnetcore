using Routebase.AspNetCore.Analyzers;

namespace Routebase.Tests.Unit.AspNetCore.Analyzers;

/// <summary>
/// RBA0001 reports a minimal API endpoint that returns untyped IResult and declares no
/// responses, where the response inference does not cover it.
/// </summary>
[Trait("Category", "Unit")]
public class MinimalApiResponseAnalyzerTests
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

    [Fact]
    public async Task InferenceOff_ResultsJsonLambda_Reports()
    {
        await new AnalyzerTest<MinimalApiResponseAnalyzer>(App("""
                    app.{|#0:MapGet|}("/products", () => Results.Json(products));
            """))
        {
            ExpectedDiagnostics = { Rba0001(0, "GET", "/products") },
        }.RunAsync();
    }

    [Fact]
    public async Task InferenceOn_InferableEndpoint_StaysSilent()
    {
        await new AnalyzerTest<MinimalApiResponseAnalyzer>(App("""
                    app.MapGet("/products/{id}", (int id) =>
                        products.FirstOrDefault(p => p.Id == id) is { } product
                            ? Results.Ok(product)
                            : Results.NotFound(new ApiError("NOT_FOUND", "Product not found.")));
            """), inference: true).RunAsync();
    }

    [Fact]
    public async Task InferenceOn_AnonymousType_Reports()
    {
        await new AnalyzerTest<MinimalApiResponseAnalyzer>(App("""
                    app.{|#0:MapGet|}("/anon", () => Results.Ok(new { a = 1 }));
            """), inference: true)
        {
            ExpectedDiagnostics = { Rba0001(0, "GET", "/anon") },
        }.RunAsync();
    }

    [Fact]
    public async Task InferenceOn_RequestDelegateGeneratorRuns_Reports()
    {
        await new AnalyzerTest<MinimalApiResponseAnalyzer>(App("""
                    app.{|#0:MapGet|}("/products", () => Results.Ok(products));
            """), inference: true, requestDelegateGenerator: true)
        {
            ExpectedDiagnostics = { Rba0001(0, "GET", "/products") },
        }.RunAsync();
    }

    [Fact]
    public async Task InferenceOn_PathThatIsNoResultsCall_Reports()
    {
        await new AnalyzerTest<MinimalApiResponseAnalyzer>(App("""
                    app.{|#0:MapDelete|}("/products/{id}", (int id) => id > 0 ? Results.NoContent() : Fail());
                    static IResult Fail() => Results.Text("failed");
            """), inference: true)
        {
            ExpectedDiagnostics = { Rba0001(0, "DELETE", "/products/{id}") },
        }.RunAsync();
    }

    [Fact]
    public async Task InferenceOn_HelperWithKnownPaths_StaysSilent()
    {
        // The Acme pattern: `if (no token) return Auth.Unauthorized();` with a helper of its own.
        await new AnalyzerTest<MinimalApiResponseAnalyzer>(App("""
                    app.MapGet("/orders", (HttpContext http) => http.Request.Headers.Authorization.Count == 0 ? Auth.Unauthorized() : Results.Ok(products));
            """) + """

            public static class Auth
            {
                public static IResult Unauthorized() => Results.Json(new ApiError("UNAUTHENTICATED", "Authentication required."), statusCode: 401);
            }
            """, inference: true).RunAsync();
    }

    [Fact]
    public async Task MethodGroupAsyncAndGroupBuilder_Report()
    {
        await new AnalyzerTest<MinimalApiResponseAnalyzer>(App("""
                    var orders = app.MapGroup("/orders");
                    orders.{|#0:MapPost|}("/", Create);
                    app.{|#1:MapMethods|}("/ping", ["GET", "HEAD"], async () => { await Task.Yield(); return Results.Ok("pong"); });
                    static IResult Create(Product product) => Results.Created($"/orders/{product.Id}", product);
            """))
        {
            ExpectedDiagnostics = { Rba0001(0, "POST", "/"), Rba0001(1, "GET,HEAD", "/ping") },
        }.RunAsync();
    }

    [Theory]
    [InlineData("""app.MapGet("/a", () => TypedResults.Ok(products));""")]
    [InlineData("""app.MapGet("/a", () => Results.Ok(products)).Produces<List<Product>>();""")]
    [InlineData("""app.MapGet("/a", () => Results.Ok(products)).WithTags("A").ProducesProblem(500);""")]
    [InlineData("""app.MapGet("/a", () => Results.Ok(products)).WithMetadata(new ProducesResponseTypeMetadata(200, typeof(Product)));""")]
    [InlineData("""app.MapGet("/a", [Microsoft.AspNetCore.Mvc.ProducesResponseType<Product>(200)] () => Results.Ok(products));""")]
    [InlineData("""var endpoint = app.MapGet("/a", () => Results.Ok(products));""")]
    [InlineData("""app.MapGet("/a", () => products);""")]
    [InlineData("""app.MapGet("/a", (HttpContext context) => context.Response.WriteAsync("x"));""")]
    public async Task DeclaredOrTypedOrEscaping_StaysSilent(string mapping)
    {
        await new AnalyzerTest<MinimalApiResponseAnalyzer>(App("        " + mapping)).RunAsync();
    }

    // An endpoint left out of the OpenAPI document has no operation, so the message would be wrong.
    [Theory]
    [InlineData("""app.MapGet("/health", () => Results.Json(products)).ExcludeFromDescription();""")]
    [InlineData("""app.MapGet("/health", () => Results.Json(products)).WithName("Health").ExcludeFromDescription();""")]
    [InlineData("""app.MapGet("/health", [ExcludeFromDescription] () => Results.Json(products));""")]
    [InlineData("""app.MapGroup("/v1").ExcludeFromDescription().MapGet("/products", () => Results.Json(products));""")]
    public async Task ExcludedFromDescription_StaysSilent(string mapping)
    {
        await new AnalyzerTest<MinimalApiResponseAnalyzer>(App("        " + mapping)).RunAsync();
    }

    [Fact]
    public async Task ExcludedGroupInInitializer_StaysSilent()
    {
        await new AnalyzerTest<MinimalApiResponseAnalyzer>(App("""
                    var v1 = app.MapGroup("/v1").WithTags("Legacy").ExcludeFromDescription();
                    v1.MapGet("/products", () => Results.Json(products));
            """)).RunAsync();
    }

    [Fact]
    public async Task GroupExcludedInOwnStatement_StaysSilent()
    {
        await new AnalyzerTest<MinimalApiResponseAnalyzer>(App("""
                    var v1 = app.MapGroup("/v1");
                    v1.MapGet("/products", () => Results.Json(products));
                    v1.ExcludeFromDescription();
            """)).RunAsync();
    }

    [Fact]
    public async Task GroupNestedInExcludedGroup_StaysSilent()
    {
        await new AnalyzerTest<MinimalApiResponseAnalyzer>(App("""
                    var v1 = app.MapGroup("/v1").ExcludeFromDescription();
                    var admin = v1.MapGroup("/admin");
                    admin.MapGet("/stats", () => Results.Json(products));
            """)).RunAsync();
    }

    [Fact]
    public async Task MethodGroupWithExcludeAttribute_StaysSilent()
    {
        await new AnalyzerTest<MinimalApiResponseAnalyzer>(App("""
                    app.MapGet("/debug", Debug);
                    [ExcludeFromDescription]
                    static IResult Debug() => Results.Json(new { debug = true });
            """)).RunAsync();
    }

    [Fact]
    public async Task GroupNextToExcludedGroup_Reports()
    {
        await new AnalyzerTest<MinimalApiResponseAnalyzer>(App("""
                    var v1 = app.MapGroup("/v1").ExcludeFromDescription();
                    v1.MapGet("/products", () => Results.Json(products));
                    var v2 = app.MapGroup("/v2");
                    v2.{|#0:MapGet|}("/products", () => Results.Json(products));
                    app.MapGet("/health", () => Results.Json(products)).ExcludeFromDescription();
                    app.{|#1:MapGet|}("/", () => Results.Json(products));
            """))
        {
            ExpectedDiagnostics = { Rba0001(0, "GET", "/products"), Rba0001(1, "GET", "/") },
        }.RunAsync();
    }

    [Fact]
    public async Task GroupAsParameter_Reports()
    {
        // Whether a caller passes an excluded group is not visible inside the method, so it still reports.
        await new AnalyzerTest<MinimalApiResponseAnalyzer>(App("""
                    Internal(app.MapGroup("/internal").ExcludeFromDescription());
                    static void Internal(RouteGroupBuilder group) => group.{|#0:MapGet|}("/metrics", () => Results.Text("ok"));
            """))
        {
            ExpectedDiagnostics = { Rba0001(0, "GET", "/metrics") },
        }.RunAsync();
    }

    [Fact]
    public async Task NoAspNetCore_StaysSilent()
    {
        var test = new AnalyzerTest<MinimalApiResponseAnalyzer>("public static class C { public static int M() => 1; }")
        {
            ReferenceAssemblies = Microsoft.CodeAnalysis.Testing.ReferenceAssemblies.Net.Net90,
        };
        await test.RunAsync();
    }

    private static Microsoft.CodeAnalysis.Testing.DiagnosticResult Rba0001(int location, string method, string route) =>
        new Microsoft.CodeAnalysis.Testing.DiagnosticResult(Descriptors.UndeclaredEndpointResponses).WithLocation(location).WithArguments(method, route);
}
