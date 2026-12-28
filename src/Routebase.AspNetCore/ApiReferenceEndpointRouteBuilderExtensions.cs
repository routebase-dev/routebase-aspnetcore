using System.IO.Compression;
using System.Net;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Net.Http.Headers;

namespace Routebase.AspNetCore;

/// <summary>Maps the Routebase API reference page.</summary>
public static class ApiReferenceEndpointRouteBuilderExtensions
{
    private const string DocumentsSegment = "openapi";
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();
    private static readonly string[] GetAndHead = [HttpMethods.Get, HttpMethods.Head];

    // The page files change only with the package, so the build of this assembly is their
    // version. One tag for the gzip bytes and one for the unpacked bytes, because they differ.
    private static readonly string AssetVersion = typeof(ApiReferenceAssets).Assembly.ManifestModule.ModuleVersionId.ToString("N");
    private static readonly EntityTagHeaderValue CompressedAssetTag = new($"\"{AssetVersion}-gzip\"");
    private static readonly EntityTagHeaderValue AssetTag = new($"\"{AssetVersion}\"");

    /// <summary>
    /// Serves the API reference page at <c>/routebase</c> with the given options, for example
    /// <c>app.MapRoutebaseApiReference(options => options.ShowSchemas = false)</c>.
    /// </summary>
    /// <param name="endpoints">The app or route group to map the page on.</param>
    /// <param name="configure">Sets the options of the page.</param>
    /// <returns>The route group of the page, for example for <c>.RequireAuthorization()</c>.</returns>
    public static RouteGroupBuilder MapRoutebaseApiReference(
        this IEndpointRouteBuilder endpoints,
        Action<RoutebaseApiReferenceOptions> configure) =>
        endpoints.MapRoutebaseApiReference("/routebase", configure);

