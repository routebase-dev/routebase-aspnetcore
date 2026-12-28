namespace Routebase.ApiClient;

/// <summary>
/// The spec calls behind <c>routebase spec push</c> and <c>promote</c>, used by
/// the CLI and by the push from the build of <c>Routebase.AspNetCore</c>.
/// </summary>
public sealed class SpecPushClient(RoutebaseConnection connection)
{
    /// <summary>
    /// Lists the project's API specifications, so a spec can be named instead of forcing a
    /// GUID into the pipeline script.
    /// </summary>
    public Task<CliSpecListResult> ListSpecsAsync(Guid projectId, CancellationToken cancellationToken = default)
        => connection.GetJsonAsync<CliSpecListResult>($"api/projects/{projectId}/specs?take=200", cancellationToken);

    /// <summary>Lists a spec's versions, so "1.0.0" can be resolved to a version id.</summary>
    public Task<CliSpecVersionListResult> ListSpecVersionsAsync(
        Guid projectId, Guid specId, CancellationToken cancellationToken = default)
        => connection.GetJsonAsync<CliSpecVersionListResult>(
            $"api/projects/{projectId}/specs/{specId}/versions?take=200", cancellationToken);

    /// <summary>
    /// Pushes an OpenAPI file into a spec's draft, or previews the push with
    /// <paramref name="dryRun"/>. Returns status and body without throwing on 4xx, because a 400
    /// (unparsable file) and a 409 (conflicts) carry the details <see cref="SpecPushOutcome"/>
    /// turns into output and an exit code. Network errors and 5xx after the retries still throw.
    /// </summary>
    public async Task<(int StatusCode, string Body)> PushSpecDraftAsync(
        Guid projectId,
        Guid specId,
        CliSpecDraftPushRequest request,
        bool dryRun,
        CancellationToken cancellationToken = default)
    {
        var path = $"api/projects/{projectId}/specs/{specId}/push" + (dryRun ? "/preview" : "");
        using var response = await connection.SendWithRetryAsync(
            connection.JsonRequestFactory(HttpMethod.Post, path, request),
            cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if ((int)response.StatusCode >= 500)
        {
            throw new RoutebaseApiException(
                $"API request failed with status {(int)response.StatusCode}", (int)response.StatusCode, body);
        }

        return ((int)response.StatusCode, body);
    }

    /// <summary>
    /// The API rating of one version (Pro and up). Status and body come back raw, so the
    /// caller can tell a plan gate or a missing permission from a result.
    /// </summary>
    public Task<(int StatusCode, string Body)> GetRatingAsync(
        Guid projectId, Guid specId, Guid versionId, CancellationToken cancellationToken = default)
        => SendRawAsync(
            () => new HttpRequestMessage(HttpMethod.Get, $"api/projects/{projectId}/specs/{specId}/rating?versionId={versionId}"),
            cancellationToken);

    /// <summary>
    /// The style-guide report of one version. With a version the server lints only that
    /// version and sends no notification, because a build check is not a lifecycle event.
    /// </summary>
    public Task<(int StatusCode, string Body)> LintAsync(
        Guid projectId, Guid specId, Guid versionId, CancellationToken cancellationToken = default)
        => SendRawAsync(
            () => new HttpRequestMessage(HttpMethod.Post, $"api/projects/{projectId}/specs/{specId}/style-guide/validate?versionId={versionId}"),
            cancellationToken);

    private async Task<(int StatusCode, string Body)> SendRawAsync(
        Func<HttpRequestMessage> request, CancellationToken cancellationToken)
    {
        using var response = await connection.SendWithRetryAsync(request, cancellationToken);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken));
    }
}
