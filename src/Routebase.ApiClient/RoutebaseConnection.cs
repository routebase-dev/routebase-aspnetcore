using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Routebase.ApiClient;

/// <summary>
/// The HTTP connection to the Routebase API with an API key: cookieless, never following a redirect,
/// with retries and idempotency keys. Shared by the Routebase CLI and the build tool of
/// <c>Routebase.AspNetCore</c>.
/// </summary>
public sealed class RoutebaseConnection : IDisposable
{
    /// <summary>The Routebase API. Another host is passed as the base URL.</summary>
    public const string DefaultBaseUrl = "https://api.routebase.dev";

    private bool _disposed;

    /// <param name="region">
    /// Home region of the API key ("us"/"eu"). Sent as <c>X-RB-Region</c>, which routes the
    /// request to that region. Null (or anything other than us/eu) means no header, and the EU
    /// region answers.
    /// </param>
    public RoutebaseConnection(string baseUrl, string apiKey, string? region = null)
        : this(baseUrl, apiKey, region, CreateTransportHandler())
    {
    }

    /// <param name="transport">The handler that sends the request on the wire (a test seam). The
    /// redirect refusal is layered on top of it, so a stub transport sees exactly what the network
    /// would.</param>
    public RoutebaseConnection(string baseUrl, string apiKey, string? region, HttpMessageHandler transport)
    {
        Http = new HttpClient(new RedirectRefusingHandler(transport))
        {
            BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/")
        };
        Http.DefaultRequestHeaders.Add("X-API-Key", apiKey);
        Http.DefaultRequestHeaders.Add("Accept", "application/json");

        var normalizedRegion = RoutebaseRegion.Normalize(region);
        if (normalizedRegion is not null)
        {
            Http.DefaultRequestHeaders.Add("X-RB-Region", normalizedRegion);
        }

        Json = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
        };
    }

    public HttpClient Http { get; }

    public JsonSerializerOptions Json { get; }

    public static HttpClientHandler CreateTransportHandler() => new()
    {
        // Disable cookie handling: the API sets a CSRF cookie on every response (incl. GETs).
        // If the client stored and replayed it, state-changing requests (POST/PUT) would be
        // treated as cookie-authenticated and rejected with a CSRF failure — even though we
        // authenticate via X-API-Key. Staying cookieless keeps us on the pure API-key path.
        UseCookies = false,
        // Never follow a redirect: X-API-Key is a custom header, which .NET re-sends to the
        // redirect target (it strips only Authorization). RedirectRefusingHandler reports it.
        AllowAutoRedirect = false
    };

    public async Task<T> GetJsonAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var response = await SendWithRetryAsync(
            () => new HttpRequestMessage(HttpMethod.Get, path), cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken);
        return result ?? throw new RoutebaseApiException("Empty response from API", 0, null);
    }

    public async Task<TRes> SendJsonAsync<TReq, TRes>(
        HttpMethod method, string path, TReq body, CancellationToken cancellationToken)
    {
        using var response = await SendWithRetryAsync(
            JsonRequestFactory(method, path, body),
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var result = await response.Content.ReadFromJsonAsync<TRes>(Json, cancellationToken);
        return result ?? throw new RoutebaseApiException("Empty response from API", 0, null);
    }

    public async Task SendJsonNoContentAsync<TReq>(
        HttpMethod method, string path, TReq body, CancellationToken cancellationToken)
    {
        using var response = await SendWithRetryAsync(
            JsonRequestFactory(method, path, body),
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    /// <summary>
    /// SendWithRetryAsync repeats a write after a 5xx or a timeout, and the first attempt
    /// may have gone through. One key per logical call, created outside the factory so every attempt
    /// sends the same one, lets the server recognise the repeat.
    /// </summary>
    public Func<HttpRequestMessage> JsonRequestFactory<TReq>(HttpMethod method, string path, TReq body)
    {
        var idempotencyKey = $"\"{Guid.NewGuid()}\"";
        return () =>
        {
            var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body, options: Json) };
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
            return request;
        };
    }

    public Task<HttpResponseMessage> SendWithRetryAsync(
        Func<HttpRequestMessage> requestFactory, CancellationToken cancellationToken)
        => HttpRetry.ExecuteAsync(
            ct => Http.SendAsync(requestFactory(), ct),
            HttpRetry.DefaultMaxAttempts,
            HttpRetry.DefaultDelayAsync,
            cancellationToken);

    public static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new RoutebaseApiException(
                $"API request failed with status {response.StatusCode}",
                (int)response.StatusCode,
                error);
        }
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            Http.Dispose();
            _disposed = true;
        }
    }
}
