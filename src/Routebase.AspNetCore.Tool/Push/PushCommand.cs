using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using Routebase.ApiClient;

namespace Routebase.AspNetCore.Tool.Push;

/// <summary>
/// <c>rb-openapi push</c>, one call per linked document, from the package targets.
/// Uses the same client and the same outcome rules as <c>routebase spec push</c>, so the push
/// from a build and the push from the CLI behave alike. Always exits 0; problems come back as
/// warnings, or errors with <c>--fail-on-error</c>.
/// <para>
/// Every real push asks for the breaking-change gate. <c>--on-breaking</c>
/// (<c>RoutebasePushOnBreaking</c>) says what a push with breaking changes does: <c>Error</c> (default)
/// and <c>Warning</c> let Routebase refuse it and report RB1111 as that, <c>Accept</c> takes the changes.
/// </para>
/// </summary>
internal static class PushCommand
{
    /// <summary>The Routebase preview of a local or non-default-branch build
    /// waits at most this long in all, retries included. An estimate, not a measured value. Settable only
    /// for the tests.</summary>
    internal static TimeSpan PreviewBudget { get; set; } = TimeSpan.FromSeconds(30);

    public static async Task<int> RunAsync(string[] args, Func<string, string?> environment, TextWriter output)
    {
        var options = Parse(args);
        try
        {
            await RunCoreAsync(options, environment, output);
        }
        catch (Exception e)
        {
            // No failure of the tool may fail the customer's build. Reached only by what the
            // inner catches do not know, for example an unreadable file list.
            var reporter = new PushReporter(options.GetValueOrDefault("project-file") ?? "Routebase",
                options.GetValueOrDefault("spec") ?? string.Empty, IsTrue(options.GetValueOrDefault("fail-on-error")));
            output.WriteLine(reporter.Diagnostic(PushReporter.Failed, $"The push failed: {e.Message}"));
        }
        return 0;
    }

