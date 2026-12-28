using Microsoft.CodeAnalysis.Testing;
using Routebase.AspNetCore.Analyzers;
using Routebase.AspNetCore.CodeFixes;

namespace Routebase.Tests.Unit.AspNetCore.Analyzers;

/// <summary>The fix "Extract a record for the anonymous response". With the inference on, the
/// endpoint is described after the fix, so RBA0001 is gone from the fixed code.</summary>
[Trait("Category", "Unit")]
public class ExtractRecordCodeFixTests
{
    private const string Usings = """
        using System.Collections.Generic;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;

        """;

    private static string App(string body, string records = "") => Usings + $$"""
        public static class Endpoints
        {
            public static void Map(WebApplication app)
            {
        {{body}}
            }
        }
        """ + records;

    private static DiagnosticResult Rba0001(int location, string method, string route) =>
        new DiagnosticResult(Descriptors.UndeclaredEndpointResponses).WithLocation(location).WithArguments(method, route);

    [Fact]
    public async Task SingleShape_DeclaresARecordNamedAfterTheRoute()
    {
        await new CodeFixTest<MinimalApiResponseAnalyzer, ExtractRecordCodeFixProvider>(
            App("""
                    app.{|#0:MapGet|}("/health", () => Results.Json(new { status = "ok", version = "2.0.0" }));
            """),
            App("""
                    app.MapGet("/health", () => Results.Json(new HealthResponse(status: "ok", version: "2.0.0")));
            """, """


            public record HealthResponse(string status, string version);
            """), inference: true)
        {
            ExpectedDiagnostics = { Rba0001(0, "GET", "/health") },
        }.RunAsync();
    }

    [Fact]
    public async Task SameShapeOnThreePaths_SharesOneRecord()
    {
        await new CodeFixTest<MinimalApiResponseAnalyzer, ExtractRecordCodeFixProvider>(
            App("""
                    app.{|#0:MapGet|}("/v2/status/probe", (int r) =>
                    {
                        if (r < 18) return Results.Json(new { status = "error" }, statusCode: 503);
                        return r < 33 ? Results.Json(new { status = "degraded" }) : Results.Json(new { status = "ok" });
                    });
            """),
            App("""
                    app.MapGet("/v2/status/probe", (int r) =>
                    {
                        if (r < 18) return Results.Json(new StatusProbeResponse(status: "error"), statusCode: 503);
                        return r < 33 ? Results.Json(new StatusProbeResponse(status: "degraded")) : Results.Json(new StatusProbeResponse(status: "ok"));
                    });
            """, """


            public record StatusProbeResponse(string status);
            """), inference: true)
        {
            ExpectedDiagnostics = { Rba0001(0, "GET", "/v2/status/probe") },
        }.RunAsync();
    }

    [Fact]
    public async Task TwoShapes_TheSecondCarriesItsStatusCode()
    {
        await new CodeFixTest<MinimalApiResponseAnalyzer, ExtractRecordCodeFixProvider>(
            App("""
                    app.{|#0:MapGet|}("/items/{id}", (int id) => id > 0 ? Results.Ok(new { id, tags = new List<string>() }) : Results.NotFound(new { error = "missing" }));
            """),
            App("""
                    app.MapGet("/items/{id}", (int id) => id > 0 ? Results.Ok(new ItemsResponse(id: id, tags: new List<string>())) : Results.NotFound(new Items404Response(error: "missing")));
            """, """


            public record ItemsResponse(int id, List<string> tags);
            public record Items404Response(string error);
            """), inference: true)
        {
            ExpectedDiagnostics = { Rba0001(0, "GET", "/items/{id}") },
        }.RunAsync();
    }

    [Fact]
    public async Task TwoEndpointsInANamespace_FixAllDeclaresBothInside()
    {
        const string before = """
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http;

            namespace Shop;

            public static class Endpoints
            {
                public static void Map(WebApplication app)
                {
                    app.{|#0:MapGet|}("/health", () => Results.Json(new { status = "ok" }));
                    app.{|#1:MapGet|}("/", () => Results.Json(new { name = "Shop" }));
                }
            }
            """;
        const string after = """
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http;

            namespace Shop;

            public static class Endpoints
            {
                public static void Map(WebApplication app)
                {
                    app.MapGet("/health", () => Results.Json(new HealthResponse(status: "ok")));
                    app.MapGet("/", () => Results.Json(new RootResponse(name: "Shop")));
                }
            }

            public record HealthResponse(string status);
            public record RootResponse(string name);
            """;
        await new CodeFixTest<MinimalApiResponseAnalyzer, ExtractRecordCodeFixProvider>(before, after, inference: true)
        {
            ExpectedDiagnostics = { Rba0001(0, "GET", "/health"), Rba0001(1, "GET", "/") },
        }.RunAsync();
    }