    /// <summary>
    /// Serves the API reference page at <paramref name="pattern"/>. By default it shows the OpenAPI
    /// document written at build time, so it works without a runtime document route. Returns the route
    /// group, so the page can be protected like any endpoint, for example with
    /// <c>.RequireAuthorization()</c>.
    /// </summary>
    /// <param name="endpoints">The app or route group to map the page on.</param>
    /// <param name="pattern">The path of the page, <c>/routebase</c> by default.</param>
    /// <param name="configure">Sets the options of the page, or null for the defaults.</param>
    /// <returns>The route group of the page.</returns>
    public static RouteGroupBuilder MapRoutebaseApiReference(
        this IEndpointRouteBuilder endpoints,
        string pattern = "/routebase",
        Action<RoutebaseApiReferenceOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var options = new RoutebaseApiReferenceOptions();
        configure?.Invoke(options);

        pattern = "/" + pattern.Trim('/');
        var lastSegment = pattern[(pattern.LastIndexOf('/') + 1)..];
        var buildDocument = FindBuildDocument(options.DocumentsDirectory, options.DocumentName, Assembly.GetEntryAssembly()?.GetName().Name);
        string? template = null;

        AllowRoutebaseApp(endpoints, options);

        var group = endpoints.MapGroup(pattern);

        // Every handler is a RequestDelegate (see Handle). The Delegate overloads of MapMethods
        // go through RequestDelegateFactory, which needs reflection, so a Native AOT publish of an app with
        // this package reported IL2104 and IL3053 against this assembly, errors under TreatWarningsAsErrors.
        group.MapMethods("/", GetAndHead, Handle(context =>
        {
            template ??= ReadTemplate(options);
            if (template is null)
                return Results.Problem("The API reference page is missing from Routebase.AspNetCore.", statusCode: StatusCodes.Status500InternalServerError);

            // Relative URLs resolve against the request URL: "/api/routebase" needs "routebase/apiref.js",
            // "/api/routebase/" needs "apiref.js". So path base and prefix-stripping proxies need nothing.
            var prefix = context.Request.Path.Value?.EndsWith('/') == true ? string.Empty : lastSegment + "/";
            var documentUrl = options.DocumentUrl is { Length: > 0 } url
                ? (url.StartsWith('/') ? context.Request.PathBase + url : url)
                : buildDocument is not null
                    ? $"{prefix}{DocumentsSegment}/{buildDocument}"
                    : context.Request.PathBase + "/openapi/v1.json";

            var html = template
                .Replace("href=\"apiref.css\"", $"href=\"{prefix}apiref.css\"", StringComparison.Ordinal)
                .Replace("src=\"apiref.js\"", $"src=\"{prefix}apiref.js\"", StringComparison.Ordinal)
                // The Routebase favicon, served from the page files like apiref.css.
                .Replace("href=\"favicon", $"href=\"{prefix}favicon", StringComparison.Ordinal)
                .Replace("__RB_DOCUMENT_URL__", WebUtility.HtmlEncode(documentUrl), StringComparison.Ordinal)
                // The app's path base: a build-time document has no servers, so the page calls the API
                // at <origin><path base> instead of the bare origin.
                .Replace("__RB_BASE_PATH__", WebUtility.HtmlEncode(context.Request.PathBase.Value ?? string.Empty), StringComparison.Ordinal)
                .Replace("__RB_TITLE__", WebUtility.HtmlEncode(options.Title ?? string.Empty), StringComparison.Ordinal)
                // The Schemas section and the schema pages, on unless the app turns them off.
                .Replace("__RB_SHOW_SCHEMAS__", options.ShowSchemas ? "true" : "false", StringComparison.Ordinal)
                // The Routebase toolbar, by default only where the page itself runs on localhost.
                .Replace("__RB_TOOLBAR__", options.Toolbar.ToString().ToLowerInvariant(), StringComparison.Ordinal)
                .Replace("__RB_APP_URL__", WebUtility.HtmlEncode(options.AppUrl.TrimEnd('/')), StringComparison.Ordinal);

            context.Response.Headers.CacheControl = "no-cache";
            return Results.Content(html, "text/html; charset=utf-8");
        })).ExcludeFromDescription();

        group.MapMethods($"/{DocumentsSegment}/{{file}}", GetAndHead, Handle(context =>
        {
            var file = context.Request.RouteValues["file"] as string;
            // Only names the folder lists, so a request can never leave it.
            var path = Directory.Exists(options.DocumentsDirectory)
                ? Directory.EnumerateFiles(options.DocumentsDirectory, "*.json")
                    .FirstOrDefault(p => string.Equals(Path.GetFileName(p), file, StringComparison.Ordinal))
                : null;
            if (path is null)
                return Results.NotFound();

            context.Response.Headers.CacheControl = "no-cache";
            // A validator, so a reload answers 304 instead of sending the document again.
            var info = new FileInfo(path);
            return Results.File(path, "application/json",
                lastModified: info.LastWriteTimeUtc,
                entityTag: new EntityTagHeaderValue($"\"{info.LastWriteTimeUtc.Ticks:x}-{info.Length:x}\""));
        })).ExcludeFromDescription();

        group.MapMethods("/{**path}", GetAndHead, Handle(context =>
        {
            if (context.Request.RouteValues["path"] is not string path
                || path.Contains("..", StringComparison.Ordinal) || path.Contains('\\') || path == "index.html")
                return Results.NotFound();
            // Page files are embedded gzip-compressed, only index.html is not.
            var compressed = options.OpenAsset(path + ".gz");
            if (compressed is null)
                return Results.NotFound();

            if (!ContentTypes.TryGetContentType(path, out var contentType))
                contentType = "application/octet-stream";
            // THIRD-PARTY-NOTICES.txt carries names beyond ASCII, and a browser guesses the
            // encoding of plain text that states none.
            else if (contentType == "text/plain")
                contentType = "text/plain; charset=utf-8";
            // chunks/ and assets/ carry a content hash in their names.
            context.Response.Headers.CacheControl = path.StartsWith("chunks/", StringComparison.Ordinal) || path.StartsWith("assets/", StringComparison.Ordinal)
                ? "public, max-age=31536000, immutable"
                : "no-cache";
            context.Response.Headers.Vary = "Accept-Encoding";
            if (AcceptsGzip(context.Request))
            {
                // A response that already carries Content-Encoding is left alone by response compression.
                context.Response.Headers.ContentEncoding = "gzip";
                return Results.Stream(compressed, contentType, entityTag: CompressedAssetTag);
            }
            return Results.Stream(new GZipStream(compressed, CompressionMode.Decompress), contentType, entityTag: AssetTag);
        })).ExcludeFromDescription();

        return group;
    }

