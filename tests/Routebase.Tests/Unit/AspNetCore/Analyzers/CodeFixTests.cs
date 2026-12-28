using Microsoft.CodeAnalysis.Testing;
using Routebase.AspNetCore.Analyzers;
using Routebase.AspNetCore.CodeFixes;

namespace Routebase.Tests.Unit.AspNetCore.Analyzers;

/// <summary>The three code fixes. Inference is off in these tests, as it is where RBA0001 shows
/// for an inferable endpoint (RoutebaseInferResponses false, or Microsoft's RDG running).</summary>
[Trait("Category", "Unit")]
public class CodeFixTests
{
    private const string Usings = """
        using System.Collections.Generic;
        using System.Linq;
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Builder;
        using Microsoft.AspNetCore.Http;

        """;

    private const string Types = """

        public record Product(int Id, string Name);
        public record ApiError(string Code, string Message);
        """;

    /// <summary>The usings with the HttpResults line the fix adds, in the line ending the raw
    /// literal has, which is CRLF on a Windows checkout with core.autocrlf.</summary>
    private static string WithHttpResultsUsing()
    {
        var eol = Usings.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        return Usings.Replace("using Microsoft.AspNetCore.Http;" + eol, "using Microsoft.AspNetCore.Http;" + eol + "using Microsoft.AspNetCore.Http.HttpResults;" + eol);
    }

    private static string App(string body, string usings = Usings) => usings + $$"""
        public static class Endpoints
        {
            public static void Map(WebApplication app, List<Product> products)
            {
        {{body}}
            }
        }
        """ + Types;

    private static DiagnosticResult Rba0001(int location, string method, string route) =>
        new DiagnosticResult(Descriptors.UndeclaredEndpointResponses).WithLocation(location).WithArguments(method, route);

    [Fact]
    public async Task TypedResults_SinglePath_ReplacesTheCall()
    {
        await new CodeFixTest<MinimalApiResponseAnalyzer, TypedResultsCodeFixProvider>(
            App("""
                    app.{|#0:MapGet|}("/products", () => Results.Json(products)).WithTags("Products");
            """),
            App("""
                    app.MapGet("/products", () => TypedResults.Json(products)).WithTags("Products");
            """))
        {
            ExpectedDiagnostics = { Rba0001(0, "GET", "/products") },
        }.RunAsync();
    }

    [Fact]
    public async Task TypedResults_TwoKinds_DeclaresResultsUnion()
    {
        await new CodeFixTest<MinimalApiResponseAnalyzer, TypedResultsCodeFixProvider>(
            App("""
                    app.{|#0:MapGet|}("/products/{id}", (int id) =>
                        products.FirstOrDefault(p => p.Id == id) is { } product
                            ? Results.Ok(product)
                            : Results.NotFound(new ApiError("NOT_FOUND", "Product not found.")));
            """),
            App("""
                    app.MapGet("/products/{id}", Results<Ok<Product>, NotFound<ApiError>> (int id) =>
                        products.FirstOrDefault(p => p.Id == id) is { } product
                            ? TypedResults.Ok(product)
                            : TypedResults.NotFound(new ApiError("NOT_FOUND", "Product not found.")));
            """, WithHttpResultsUsing()))
        {
            ExpectedDiagnostics = { Rba0001(0, "GET", "/products/{id}") },
        }.RunAsync();
    }

    [Fact]
    public async Task TypedResults_AsyncMethodGroup_ChangesTheMethodReturnType()
    {
        await new CodeFixTest<MinimalApiResponseAnalyzer, TypedResultsCodeFixProvider>(
            App("""
                    app.{|#0:MapPost|}("/products", Create);
                    static async Task<IResult> Create(Product product)
                    {
                        await Task.Yield();
                        if (product.Id <= 0)
                            return Results.BadRequest(new ApiError("INVALID", "Id must be positive."));
                        return Results.Created($"/products/{product.Id}", product);
                    }
            """),
            App("""
                    app.MapPost("/products", Create);
                    static async Task<Results<BadRequest<ApiError>, Created<Product>>> Create(Product product)
                    {
                        await Task.Yield();
                        if (product.Id <= 0)
                            return TypedResults.BadRequest(new ApiError("INVALID", "Id must be positive."));
                        return TypedResults.Created($"/products/{product.Id}", product);
                    }
            """, WithHttpResultsUsing()))
        {
            ExpectedDiagnostics = { Rba0001(0, "POST", "/products") },
        }.RunAsync();
    }

    [Fact]
    public async Task TypedResults_PathThatIsNoResultsCall_IsNotOffered()
    {
        var source = App("""
                    app.{|#0:MapGet|}("/x", () => Helper());
                    static IResult Helper() => Results.Ok(1);
            """);
        await new CodeFixTest<MinimalApiResponseAnalyzer, TypedResultsCodeFixProvider>(source, source)
        {
            ExpectedDiagnostics = { Rba0001(0, "GET", "/x") },
        }.RunAsync();
    }

    [Theory]
    [InlineData("public interface IEndpoint { IResult Handle(int id); }", "GetProduct : IEndpoint", "public IResult")]
    [InlineData("public abstract class EndpointBase { public abstract IResult Handle(int id); }", "GetProduct : EndpointBase", "public override IResult")]
    [InlineData("", "GetProduct", "public virtual IResult")]
    public async Task TypedResults_MethodWhoseSignatureIsAContract_IsNotOffered(string contract, string declaration, string modifiers)
    {
        // Measured in Visual Studio with an IEndpoint handler, where the changed return type
        // ended the build with CS0738.
        var source = App("""
                    app.{|#0:MapGet|}("/products/{id}", new GetProduct().Handle);
            """) + $$"""

            {{contract}}
            public class {{declaration}}
            {
                {{modifiers}} Handle(int id) => id > 0 ? Results.Ok(new Product(id, "x")) : Results.NotFound();
            }
            """;
        await new CodeFixTest<MinimalApiResponseAnalyzer, TypedResultsCodeFixProvider>(source, source)
        {
            ExpectedDiagnostics = { Rba0001(0, "GET", "/products/{id}") },
        }.RunAsync();
    }

