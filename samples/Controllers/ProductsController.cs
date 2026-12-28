using Microsoft.AspNetCore.Mvc;

namespace Controllers;

[ApiController]
[Route("products")]
public class ProductsController : ControllerBase
{
    private static readonly List<Product> Products =
    [
        new(1, "Espresso beans", 12.50m),
        new(2, "Paper filters", 3.20m),
    ];

    [HttpGet]
    [EndpointSummary("List products")]
    public ActionResult<IReadOnlyList<Product>> List() => Products;

    // Remove the two ProducesResponseType lines to see the suggestion RBA0002 in your IDE. Its fix reads
    // the Ok and NotFound calls and writes the lines back.
    [HttpGet("{id:int}")]
    [EndpointSummary("Get a product")]
    [ProducesResponseType<Product>(StatusCodes.Status200OK)]
    [ProducesResponseType<ApiError>(StatusCodes.Status404NotFound)]
    public IActionResult Get(int id)
    {
        var product = Products.Find(p => p.Id == id);
        if (product is null)
            return NotFound(new ApiError("PRODUCT_NOT_FOUND", $"There is no product {id}."));

        return Ok(product);
    }
}

public record Product(int Id, string Name, decimal Price);

public record ApiError(string Code, string Message);
