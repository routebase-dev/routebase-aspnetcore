using Routebase.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddControllers();
builder.Services.AddOpenApi();

var app = builder.Build();

app.MapRoutebaseApiReference(options => options.Title = "Products API");
app.MapControllers();

app.Run();
