namespace Routebase.ApiClient;

/// <summary>
/// Turns every 3xx answer into a <see cref="RoutebaseApiException"/> instead of following it.
/// </summary>
/// <remarks>
/// The client sends its key as the custom header <c>X-API-Key</c> on every request. .NET strips
/// only <c>Authorization</c> when it follows a redirect, so an auto-followed 301 hands the key to
/// whatever host the <c>Location</c> names. The transport therefore runs with <c>AllowAutoRedirect = false</c>,
/// and this handler makes the redirect a readable error that names the target, so the user fixes
/// the base URL instead of the CLI guessing. The exception carries the 3xx status, which
/// <see cref="ExitCodes.FromHttpStatus"/> maps to <c>3</c> like any other answer from a
/// host that is not the Routebase API.
/// </remarks>
internal sealed class RedirectRefusingHandler(HttpMessageHandler innerHandler) : DelegatingHandler(innerHandler)
{
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        var status = (int)response.StatusCode;
        if (status is < 300 or > 399)
        {
            return response;
        }

        var location = response.Headers.Location;
        response.Dispose();
        throw new RoutebaseApiException(DescribeRedirect(status, request.RequestUri, location), status, null);
    }

    internal static string DescribeRedirect(int status, Uri? requestUri, Uri? location)
    {
        const string notFollowed = "The request was not repeated there, so the API key was not sent to it.";
        if (location is null)
        {
            return $"Routebase answered with a redirect ({status}) without a target. {notFollowed} Check the base URL.";
        }

        var target = !location.IsAbsoluteUri && requestUri is not null ? new Uri(requestUri, location) : location;
        var host = target.IsAbsoluteUri ? target.GetLeftPart(UriPartial.Authority) : target.OriginalString;
        return $"Routebase answered with a redirect ({status}) to {host}. {notFollowed} " +
               $"If that is your Routebase host, set the base URL to {host}.";
    }
}
