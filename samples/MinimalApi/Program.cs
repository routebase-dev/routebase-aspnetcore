using Routebase.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOpenApi();

var app = builder.Build();

// Serves the API reference at /routebase. It shows the document the build wrote.
app.MapRoutebaseApiReference(options => options.Title = "Orders API");

var orders = new Dictionary<int, Order>
{
    [1] = new(1, "Espresso beans", 2),
    [2] = new(2, "Paper filters", 5),
};

app.MapGet("/orders", () => TypedResults.Ok(orders.Values.ToList()))
    .WithTags("Orders")
    .WithSummary("List orders");

// Results.* tells the generator no type. The package reads the handler when it compiles the app, so the
// document describes the 200 with Order and the 404 with ApiError without a Produces call.
app.MapGet("/orders/{id:int}", (int id) =>
        orders.TryGetValue(id, out var order)
            ? Results.Ok(order)
            : Results.NotFound(new ApiError("ORDER_NOT_FOUND", $"There is no order {id}.")))
    .WithTags("Orders")
    .WithSummary("Get an order");

app.MapPost("/orders", (NewOrder input) =>
    {
        if (input.Quantity < 1)
            return Results.BadRequest(new ApiError("INVALID_QUANTITY", "The quantity must be at least 1."));

        var order = new Order(orders.Keys.Max() + 1, input.Product, input.Quantity);
        orders[order.Id] = order;
        return Results.Created($"/orders/{order.Id}", order);
    })
    .WithTags("Orders")
    .WithSummary("Create an order");

app.Run();

public record Order(int Id, string Product, int Quantity);

public record NewOrder(string Product, int Quantity);

public record ApiError(string Code, string Message);
