using Routebase.AspNetCore.Tool;

namespace Routebase.Tests.Unit.AspNetCore;

/// <summary>
/// RB1003 counts operations whose responses carry no body, the shape Microsoft's generator
/// writes for a handler that returns untyped IResult. Found with the Acme backend, where all 24
/// operations showed a bare 200.
/// Only GET operations count, because a success without a body is correct for many POST, PUT,
/// PATCH and DELETE handlers and the document cannot tell them from untyped IResult.
/// </summary>
[Trait("Category", "Unit")]
public class ResponseCoverageTests
{
    private const string Document = "/app/obj/Shop.json";

    private static string Operation(string responses) => "{\"responses\":{" + responses + "}}";

    private static string Doc(params (string Path, string Method, string Responses)[] operations)
    {
        var paths = operations.GroupBy(o => o.Path).Select(g =>
            $"\"{g.Key}\":{{{string.Join(",", g.Select(o => $"\"{o.Method}\":{Operation(o.Responses)}"))}}}");
        return "{\"openapi\":\"3.1.1\",\"paths\":{" + string.Join(",", paths) + "}}";
    }

    private const string Bare200 = "\"200\":{\"description\":\"OK\"}";
    private const string Typed200 = "\"200\":{\"description\":\"OK\",\"content\":{\"application/json\":{\"schema\":{\"$ref\":\"#/components/schemas/Product\"}}}}";

    [Fact]
    public void Check_GetOperationsWithABare200_CountsThemAndNamesExamples()
    {
        var json = Doc(
            ("/orders", "get", Bare200),
            ("/orders", "post", Bare200),
            ("/products", "get", Typed200),
            ("/customers", "get", Bare200),
            ("/admin", "get", Bare200),
            ("/reports", "get", Bare200));

        var warning = ResponseCoverage.Check(json, Document);

        warning.Should().StartWith($"{Document}(1,1): warning RB1003: 4 of 5 GET operations describe no response body, for example GET /orders, GET /customers, GET /admin and 1 more.")
            .And.Contain("most likely returns IResult without a declared type")
            .And.Contain("TypedResults").And.Contain("Produces<T>()").And.Contain("RoutebaseResponseHint");
    }

    [Theory]
    // TypedResults.Ok(), TypedResults.Accepted(...) and a handler without a return value write
    // exactly this, and for these methods it is a correct description.
    [InlineData("post", Bare200)]
    [InlineData("post", "\"202\":{\"description\":\"Accepted\"}")]
    [InlineData("put", Bare200)]
    [InlineData("patch", Bare200)]
    [InlineData("delete", Bare200)]
    public void Check_SuccessWithoutABodyOnAMethodOtherThanGet_IsSilent(string method, string responses)
    {
        ResponseCoverage.Check(Doc(("/orders/{id}", method, responses)), Document).Should().BeNull();
    }

    [Fact]
    public void Check_OtherMethodsBesideAGet_AreNeitherCountedNorPartOfTheTotal()
    {
        var json = Doc(("/orders", "get", Bare200), ("/orders", "post", Bare200), ("/orders/{id}", "delete", Bare200), ("/orders/{id}", "get", Typed200));

        ResponseCoverage.Check(json, Document).Should().Contain("1 of 2 GET operations describe no response body, for example GET /orders.");
    }

    [Fact]
    public void Check_EveryOperationTyped_IsSilent()
    {
        ResponseCoverage.Check(Doc(("/products", "get", Typed200)), Document).Should().BeNull();
    }

    [Fact]
    public void Check_ABodyOnAnyResponse_Counts()
    {
        // A typed 404 next to a bare 200 still means the handler declares something.
        var json = Doc(("/products/{id}", "get", Bare200 + ",\"404\":{\"description\":\"Not Found\",\"content\":{\"application/json\":{\"schema\":{\"type\":\"object\"}}}}"));

        ResponseCoverage.Check(json, Document).Should().BeNull();
    }

    [Theory]
    [InlineData("\"204\":{\"description\":\"No Content\"}")]
    [InlineData("\"304\":{\"description\":\"Not Modified\"}")]
    [InlineData("\"401\":{\"description\":\"Unauthorized\"}")]
    public void Check_ResponsesThatCarryNoBodyByDefinition_AreNotCounted(string responses)
    {
        ResponseCoverage.Check(Doc(("/orders/{id}", "get", responses)), Document).Should().BeNull();
    }

    [Fact]
    public void Check_DocumentWithoutPaths_IsSilent()
    {
        ResponseCoverage.Check("""{"openapi":"3.1.1","info":{"title":"x","version":"1"}}""", Document).Should().BeNull();
    }

    [Fact]
    public void Check_ParametersAndServersBesideOperations_AreNoOperations()
    {
        var json = """{"paths":{"/orders":{"parameters":[],"summary":"Orders","get":{"responses":{"200":{"description":"OK"}}}}}}""";

        ResponseCoverage.Check(json, Document).Should().Contain("1 of 1 GET operations");
    }
}
