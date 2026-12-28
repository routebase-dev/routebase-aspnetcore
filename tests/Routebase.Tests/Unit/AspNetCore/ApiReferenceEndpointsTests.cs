using System.IO.Compression;
using System.Net;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Routebase.AspNetCore;

namespace Routebase.Tests.Unit.AspNetCore;

/// <summary>
/// MapRoutebaseApiReference serves the page, its files and the build-time document. The page
/// files come from an in-memory source here; the embedded ones are checked by the Packaging tests.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ApiReferenceEndpointsTests : IDisposable
{
    private const string Template = """
        <title>__RB_TITLE__</title>
        <link rel="icon" type="image/svg+xml" href="favicon.svg">
        <link rel="stylesheet" href="apiref.css">
        <script type="module" src="apiref.js"></script>
        <div id="rb-apiref" data-document-url="__RB_DOCUMENT_URL__" data-base-path="__RB_BASE_PATH__" data-show-schemas="__RB_SHOW_SCHEMAS__" data-toolbar="__RB_TOOLBAR__" data-app-url="__RB_APP_URL__"></div>
        """;

    private static readonly Dictionary<string, string> Files = new()
    {
        ["index.html"] = Template,
        ["apiref.js"] = "console.log('page')",
        ["apiref.css"] = "body{}",
        ["favicon.svg"] = "<svg/>",
        ["chunks/mermaid-abc123.js"] = "export{}",
        ["assets/brand-x1.woff2"] = "font",
        ["THIRD-PARTY-NOTICES.txt"] = "Copyright © 2021 Basement Studio",
    };

    private readonly string _documents = Path.Combine(Path.GetTempPath(), "rb-apiref-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        if (Directory.Exists(_documents))
            Directory.Delete(_documents, recursive: true);
    }

    [Theory]
    [InlineData("/routebase", "routebase/")]
    [InlineData("/routebase/", "")]
    public async Task Page_IsServedWithAssetUrlsRelativeToTheRequest(string requestPath, string expectedPrefix)
    {
        var response = await GetAsync(requestPath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/html");
        response.Headers.CacheControl!.NoCache.Should().BeTrue();
        var html = await response.Content.ReadAsStringAsync();
        html.Should().Contain($"href=\"{expectedPrefix}apiref.css\"").And.Contain($"src=\"{expectedPrefix}apiref.js\"");
    }

    [Fact]
    public async Task Page_WithBuildTimeDocuments_PointsAtTheDefaultDocument()
    {
        WriteDocument("MyApi.json");
        WriteDocument("MyApi_internal.json");

        var html = await GetPageAsync("/routebase");

        html.Should().Contain("data-document-url=\"routebase/openapi/MyApi.json\"");
    }

    [Fact]
    public async Task Page_WithDocumentName_PointsAtTheNamedBuildTimeDocument()
    {
        WriteDocument("MyApi.json");
        WriteDocument("MyApi_internal.json");

        var html = await GetPageAsync("/routebase/", o => o.DocumentName = "internal");

        html.Should().Contain("data-document-url=\"openapi/MyApi_internal.json\"");
    }

    [Fact]
    public async Task Page_WithDocumentUrl_PrefixesThePathBase()
    {
        WriteDocument("MyApi.json");

        var html = await GetPageAsync("/api/routebase", o => o.DocumentUrl = "/swagger/v1/swagger.json", pathBase: "/api");

        html.Should().Contain("data-document-url=\"/api/swagger/v1/swagger.json\"");
    }

    [Fact]
    public async Task Page_WithAbsoluteDocumentUrl_KeepsIt()
    {
        var html = await GetPageAsync("/routebase", o => o.DocumentUrl = "https://example.com/openapi.json");

        html.Should().Contain("data-document-url=\"https://example.com/openapi.json\"");
    }

    [Fact]
    public async Task Page_WithoutBuildTimeDocument_FallsBackToTheMicrosoftDefaultRoute()
    {
        var html = await GetPageAsync("/api/routebase", pathBase: "/api");

        html.Should().Contain("data-document-url=\"/api/openapi/v1.json\"");
    }

    [Theory]
    [InlineData(null, "/routebase", "")]
    [InlineData("/api", "/api/routebase", "/api")]
    public async Task Page_TellsTheScriptThePathBase(string? pathBase, string path, string expected)
    {
        // A build-time document has no servers; the page calls the API at origin + path base.
        var html = await GetPageAsync(path, pathBase: pathBase);

        html.Should().Contain($"data-base-path=\"{expected}\"");
    }

    [Fact]
    public async Task Page_Title_IsHtmlEncoded()
    {
        var html = await GetPageAsync("/routebase", o => o.Title = "Orders <API> & \"more\"");

        html.Should().Contain("<title>Orders &lt;API&gt; &amp; &quot;more&quot;</title>");
    }

    [Fact]
    public async Task Page_AtACustomPattern_IsServedThere()
    {
        await using var app = await StartAsync(_ => { }, pathBase: null, requireAuthorization: false, pattern: "/docs");
        using var client = app.GetTestClient();

        var page = await client.GetAsync("/docs");
        var standard = await client.GetAsync("/routebase");

        page.StatusCode.Should().Be(HttpStatusCode.OK);
        (await page.Content.ReadAsStringAsync()).Should().Contain("src=\"docs/apiref.js\"");
        standard.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Page_LinksTheFaviconWithTheRoutePrefix_AndServesIt()
    {
        var html = await GetPageAsync("/routebase");
        var icon = await GetAsync("/routebase/favicon.svg");

        html.Should().Contain("href=\"routebase/favicon.svg\"");
        icon.StatusCode.Should().Be(HttpStatusCode.OK);
        icon.Content.Headers.ContentType!.MediaType.Should().Be("image/svg+xml");
    }

    [Fact]
    public async Task Page_ShowsSchemasByDefault()
    {
        var html = await GetPageAsync("/routebase");

        html.Should().Contain("data-show-schemas=\"true\"");
    }

    [Fact]
    public async Task Page_ShowSchemasFalse_TellsThePageToHideThem()
    {
        var html = await GetPageAsync("/routebase", o => o.ShowSchemas = false);

        html.Should().Contain("data-show-schemas=\"false\"");
    }

    [Fact]
    public async Task Page_ShowsTheToolbarOnLocalhostByDefault_AndOpensTheRoutebaseApp()
    {
        var html = await GetPageAsync("/routebase");

        html.Should().Contain("data-toolbar=\"localhost\"").And.Contain("data-app-url=\"https://app.routebase.dev\"");
    }

    [Theory]
    [InlineData(RoutebaseToolbar.Always, "always")]
    [InlineData(RoutebaseToolbar.Never, "never")]
    public async Task Page_Toolbar_TellsThePageWhenToShowIt(RoutebaseToolbar toolbar, string expected)
    {
        var html = await GetPageAsync("/routebase", o => o.Toolbar = toolbar);

        html.Should().Contain($"data-toolbar=\"{expected}\"");
    }

    [Fact]
    public async Task Page_AppUrl_IsEncodedWithoutTrailingSlash()
    {
        var html = await GetPageAsync("/routebase", o => o.AppUrl = "https://routebase.example.com/?a=\"b\"&c/");

        html.Should().Contain("data-app-url=\"https://routebase.example.com/?a=&quot;b&quot;&amp;c\"");
    }

    [Fact]
    public async Task Page_WithoutTitle_LeavesItEmptyForTheScript()
    {
        var html = await GetPageAsync("/routebase");

        html.Should().Contain("<title></title>");
    }

    [Fact]
    public async Task BuildTimeDocument_IsServedAsJson()
    {
        WriteDocument("MyApi.json", """{"openapi":"3.1.1"}""");

        var response = await GetAsync("/routebase/openapi/MyApi.json");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        (await response.Content.ReadAsStringAsync()).Should().Be("""{"openapi":"3.1.1"}""");
    }

    [Theory]
    [InlineData("/routebase/openapi/Other.json")]
    [InlineData("/routebase/openapi/..%2Fsecret.json")]
    public async Task BuildTimeDocument_OutsideTheListedFiles_IsNotFound(string path)
    {
        WriteDocument("MyApi.json");
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(_documents)!, "secret.json"), "{}");

        var response = await GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("/routebase/apiref.js", "text/javascript", "no-cache")]
    [InlineData("/routebase/apiref.css", "text/css", "no-cache")]
    [InlineData("/routebase/chunks/mermaid-abc123.js", "text/javascript", "immutable")]
    [InlineData("/routebase/assets/brand-x1.woff2", "font/woff2", "immutable")]
    public async Task Asset_IsServedWithContentTypeAndCacheHeader(string path, string mediaType, string cache)
    {
        var response = await GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be(mediaType);
        response.Headers.CacheControl!.ToString().Should().Contain(cache);
    }

    [Fact]
    public async Task ThirdPartyNotices_AreServedAsUtf8Text()
    {
        // The license notices ship with the page files. Their names go beyond ASCII, and a
        // browser guesses the encoding of plain text that states none.
        var response = await GetAsync("/routebase/THIRD-PARTY-NOTICES.txt");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/plain");
        response.Content.Headers.ContentType.CharSet.Should().Be("utf-8");
        response.Headers.CacheControl!.ToString().Should().Contain("no-cache");
        (await response.Content.ReadAsStringAsync()).Should().Be("Copyright © 2021 Basement Studio");
    }

    [Theory]
    [InlineData("gzip, deflate, br")]
    [InlineData("*")]
    public async Task Asset_ForAClientThatAcceptsGzip_IsSentCompressed(string acceptEncoding)
    {
        var response = await GetAsync("/routebase/apiref.js", acceptEncoding: acceptEncoding);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentEncoding.Should().Equal("gzip");
        response.Headers.Vary.Should().Contain("Accept-Encoding");
        response.Content.Headers.ContentType!.MediaType.Should().Be("text/javascript");
        await using var unzipped = new GZipStream(await response.Content.ReadAsStreamAsync(), CompressionMode.Decompress);
        (await new StreamReader(unzipped).ReadToEndAsync()).Should().Be("console.log('page')");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("identity")]
    [InlineData("gzip;q=0, br")]
    public async Task Asset_ForAClientWithoutGzip_IsSentUnpacked(string? acceptEncoding)
    {
        var response = await GetAsync("/routebase/apiref.js", acceptEncoding: acceptEncoding);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentEncoding.Should().BeEmpty();
        response.Headers.Vary.Should().Contain("Accept-Encoding");
        (await response.Content.ReadAsStringAsync()).Should().Be("console.log('page')");
    }

    [Theory]
    [InlineData("/routebase/apiref.js.gz")]
    [InlineData("/routebase/unknown.js")]
    [InlineData("/routebase/../apiref.js")]
    [InlineData("/routebase/chunks/..%2F..%2Fapiref.js")]
    [InlineData("/routebase/index.html")]
    public async Task Asset_UnknownOrEscaping_IsNotFound(string path)
    {
        var response = await GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Page_WithRequireAuthorization_RejectsAnonymousRequests()
    {
        await using var app = await StartAsync(o => { }, pathBase: null, requireAuthorization: true);
        using var client = app.GetTestClient();

        var response = await client.GetAsync("/routebase");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    // The handlers are RequestDelegates (Native AOT). A filter on the returned group, for example
    // one that guards the page, still runs on every route and can still end the request.
    [InlineData("/routebase")]
    [InlineData("/routebase/apiref.js")]
    [InlineData("/routebase/openapi/MyApi.json")]
    public async Task Route_WithAnEndpointFilterOnTheGroup_RunsTheFilter(string path)
    {
        WriteDocument("MyApi.json");
        await using var app = await StartAsync(_ => { }, pathBase: null, requireAuthorization: false,
            configureGroup: group => group.AddEndpointFilter(async (context, next) =>
            {
                if (context.HttpContext.Request.Headers.ContainsKey("X-Blocked"))
                    return Results.StatusCode(StatusCodes.Status403Forbidden);
                context.HttpContext.Response.Headers["X-Filter"] = "ran";
                return await next(context);
            }));
        using var client = app.GetTestClient();

        var served = await SendAsync(client, HttpMethod.Get, path, null);
        using var blockedRequest = new HttpRequestMessage(HttpMethod.Get, path);
        blockedRequest.Headers.TryAddWithoutValidation("X-Blocked", "1");
        var blocked = await client.SendAsync(blockedRequest);

        served.StatusCode.Should().Be(HttpStatusCode.OK);
        served.Headers.GetValues("X-Filter").Should().Equal("ran");
        blocked.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public void FindBuildDocument_PicksTheShortestNameOrTheNamedOne()
    {
        WriteDocument("Shop.Api.json");
        WriteDocument("Shop.Api_admin.json");

        ApiReferenceEndpointRouteBuilderExtensions.FindBuildDocument(_documents, null, "Shop.Api").Should().Be("Shop.Api.json");
        ApiReferenceEndpointRouteBuilderExtensions.FindBuildDocument(_documents, "admin", "Shop.Api").Should().Be("Shop.Api_admin.json");
        ApiReferenceEndpointRouteBuilderExtensions.FindBuildDocument(_documents, "missing", "Shop.Api").Should().BeNull();
        ApiReferenceEndpointRouteBuilderExtensions.FindBuildDocument(Path.Combine(_documents, "none"), null, "Shop.Api").Should().BeNull();
    }

    [Theory]
    // Same rule as the push. "v2" next to "admin_v2" in a project named Shop_v1, in both orders
    // of registration (the folder lists them by name, the order of the writes is what differs).
    [InlineData("Shop_v1_admin_v2.json", "Shop_v1_v2.json")]
    [InlineData("Shop_v1_v2.json", "Shop_v1_admin_v2.json")]
    public void FindBuildDocument_NamedDocument_MatchesExactly(string first, string second)
    {
        WriteDocument("Shop_v1.json");
        WriteDocument(first);
        WriteDocument(second);

        ApiReferenceEndpointRouteBuilderExtensions.FindBuildDocument(_documents, "v2", "Shop_v1").Should().Be("Shop_v1_v2.json");
        ApiReferenceEndpointRouteBuilderExtensions.FindBuildDocument(_documents, "admin_v2", "Shop_v1").Should().Be("Shop_v1_admin_v2.json");
    }

    [Fact]
    public void FindBuildDocument_OwnFileNameOrAmbiguousSuffix_UsesTheDefaultStemAndNeverGuesses()
    {
        WriteDocument("api.json");
        WriteDocument("api_admin_v2.json");
        WriteDocument("api_v2.json");
        ApiReferenceEndpointRouteBuilderExtensions.FindBuildDocument(_documents, "v2", "Host").Should().Be("api_v2.json");

        File.Delete(Path.Combine(_documents, "api.json"));
        File.Delete(Path.Combine(_documents, "api_v2.json"));
        WriteDocument("api_x_v2.json");
        ApiReferenceEndpointRouteBuilderExtensions.FindBuildDocument(_documents, "v2", "Host").Should().BeNull();
    }

    [Theory]
    [InlineData("gzip")]
    [InlineData(null)]
    public async Task Asset_CarriesAnETag_AndAnswers304ToIfNoneMatch(string? acceptEncoding)
    {
        await using var app = await StartAsync(_ => { }, pathBase: null, requireAuthorization: false);
        using var client = app.GetTestClient();

        var first = await SendAsync(client, HttpMethod.Get, "/routebase/apiref.js", acceptEncoding);
        var tag = first.Headers.ETag;
        var second = await SendAsync(client, HttpMethod.Get, "/routebase/apiref.js", acceptEncoding, ifNoneMatch: tag?.Tag);

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        tag.Should().NotBeNull();
        second.StatusCode.Should().Be(HttpStatusCode.NotModified);
    }

    [Fact]
    public async Task Asset_GzipAndUnpacked_HaveDifferentETags()
    {
        await using var app = await StartAsync(_ => { }, pathBase: null, requireAuthorization: false);
        using var client = app.GetTestClient();

        var compressed = await SendAsync(client, HttpMethod.Get, "/routebase/apiref.js", "gzip");
        var unpacked = await SendAsync(client, HttpMethod.Get, "/routebase/apiref.js", null);

        compressed.Headers.ETag!.Tag.Should().NotBe(unpacked.Headers.ETag!.Tag);
    }

    [Fact]
    public async Task BuildTimeDocument_CarriesETagAndLastModified_AndAnswers304()
    {
        WriteDocument("MyApi.json", """{"openapi":"3.1.1"}""");
        await using var app = await StartAsync(_ => { }, pathBase: null, requireAuthorization: false);
        using var client = app.GetTestClient();

        var first = await SendAsync(client, HttpMethod.Get, "/routebase/openapi/MyApi.json", null);
        var second = await SendAsync(client, HttpMethod.Get, "/routebase/openapi/MyApi.json", null, ifNoneMatch: first.Headers.ETag?.Tag);

        first.StatusCode.Should().Be(HttpStatusCode.OK);
        first.Headers.ETag.Should().NotBeNull();
        first.Content.Headers.LastModified.Should().NotBeNull();
        second.StatusCode.Should().Be(HttpStatusCode.NotModified);
    }

    [Theory]
    [InlineData("/routebase")]
    [InlineData("/routebase/apiref.js")]
    [InlineData("/routebase/openapi/MyApi.json")]
    public async Task Head_IsAnsweredOnEveryRoute(string path)
    {
        WriteDocument("MyApi.json");
        await using var app = await StartAsync(_ => { }, pathBase: null, requireAuthorization: false);
        using var client = app.GetTestClient();

        var response = await SendAsync(client, HttpMethod.Head, path, null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, HttpMethod method, string path, string? acceptEncoding, string? ifNoneMatch = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (acceptEncoding is not null)
            request.Headers.TryAddWithoutValidation("Accept-Encoding", acceptEncoding);
        if (ifNoneMatch is not null)
            request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        var response = await client.SendAsync(request);
        await response.Content.LoadIntoBufferAsync();
        return response;
    }

    private void WriteDocument(string name, string content = "{}")
    {
        Directory.CreateDirectory(_documents);
        File.WriteAllText(Path.Combine(_documents, name), content);
    }

    private async Task<string> GetPageAsync(string path, Action<RoutebaseApiReferenceOptions>? configure = null, string? pathBase = null)
    {
        var response = await GetAsync(path, configure, pathBase);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<HttpResponseMessage> GetAsync(string path, Action<RoutebaseApiReferenceOptions>? configure = null, string? pathBase = null, string? acceptEncoding = null)
    {
        await using var app = await StartAsync(configure ?? (_ => { }), pathBase, requireAuthorization: false);
        using var client = app.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (acceptEncoding is not null)
            request.Headers.TryAddWithoutValidation("Accept-Encoding", acceptEncoding);
        var response = await client.SendAsync(request);
        await response.Content.LoadIntoBufferAsync();
        return response;
    }

    private async Task<WebApplication> StartAsync(Action<RoutebaseApiReferenceOptions> configure, string? pathBase, bool requireAuthorization, string? pattern = null,
        Action<RouteGroupBuilder>? configureGroup = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        if (requireAuthorization)
        {
            builder.Services.AddAuthentication("Test").AddScheme<AuthenticationSchemeOptions, NoUserHandler>("Test", _ => { });
            builder.Services.AddAuthorization();
        }

        var app = builder.Build();
        if (pathBase is not null)
            app.UsePathBase(pathBase);
        app.UseRouting();
        if (requireAuthorization)
        {
            app.UseAuthentication();
            app.UseAuthorization();
        }

        void Configure(RoutebaseApiReferenceOptions options)
        {
            // Like the package: index.html as is, every other file as <path>.gz.
            options.OpenAsset = path => path == "index.html"
                ? new MemoryStream(Encoding.UTF8.GetBytes(Template))
                : path.EndsWith(".gz", StringComparison.Ordinal) && Files.TryGetValue(path[..^3], out var text) && path != "index.html.gz"
                    ? new MemoryStream(Gzip(text))
                    : null;
            options.DocumentsDirectory = _documents;
            configure(options);
        }

        // Without a pattern through the overload that takes only the options (served at /routebase).
        var group = pattern is null
            ? app.MapRoutebaseApiReference(Configure)
            : app.MapRoutebaseApiReference(pattern, Configure);
        if (requireAuthorization)
            group.RequireAuthorization();
        configureGroup?.Invoke(group);

        await app.StartAsync();
        return app;
    }

    private sealed class NoUserHandler(
        Microsoft.Extensions.Options.IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        System.Text.Encodings.Web.UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    }

    private static byte[] Gzip(string text)
    {
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Optimal))
            gzip.Write(Encoding.UTF8.GetBytes(text));
        return buffer.ToArray();
    }
}