    [Fact]
    public async Task TypedResults_CallWithoutATypedResultsOverload_IsNotOffered()
    {
        // Offered in Visual Studio, and applying it changed nothing.
        var source = App("""
                    app.{|#0:MapPost|}("/products", (Product p) => Results.CreatedAtRoute("GetProduct", new { id = p.Id }, p));
            """);
        await new CodeFixTest<MinimalApiResponseAnalyzer, TypedResultsCodeFixProvider>(source, source)
        {
            ExpectedDiagnostics = { Rba0001(0, "POST", "/products") },
        }.RunAsync();
    }

    [Fact]
    public async Task Produces_AppendsOneLinePerResponse()
    {
        await new CodeFixTest<MinimalApiResponseAnalyzer, ProducesCodeFixProvider>(
            App("""
                    app.{|#0:MapGet|}("/products/{id}", (int id) =>
                        products.FirstOrDefault(p => p.Id == id) is { } product
                            ? Results.Ok(product)
                            : Results.NotFound(new ApiError("NOT_FOUND", "Product not found.")))
                        .WithTags("Products");
                    app.{|#1:MapDelete|}("/products/{id}", (int id) => id > 0 ? Results.NoContent() : Results.Problem(statusCode: 409));
            """),
            App("""
                    app.MapGet("/products/{id}", (int id) =>
                        products.FirstOrDefault(p => p.Id == id) is { } product
                            ? Results.Ok(product)
                            : Results.NotFound(new ApiError("NOT_FOUND", "Product not found.")))
                        .WithTags("Products")
                        .Produces<Product>()
                        .Produces<ApiError>(StatusCodes.Status404NotFound);
                    app.MapDelete("/products/{id}", (int id) => id > 0 ? Results.NoContent() : Results.Problem(statusCode: 409))
                        .Produces(StatusCodes.Status204NoContent)
                        .ProducesProblem(StatusCodes.Status409Conflict);
            """))
        {
            ExpectedDiagnostics = { Rba0001(0, "GET", "/products/{id}"), Rba0001(1, "DELETE", "/products/{id}") },
        }.RunAsync();
    }

    [Fact]
    public async Task Produces_PathsInAHelper_AreDeclaredToo()
    {
        const string helper = """

            public static class Auth
            {
                public static IResult Unauthorized() => Results.Json(new ApiError("UNAUTHENTICATED", "Authentication required."), statusCode: 401);
            }
            """;
        await new CodeFixTest<MinimalApiResponseAnalyzer, ProducesCodeFixProvider>(
            App("""
                    app.{|#0:MapGet|}("/orders", (HttpContext http) => http.Request.Headers.Authorization.Count == 0 ? Auth.Unauthorized() : Results.Ok(products));
            """) + helper,
            App("""
                    app.MapGet("/orders", (HttpContext http) => http.Request.Headers.Authorization.Count == 0 ? Auth.Unauthorized() : Results.Ok(products))
                        .Produces<List<Product>>()
                        .Produces<ApiError>(StatusCodes.Status401Unauthorized);
            """) + helper)
        {
            ExpectedDiagnostics = { Rba0001(0, "GET", "/orders") },
        }.RunAsync();
    }

    [Fact]
    public async Task ProducesResponseType_AddsOneAttributePerStatus()
    {
        const string usings = """
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Mvc;

            """;
        await new CodeFixTest<ControllerResponseAnalyzer, ProducesResponseTypeCodeFixProvider>(
            usings + """
            [ApiController]
            public class ProductsController : ControllerBase
            {
                /// <summary>One product.</summary>
                [HttpGet("{id}")]
                public IActionResult {|#0:Get|}(int id)
                {
                    if (id <= 0)
                        return BadRequest(new ApiError("INVALID", "Id must be positive."));
                    return id == 1 ? Ok(new Product(id, "Desk")) : NotFound();
                }

                public IActionResult {|#1:Delete|}(int id) => NoContent();
            }

            public record Product(int Id, string Name);
            public record ApiError(string Code, string Message);
            """,
            usings + """
            [ApiController]
            public class ProductsController : ControllerBase
            {
                /// <summary>One product.</summary>
                [HttpGet("{id}")]
                [ProducesResponseType<Product>(StatusCodes.Status200OK)]
                [ProducesResponseType<ApiError>(StatusCodes.Status400BadRequest)]
                [ProducesResponseType(StatusCodes.Status404NotFound)]
                public IActionResult Get(int id)
                {
                    if (id <= 0)
                        return BadRequest(new ApiError("INVALID", "Id must be positive."));
                    return id == 1 ? Ok(new Product(id, "Desk")) : NotFound();
                }

                [ProducesResponseType(StatusCodes.Status204NoContent)]
                public IActionResult Delete(int id) => NoContent();
            }

            public record Product(int Id, string Name);
            public record ApiError(string Code, string Message);
            """)
        {
            ExpectedDiagnostics =
            {
                new DiagnosticResult(Descriptors.UndeclaredActionResponses).WithLocation(0).WithArguments("Get", "IActionResult"),
                new DiagnosticResult(Descriptors.UndeclaredActionResponses).WithLocation(1).WithArguments("Delete", "IActionResult"),
            },
        }.RunAsync();
    }
}
