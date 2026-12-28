namespace Routebase.ApiClient;

/// <summary>
/// CLI exit codes for CI/CD integration.
/// </summary>
public static class ExitCodes
{
    public const int Success = 0;
    public const int TestsFailed = 1;
    public const int ConfigurationError = 2;
    public const int NetworkError = 3;
    public const int AuthenticationError = 4;
    public const int ResourceNotFound = 5;
    public const int ConflictError = 6;

    /// <summary>
    /// <c>docs push --preview</c> pushed the pages, but the portal preview failed to
    /// render or was not ready within the timeout. Kept apart from <see cref="NetworkError"/>
    /// because the push itself succeeded and the API answered; only the preview build did not.
    /// </summary>
    public const int PreviewFailed = 7;

    /// <summary>
    /// Maps an HTTP status from <c>RoutebaseApiException</c> to the exit code every command
    /// reports for it. This is the CLI's customer contract (see README, "Exit codes"), so a
    /// change here is a breaking change and needs a major <c>cli-v*</c> release.
    /// </summary>
    /// <remarks>
    /// <c>409</c> is deliberately NOT mapped here. Exit code 6 is published as a docs-specific
    /// conflict ("a page changed remotely since <c>docs pull</c>"), and only <c>promote</c>
    /// additionally treats a 409 that way — it arms 409 itself before delegating. Adding 409 to
    /// the shared mapping would silently change <c>run</c>, <c>list</c> and <c>scan</c> from 3
    /// to 6 — a second contract change, not a refactoring.
    /// </remarks>
    public static int FromHttpStatus(int statusCode) => statusCode switch
    {
        // 403 = authenticated, but the key lacks the permission or project scope.
        // Unified across all commands in 2.0.0; run and list used to fall through to 3.
        401 or 403 => AuthenticationError,
        404 => ResourceNotFound,
        // A 3xx lands here too: the client refuses to follow redirects (RedirectRefusingHandler),
        // because following one re-sends X-API-Key to the redirect target.
        _ => NetworkError
    };
}