    [Fact]
    public async Task SameRouteNameInTwoFiles_FixAllKeepsTheRecordNamesUnique()
    {
        // Measured in Visual Studio, where "Fix all in project" declared StatusResponse in both
        // files (CS0101). The harness checks the fix one by one and Fix All in document, project and
        // solution against the same result.
        static string File(string type, string route, string marker, string records) => $$"""
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http;

            namespace Shop;

            public static class {{type}}
            {
                public static void Map(WebApplication app)
                {
                    app.{{marker}}("{{route}}", () => Results.Json({{(records.Length == 0 ? "new { state = \"ok\" }" : $"new {records}(state: \"ok\")")}}));
                }
            }
            """ + (records.Length == 0 ? "" : $$"""


            public record {{records}}(string state);
            """);

        var test = new CodeFixTest<MinimalApiResponseAnalyzer, ExtractRecordCodeFixProvider>(
            File("V1", "/v1/status", "{|#0:MapGet|}", ""),
            File("V1", "/v1/status", "MapGet", "StatusResponse"), inference: true)
        {
            ExpectedDiagnostics = { Rba0001(0, "GET", "/v1/status"), Rba0001(1, "GET", "/v2/status") },
        };
        test.TestState.Sources.Add(("V2.cs", File("V2", "/v2/status", "{|#1:MapGet|}", "")));
        test.FixedState.Sources.Add(("V2.cs", File("V2", "/v2/status", "MapGet", "StatusResponse2")));
        await test.RunAsync();
    }

    [Fact]
    public async Task ObjectOverSeveralLines_KeepsItsLines()
    {
        await new CodeFixTest<MinimalApiResponseAnalyzer, ExtractRecordCodeFixProvider>(
            App("""
                    app.{|#0:MapGet|}("/debug", () => Results.Json(new
                    {
                        machine = System.Environment.MachineName,
                        cores = System.Environment.ProcessorCount,
                    }));
            """),
            App("""
                    app.MapGet("/debug", () => Results.Json(new DebugResponse(
                        machine: System.Environment.MachineName,
                        cores: System.Environment.ProcessorCount
                    )));
            """, """


            public record DebugResponse(string machine, int cores);
            """), inference: true)
        {
            ExpectedDiagnostics = { Rba0001(0, "GET", "/debug") },
        }.RunAsync();
    }

    [Fact]
    public async Task NestedAnonymousObject_IsNotOffered()
    {
        var source = App("""
                    app.{|#0:MapGet|}("/a", () => Results.Ok(new { a = new { b = 1 } }));
            """);
        await new CodeFixTest<MinimalApiResponseAnalyzer, ExtractRecordCodeFixProvider>(source, source, inference: true)
        {
            ExpectedDiagnostics = { Rba0001(0, "GET", "/a") },
        }.RunAsync();
    }

    [Fact]
    public async Task TypedResults_IsNotOfferedWhereAReturnTypeWouldNameAnAnonymousType()
    {
        var source = App("""
                    app.{|#0:MapGet|}("/items/{id}", (int id) => id > 0 ? Results.Ok(new { id }) : Results.NotFound());
            """);
        await new CodeFixTest<MinimalApiResponseAnalyzer, TypedResultsCodeFixProvider>(source, source, inference: true)
        {
            ExpectedDiagnostics = { Rba0001(0, "GET", "/items/{id}") },
        }.RunAsync();
    }

    [Theory]
    [InlineData("/health", "Health")]
    [InlineData("/v2/status/probe", "StatusProbe")]
    [InlineData("/orders/{id:int}/notify", "OrdersNotify")]
    [InlineData("/openapi.json", "OpenapiJson")]
    [InlineData("/api/user-settings", "ApiUserSettings")]
    [InlineData("/", "Root")]
    [InlineData(null, "Root")]
    public void BaseName_FromTheRoute(string? route, string expected) =>
        ExtractRecordCodeFixProvider.BaseName(route).Should().Be(expected);
}