    private static async Task RunCoreAsync(Dictionary<string, string> options, Func<string, string?> environment, TextWriter output)
    {
        var fileList = options.GetValueOrDefault("file-list") ?? string.Empty;
        var projectFile = options.GetValueOrDefault("project-file") ?? "Routebase";
        var spec = options.GetValueOrDefault("spec") ?? string.Empty;
        var documentName = options.GetValueOrDefault("document");
        var lineOption = options.GetValueOrDefault("line");
        var failOnError = IsTrue(options.GetValueOrDefault("fail-on-error"));

        var files = File.Exists(fileList) ? File.ReadAllLines(fileList).Where(l => l.Length > 0).ToList() : [];
        var document = PushModeResolver.FindDocument(files, documentName, options.GetValueOrDefault("project-name"));
        var onBreakingOption = options.GetValueOrDefault("on-breaking");
        var onBreakingKnown = PushModeResolver.TryParseOnBreaking(onBreakingOption, out var onBreaking);
        var reporter = new PushReporter(document ?? projectFile, spec, failOnError, onBreaking);

        var mode = options.GetValueOrDefault("mode") is { Length: > 0 } m ? m : "Auto";
        if (!PushModeResolver.IsKnownMode(mode))
        {
            output.WriteLine(reporter.Diagnostic(PushReporter.Configuration, $"RoutebasePush is '{mode}'. Use Auto, Always or Never."));
            return;
        }
        if (!onBreakingKnown)
        {
            output.WriteLine(reporter.Diagnostic(PushReporter.Configuration, $"RoutebasePushOnBreaking is '{onBreakingOption}'. Use Error, Warning or Accept."));
            return;
        }
        if (document is null)
        {
            output.WriteLine(reporter.Diagnostic(PushReporter.Configuration, documentName is { Length: > 0 }
                ? $"RoutebaseSpecLink '{spec}' names the document '{documentName}', but the build wrote no such document."
                : $"RoutebaseSpecLink '{spec}' needs a generated OpenAPI document, but the build wrote none."));
            return;
        }
        // The Line metadata of the link names a major version line; empty means none.
        int? versionLine = null;
        if (!string.IsNullOrWhiteSpace(lineOption))
        {
            if (!VersionLine.TryParse(lineOption, out var major))
            {
                output.WriteLine(reporter.Diagnostic(PushReporter.Configuration,
                    $"RoutebaseSpecLink '{spec}' has the Line '{lineOption}'. {VersionLine.InvalidMessage(lineOption)}"));
                return;
            }
            versionLine = major;
        }
        if (!Guid.TryParse(options.GetValueOrDefault("project"), out var projectId))
        {
            output.WriteLine(reporter.Diagnostic(PushReporter.Configuration, "RoutebaseProject must be the ID of a Routebase project."));
            return;
        }

        var dryRun = false;
        string? baseUrl = null;
        CancellationTokenSource? timeout = null;
        try
        {
            var apiKey = environment("ROUTEBASE_API_KEY");
            var content = await File.ReadAllTextAsync(document);
            var stateDir = options.GetValueOrDefault("state-dir") ?? Path.GetTempPath();
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
            baseUrl = Coalesce(options.GetValueOrDefault("base-url"), environment("ROUTEBASE_BASE_URL"), RoutebaseConnection.DefaultBaseUrl);
            var region = Coalesce(options.GetValueOrDefault("region"), environment("ROUTEBASE_REGION"), null);
            // The marker of the last preview covers the target like the pushed state. Keyed by the
            // document alone, a document linked to two specs previewed for the first one only, and the
            // second never said what a push would change.
            var previewFile = PreviewStateFile(stateDir, document, projectId, spec, baseUrl!, region, versionLine);
            var changed = !File.Exists(previewFile) || await File.ReadAllTextAsync(previewFile) != hash;

            var isCi = PushModeResolver.IsCi(environment);
            var isDefaultBranch = isCi
                ? CiBranch.IsDefault(CiBranch.Detect(environment, CiBranch.ReadFileOrNull), options.GetValueOrDefault("push-branch"))
                : null;
            var action = PushModeResolver.Resolve(mode, isCi, isDefaultBranch, !string.IsNullOrEmpty(apiKey), changed);
            switch (action)
            {
                case PushAction.Skip:
                    return;
                case PushAction.BranchUnknown:
                    output.WriteLine(reporter.Diagnostic(PushReporter.BranchUnknown,
                        $"This CI build does not say which branch it runs on, so '{Path.GetFileName(document)}' was not pushed to '{spec}'. RoutebasePush=Auto pushes only from the default branch. Set RoutebasePush to Always in the job that builds your default branch."));
                    return;
                case PushAction.MissingKey:
                    output.WriteLine(reporter.Diagnostic(PushReporter.MissingKey,
                        $"No API key, so '{Path.GetFileName(document)}' was not pushed to '{spec}'. Set the environment variable ROUTEBASE_API_KEY, for example from a CI secret."));
                    return;
            }

            dryRun = action == PushAction.Preview;
            var overwrite = IsTrue(options.GetValueOrDefault("overwrite"));
            var folders = IsTrue(options.GetValueOrDefault("folders-from-tags"));

            // A CI job that runs build, test and publish built the app three times and pushed the
            // same document three times, each with its rating and lint. The fingerprint of the last good
            // push covers the target too, so a document linked to another spec or host pushes again.
            var pushedFile = PushedStateFile(stateDir, document, projectId, spec, baseUrl!, region, versionLine);
            var pushedFingerprint = Fingerprint(hash, overwrite, folders);
            if (!dryRun && File.Exists(pushedFile) && await File.ReadAllTextAsync(pushedFile) == pushedFingerprint)
            {
                output.WriteLine(BuildOutput.Message($"Routebase: '{Path.GetFileName(document)}' is unchanged since the last push to '{spec}' from this build folder, nothing pushed."));
                return;
            }

            // A preview runs on every local build, so a host that accepts and never answers must
            // not hold the build for minutes (measured 5:01 with the default HttpClient timeout and three
            // attempts). HttpRetry does not retry once this token is cancelled. A real push keeps the client
            // as it is, like routebase spec push.
            using var budget = dryRun ? new CancellationTokenSource(PreviewBudget) : new CancellationTokenSource();
            timeout = budget;
            var token = budget.Token;
            using var connection = new RoutebaseConnection(baseUrl!, apiKey!, region);
            var client = new SpecPushClient(connection);
            Guid specId;
            if (!SpecResolver.TryParseId(spec, out specId))
            {
                var specs = await client.ListSpecsAsync(projectId, token);
                var resolved = SpecResolver.ResolveSpecByName(spec, specs.Items);
                if (resolved is null)
                {
                    output.WriteLine(reporter.Diagnostic(PushReporter.Configuration,
                        SpecResolver.BuildSpecNotFoundMessage(spec, specs.Items).ReplaceLineEndings(" ")));
                    return;
                }
                specId = resolved.Value;
            }

            var (status, body) = await client.PushSpecDraftAsync(
                projectId, specId,
                new CliSpecDraftPushRequest(content, null, null, overwrite ? true : null, folders ? true : null,
                    // The preview route knows no gate, so only a real push carries the field.
                    dryRun ? null : onBreaking == OnBreaking.Accept ? SpecPushOnBreaking.Accept : SpecPushOnBreaking.Refuse,
                    versionLine),
                dryRun,
                token);

            var outcome = SpecPushOutcome.Evaluate(status, body, dryRun, overwrite);
            // Routebase answers 2xx only with a successful push result (a failed one is a 400).
            // Any other 2xx body, such as the HTML of a proxy for a spec linked by its ID, read "The push
            // failed: no details", and a preview stored the document's hash and stayed silent afterwards.
            if (status is >= 200 and < 300 && outcome.Result is not { Success: true })
            {
                output.WriteLine(reporter.Diagnostic(PushReporter.Failed, NotRoutebase(baseUrl, $"It answered {status} without a push result.")));
                return;
            }
            foreach (var line in reporter.Report(outcome, dryRun))
                output.WriteLine(line);

            if (dryRun && status is >= 200 and < 300)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(previewFile)!);
                await File.WriteAllTextAsync(previewFile, hash, CancellationToken.None);
            }
            // Only an applied push counts; a conflict or a refusal pushes again on the next build.
            if (!dryRun && outcome.Result is { Success: true, Applied: true } && outcome.ExitCode == ExitCodes.Success)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(pushedFile)!);
                await File.WriteAllTextAsync(pushedFile, pushedFingerprint, CancellationToken.None);
            }

            // After a refusal the last good push no longer stands for what this folder asks
            // Routebase to take. With the state left in place, a build after the change was taken back found
            // its document "unchanged since the last push" and pushed nothing, so the open decision stayed
            // acceptable in the app although the code matched the contract again. Without the state that
            // build pushes, and an applied push closes the decision.
            if (!dryRun && outcome.IsBreakingRefusal && File.Exists(pushedFile))
                File.Delete(pushedFile);

            // Rating and style guide of the draft just pushed. Only after a real push: a
            // preview writes nothing, so the draft would not match the document yet.
            if (!dryRun && !string.Equals(options.GetValueOrDefault("rating"), "false", StringComparison.OrdinalIgnoreCase)
                && outcome.Result is { Success: true, SpecVersionPublicId: { } versionId })
            {
                var quality = new QualityReporter(document, spec,
                    QualityReporter.BuildReportLink(baseUrl!, projectId, specId, versionId));
                foreach (var line in await QualityLinesAsync(quality, () => client.GetRatingAsync(projectId, specId, versionId), "API rating", quality.ReportRating))
                    output.WriteLine(line);
                foreach (var line in await QualityLinesAsync(quality, () => client.LintAsync(projectId, specId, versionId), "style-guide report", quality.ReportLint))
                    output.WriteLine(line);
            }
        }
        catch (RoutebaseApiException e)
        {
            output.WriteLine(reporter.Diagnostic(PushReporter.Failed, $"Routebase answered {e.StatusCode}: {e.Message}"));
        }
        catch (OperationCanceledException) when (dryRun && timeout?.IsCancellationRequested == true)
        {
            output.WriteLine(reporter.Diagnostic(PushReporter.Failed,
                $"Routebase did not answer within {PreviewBudget.TotalSeconds:0} seconds at {baseUrl}, so no preview was made."));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or UriFormatException)
        {
            output.WriteLine(reporter.Diagnostic(PushReporter.Failed, $"Routebase could not be reached at {baseUrl}: {e.Message}"));
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            // Measured with a host that answered 200 with HTML, which ended the build with MSB3073.
            output.WriteLine(reporter.Diagnostic(PushReporter.Failed, NotRoutebase(baseUrl, $"It did not answer with JSON. {e.Message}")));
        }
        catch (Exception e)
        {
            output.WriteLine(reporter.Diagnostic(PushReporter.Failed, $"The push failed: {e.Message}"));
        }
    }

    /// <summary>
    /// The state of the last good push of one document into one target. The target is part of the
    /// name, so two links of one document keep apart; a fresh CI checkout has no state and pushes once.
    /// The line is part of the target, so a link moved to another line pushes again. Without a
    /// line the name stays as before, so an update of the package does not push every document once more.
    /// </summary>
    internal static string PushedStateFile(string stateDir, string document, Guid projectId, string spec, string baseUrl, string? region, int? line = null) =>
        StateFile(stateDir, document, "pushed", projectId, spec, baseUrl, region, line);

    /// <summary>The document a local or pull request build last previewed for one target.</summary>
    internal static string PreviewStateFile(string stateDir, string document, Guid projectId, string spec, string baseUrl, string? region, int? line = null) =>
        StateFile(stateDir, document, "preview", projectId, spec, baseUrl, region, line);

    private static string StateFile(string stateDir, string document, string kind, Guid projectId, string spec, string baseUrl, string? region, int? line)
    {
        var target = $"{projectId:N}|{spec}|{baseUrl.TrimEnd('/').ToLowerInvariant()}|{RoutebaseRegion.Normalize(region)}";
        if (line is not null) target += $"|line={line}";
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target)))[..16].ToLowerInvariant();
        return Path.Combine(stateDir, $"{Path.GetFileName(document)}.{kind}-{key}.sha256");
    }

    /// <summary>The document's hash plus the switches that change what a push writes.</summary>
    internal static string Fingerprint(string documentHash, bool overwrite, bool foldersFromTags) =>
        $"{documentHash}|overwrite={overwrite}|folders={foldersFromTags}";

    /// <summary>The text for an answer that is not the Routebase API's, with what was seen as <paramref name="detail"/>.</summary>
    private static string NotRoutebase(string? baseUrl, string detail) =>
        $"The host at {baseUrl} is probably not the Routebase API. {detail} Check RoutebaseBaseUrl or ROUTEBASE_BASE_URL, and a proxy between the build and Routebase.";

    /// <summary>A failed rating or lint call after a good push is one warning, never a failed push.</summary>
    private static async Task<IReadOnlyList<string>> QualityLinesAsync(
        QualityReporter quality,
        Func<Task<(int StatusCode, string Body)>> call,
        string what,
        Func<int, string, IReadOnlyList<string>> report)
    {
        try
        {
            var (status, body) = await call();
            return report(status, body);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or RoutebaseApiException)
        {
            return [quality.NetworkFailure(what, e.Message)];
        }
    }

    internal static Dictionary<string, string> Parse(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
                continue;
            var name = args[i][2..];
            var value = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : "true";
            options[name] = value;
        }
        return options;
    }

    private static bool IsTrue(string? value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    private static string? Coalesce(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}
