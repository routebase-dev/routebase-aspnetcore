using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Routebase.AspNetCore;

/// <summary>
/// Answers CORS for the Routebase app alone, so a test run started in the Routebase web app can call this app
/// from the browser tab with <c>fetch</c>. Only added while the app runs in Development
/// (<see cref="RoutebaseCors.Development"/>). Requests from any other origin pass untouched, and credentials are
/// never allowed.
/// </summary>
internal static class RoutebaseCorsMiddleware
{
    // Long enough that a suite does not preflight every case, short enough that a changed AppUrl takes effect.
    private const string PreflightMaxAgeSeconds = "600";

    /// <summary>The origin (scheme, host and port) of <paramref name="appUrl"/>, or null when it is not an http(s) URL.</summary>
    public static string? OriginOf(string appUrl) =>
        Uri.TryCreate(appUrl, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? uri.GetLeftPart(UriPartial.Authority)
            : null;

    public static RequestDelegate Create(RequestDelegate next, string appOrigin) => context =>
    {
        var origin = context.Request.Headers.Origin.ToString();
        if (!string.Equals(origin, appOrigin, StringComparison.OrdinalIgnoreCase))
            return next(context);

        var requestedMethod = context.Request.Headers.AccessControlRequestMethod.ToString();
        if (HttpMethods.IsOptions(context.Request.Method) && requestedMethod.Length > 0)
        {
            // The preflight is answered here; the app never sees it, so its routing cannot turn it into a 405.
            var headers = context.Response.Headers;
            headers.AccessControlAllowOrigin = appOrigin;
            headers.AccessControlAllowMethods = requestedMethod;
            // Echoed rather than "*": the wildcard does not cover Authorization (Fetch standard).
            var requestedHeaders = context.Request.Headers.AccessControlRequestHeaders.ToString();
            if (requestedHeaders.Length > 0)
                headers.AccessControlAllowHeaders = requestedHeaders;
            headers.AccessControlMaxAge = PreflightMaxAgeSeconds;
            headers.Append(HeaderNames.Vary, "Origin, Access-Control-Request-Method, Access-Control-Request-Headers");
            context.Response.StatusCode = StatusCodes.Status204NoContent;
            return Task.CompletedTask;
        }

        context.Response.OnStarting(static state =>
        {
            var (response, allowedOrigin) = ((HttpResponse, string))state;
            // An app policy that already answered for this origin wins; a second header would make the browser
            // reject the response.
            if (!response.Headers.ContainsKey(HeaderNames.AccessControlAllowOrigin))
            {
                response.Headers.AccessControlAllowOrigin = allowedOrigin;
                response.Headers.AccessControlExposeHeaders = "*";
                response.Headers.Append(HeaderNames.Vary, "Origin");
            }

            return Task.CompletedTask;
        }, (context.Response, appOrigin));

        return next(context);
    };
}