    /// <summary>A handler as a <see cref="RequestDelegate"/> that runs the result it returns.</summary>
    private static RequestDelegate Handle(Func<HttpContext, IResult> handler) =>
        context => handler(context).ExecuteAsync(context);

    /// <summary>
    /// Lets the Routebase web app call this app from the browser while it runs in Development
    /// (<see cref="RoutebaseCors.Development"/>). The middleware sits where this call stands in the pipeline; a call
    /// on a route group cannot add one and leaves CORS to the app.
    /// </summary>
    private static void AllowRoutebaseApp(IEndpointRouteBuilder endpoints, RoutebaseApiReferenceOptions options)
    {
        if (options.Cors != RoutebaseCors.Development || endpoints is not IApplicationBuilder app)
            return;

        if (endpoints.ServiceProvider.GetService<IHostEnvironment>()?.IsDevelopment() != true)
            return;

        if (RoutebaseCorsMiddleware.OriginOf(options.AppUrl) is not { } appOrigin)
            return;

        app.Use(next => RoutebaseCorsMiddleware.Create(next, appOrigin));
    }

    /// <summary>
    /// The build-time document to show: "&lt;Project&gt;.json" for the default document, or
    /// "&lt;Project&gt;_&lt;name&gt;.json" for a named one (file names measured on ApiDescription.Server 10.0.15).
    /// The default one is the shortest name, because every named file starts with it.
    /// Same rule as the push (PushModeResolver.FindDocument in the build tool). A named document
    /// is matched exactly, with <paramref name="projectName"/> (the entry assembly) as the stem where the
    /// files start with it, else the stem of the default file, and only then a suffix match that is unique.
    /// </summary>
    internal static string? FindBuildDocument(string directory, string? documentName, string? projectName)
    {
        if (!Directory.Exists(directory))
            return null;
        var files = Directory.EnumerateFiles(directory, "*.json").Select(Path.GetFileName).OfType<string>().ToList();
        var shortest = files.OrderBy(f => f.Length).ThenBy(f => f, StringComparer.Ordinal).FirstOrDefault();
        if (documentName is not { Length: > 0 } name)
            return shortest;

        string? Named(string stem) => files.FirstOrDefault(f => string.Equals(f, $"{stem}_{name}.json", StringComparison.Ordinal));

        if (projectName is { Length: > 0 } project
            && files.Any(f => string.Equals(f, project + ".json", StringComparison.Ordinal) || f.StartsWith(project + "_", StringComparison.Ordinal)))
            return Named(project);

        if (shortest is not null && Named(Path.GetFileNameWithoutExtension(shortest)) is { } exact)
            return exact;

        var suffix = files.Where(f => f.EndsWith($"_{name}.json", StringComparison.Ordinal)).Take(2).ToList();
        return suffix.Count == 1 ? suffix[0] : null;
    }

    private static bool AcceptsGzip(HttpRequest request) =>
        request.GetTypedHeaders().AcceptEncoding.Any(e =>
            (e.Value.Equals("gzip", StringComparison.OrdinalIgnoreCase) || e.Value.Equals("*", StringComparison.Ordinal))
            && (e.Quality ?? 1) > 0);

    private static string? ReadTemplate(RoutebaseApiReferenceOptions options)
    {
        using var stream = options.OpenAsset("index.html");
        return stream is null ? null : new StreamReader(stream).ReadToEnd();
    }
}
