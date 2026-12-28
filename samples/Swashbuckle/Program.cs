using Routebase.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

// Swashbuckle describes the API, and the build writes that document to obj/ as JSON and YAML.
app.MapRoutebaseApiReference(options => options.Title = "Shipments API");

var shipments = new List<Shipment>
{
    new("DE-1001", "Berlin", ShipmentStatus.InTransit),
    new("DE-1002", "Hamburg", ShipmentStatus.Delivered),
};

app.MapGet("/shipments", () => TypedResults.Ok(shipments))
    .WithTags("Shipments");

app.MapGet("/shipments/{number}", (string number) =>
        shipments.Find(s => s.Number == number) is { } shipment
            ? Results.Ok(shipment)
            : Results.NotFound(new ApiError("SHIPMENT_NOT_FOUND", $"There is no shipment {number}.")))
    .WithTags("Shipments");

app.Run();

public record Shipment(string Number, string Destination, ShipmentStatus Status);

public enum ShipmentStatus { InTransit, Delivered }

public record ApiError(string Code, string Message);
