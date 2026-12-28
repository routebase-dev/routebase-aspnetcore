using System.Net;

namespace Routebase.ApiClient;

/// <summary>
/// Retries an HTTP send on transient failures (network errors, request
/// timeouts, HTTP 5xx and 429) so a flaky connection doesn't abort a CI docs push. Client
/// errors (4xx other than 429) are returned immediately — they are not transient. The send
/// factory is invoked afresh on each attempt because an <see cref="HttpRequestMessage"/> and
/// its content can only be sent once.
/// </summary>
public static class HttpRetry
{
    public const int DefaultMaxAttempts = 3;

    /// <summary>
    /// Executes <paramref name="send"/> with retries. <paramref name="delay"/> is invoked
    /// between attempts (1-based attempt number that just failed) — injectable so tests can
    /// pass a no-op instead of sleeping.
    /// </summary>
    public static async Task<HttpResponseMessage> ExecuteAsync(
        Func<CancellationToken, Task<HttpResponseMessage>> send,
        int maxAttempts,
        Func<int, CancellationToken, Task> delay,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var isLast = attempt >= maxAttempts;
            try
            {
                var response = await send(cancellationToken);
                if (isLast || !IsTransient(response.StatusCode))
                {
                    return response;
                }
                response.Dispose();
            }
            catch (HttpRequestException) when (!isLast)
            {
                // network failure — retry
            }
            catch (TaskCanceledException) when (!isLast && !cancellationToken.IsCancellationRequested)
            {
                // request timeout (not a caller-requested cancellation) — retry
            }

            await delay(attempt, cancellationToken);
        }
    }

    /// <summary>Default backoff: 200ms, 400ms, 600ms, … before each retry.</summary>
    public static Task DefaultDelayAsync(int attempt, CancellationToken cancellationToken)
        => Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), cancellationToken);

    private static bool IsTransient(HttpStatusCode statusCode)
        => (int)statusCode >= 500 || statusCode == HttpStatusCode.TooManyRequests;
}
