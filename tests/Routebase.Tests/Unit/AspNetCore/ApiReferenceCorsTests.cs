using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Routebase.AspNetCore;

namespace Routebase.Tests.Unit.AspNetCore;

/// <summary>
/// While the app runs in Development, MapRoutebaseApiReference lets the Routebase app call the app from
/// the browser, so test runs started in the Routebase web app reach the developer's local API. Only the origin of
/// AppUrl, never credentials, never outside Development.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ApiReferenceCorsTests
{
    private const string AppOrigin = "https://app.routebase.dev";

    [Fact]
    public async Task Preflight_FromTheRoutebaseApp_IsAnsweredWithTheRequestedMethodAndHeaders()
    {
        await using var app = await StartAsync(Environments.Development);

        var response = await SendAsync(app, Preflight("/orders", AppOrigin, "POST", "authorization, content-type"));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        Header(response, "Access-Control-Allow-Origin").Should().Be(AppOrigin);
        Header(response, "Access-Control-Allow-Methods").Should().Be("POST");
        Header(response, "Access-Control-Allow-Headers").Should().Be("authorization, content-type");
        Header(response, "Access-Control-Max-Age").Should().Be("600");
        response.Headers.Contains("Access-Control-Allow-Credentials").Should().BeFalse();
    }

    [Fact]
    public async Task MinimalApiEndpoint_CalledFromTheRoutebaseApp_AllowsTheOriginAndExposesHeaders()
    {
        await using var app = await StartAsync(Environments.Development);

        var response = await SendAsync(app, Get("/orders", AppOrigin));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        Header(response, "Access-Control-Allow-Origin").Should().Be(AppOrigin);
        Header(response, "Access-Control-Expose-Headers").Should().Be("*");
        response.Headers.Vary.Should().Contain("Origin");
        response.Headers.Contains("Access-Control-Allow-Credentials").Should().BeFalse();
    }

    [Fact]
    public async Task ControllerAction_CalledFromTheRoutebaseApp_AllowsTheOrigin()
    {
        await using var app = await StartAsync(Environments.Development, withController: true);

        var response = await SendAsync(app, Get("/cors-probe", AppOrigin));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        Header(response, "Access-Control-Allow-Origin").Should().Be(AppOrigin);
    }

    [Fact]
    public async Task AnotherOrigin_GetsNoCorsHeaders()
    {
        await using var app = await StartAsync(Environments.Development);

        var preflight = await SendAsync(app, Preflight("/orders", "https://evil.example", "GET", "authorization"));
        var request = await SendAsync(app, Get("/orders", "https://evil.example"));

        preflight.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
        request.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
    }

    [Fact]
    public async Task OutsideDevelopment_TheAppIsUnchanged()
    {
        await using var app = await StartAsync(Environments.Production);

        var preflight = await SendAsync(app, Preflight("/orders", AppOrigin, "GET", "authorization"));
        var request = await SendAsync(app, Get("/orders", AppOrigin));

        preflight.StatusCode.Should().NotBe(HttpStatusCode.NoContent);
        preflight.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
        request.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
    }

    [Fact]
    public async Task CorsNever_TheAppIsUnchanged()
    {
        await using var app = await StartAsync(Environments.Development, configure: o => o.Cors = RoutebaseCors.Never);

        var response = await SendAsync(app, Get("/orders", AppOrigin));

        response.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
    }

    [Fact]
    public async Task CustomAppUrl_AllowsItsOriginOnly()
    {
        await using var app = await StartAsync(Environments.Development, configure: o => o.AppUrl = "https://routebase.example.com/");

        var dev = await SendAsync(app, Get("/orders", "https://routebase.example.com"));
        var prod = await SendAsync(app, Get("/orders", AppOrigin));

        Header(dev, "Access-Control-Allow-Origin").Should().Be("https://routebase.example.com");
        prod.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
    }

    [Fact]
    public async Task NextToTheAppsOwnCorsForEveryOrigin_ThereIsExactlyOneAllowOriginHeader()
    {
        await using var app = await StartAsync(
            Environments.Development,
            configureServices: s => s.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod())),
            useAppCors: true);

        var response = await SendAsync(app, Get("/orders", AppOrigin));

        response.Headers.GetValues("Access-Control-Allow-Origin").Should().ContainSingle();
    }

    [Fact]
    public async Task NextToTheAppsOwnCorsForAnotherOrigin_BothOriginsWork()
    {
        await using var app = await StartAsync(
            Environments.Development,
            configureServices: s => s.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins("https://shop.example").AllowAnyHeader())),
            useAppCors: true);

        var routebase = await SendAsync(app, Get("/orders", AppOrigin));
        var shop = await SendAsync(app, Get("/orders", "https://shop.example"));

        Header(routebase, "Access-Control-Allow-Origin").Should().Be(AppOrigin);
        Header(shop, "Access-Control-Allow-Origin").Should().Be("https://shop.example");
    }

    [Fact]
    public async Task MappedOnARouteGroup_AddsNoMiddleware()
    {
        await using var app = await StartAsync(Environments.Development, mapOnGroup: true);

        var response = await SendAsync(app, Get("/orders", AppOrigin));

        response.Headers.Contains("Access-Control-Allow-Origin").Should().BeFalse();
    }

    private static HttpRequestMessage Preflight(string path, string origin, string method, string headers)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, path);
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", method);
        request.Headers.Add("Access-Control-Request-Headers", headers);
        return request;
    }

    private static HttpRequestMessage Get(string path, string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Authorization", "Bearer local");
        return request;
    }

    private static string? Header(HttpResponseMessage response, string name) =>
        response.Headers.TryGetValues(name, out var values) ? string.Join(", ", values) : null;

    private static async Task<HttpResponseMessage> SendAsync(WebApplication app, HttpRequestMessage request)
    {
        using var client = app.GetTestClient();
        var response = await client.SendAsync(request);
        await response.Content.LoadIntoBufferAsync();
        return response;
    }

    private static async Task<WebApplication> StartAsync(
        string environment,
        Action<RoutebaseApiReferenceOptions>? configure = null,
        Action<IServiceCollection>? configureServices = null,
        bool useAppCors = false,
        bool withController = false,
        bool mapOnGroup = false)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        configureServices?.Invoke(builder.Services);
        if (withController)
        {
            builder.Services.AddControllers().ConfigureApplicationPartManager(parts =>
            {
                parts.FeatureProviders.Clear();
                parts.FeatureProviders.Add(new OnlyProbeController());
            });
        }

        var app = builder.Build();
        if (mapOnGroup)
            app.MapGroup("/docs").MapRoutebaseApiReference(o => configure?.Invoke(o));
        else
            app.MapRoutebaseApiReference(o => configure?.Invoke(o));
        if (useAppCors)
            app.UseCors();

        app.MapGet("/orders", () => Results.Json(new[] { new { id = 1 } }));
        if (withController)
            app.MapControllers();

        await app.StartAsync();
        return app;
    }

    [ApiController]
    [Route("cors-probe")]
    public sealed class CorsProbeController : ControllerBase
    {
        [HttpGet]
        public IActionResult Get() => Ok(new { probe = true });
    }

    /// <summary>Finds only <see cref="CorsProbeController"/>, so no other type in this assembly becomes a controller.</summary>
    private sealed class OnlyProbeController : ControllerFeatureProvider
    {
        protected override bool IsController(TypeInfo typeInfo) => typeInfo.AsType() == typeof(CorsProbeController);
    }
}
