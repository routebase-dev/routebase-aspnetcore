using System.Text.Json;
using System.Text.Json.Serialization;

namespace Routebase.ApiClient;

/// <summary>
/// Turns the answer of a push (or its preview) into an exit code and output, without I/O,
/// so the exit-code contract is unit-tested like <see cref="ScanGate"/>.
/// <list type="bullet">
/// <item>2xx: 0, except a preview whose push would be refused (conflicts without overwrite, and
/// breaking changes when the run asks for the gate): 6.</item>
/// <item>400: the file could not be parsed or the request failed validation: 2, an input error like a bad flag.</item>
/// <item>401/403: 4. 404: 5. 409 (<c>SPEC_PUSH_CONFLICT</c>, <c>VERSION_IMMUTABLE</c>,
/// <c>DRAFT_AMBIGUOUS</c>, <c>SPEC_PUSH_BREAKING</c> and <c>SPEC_PUSH_ACCEPT_IN_APP</c>): 6.
/// Anything else: 3.</item>
/// </list>
/// No new exit code: the codes are customer contract (CLI 2.0.0).
/// </summary>
public sealed record SpecPushOutcome(
    int ExitCode,
    CliSpecDraftPushResult? Result,
    string? ErrorCode,
    string? ErrorMessage,
    IReadOnlyList<CliSpecDraftPushConflict> Conflicts,
    string Body)
{
    /// <summary>The push has breaking changes and the gate refused it; nothing was written.</summary>
    public const string BreakingCode = "SPEC_PUSH_BREAKING";

    /// <summary>As <see cref="BreakingCode"/>, and the spec lets only a signed-in user in the app accept.</summary>
    public const string AcceptInAppCode = "SPEC_PUSH_ACCEPT_IN_APP";

    public const string ConflictCode = "SPEC_PUSH_CONFLICT";

    /// <summary>
    /// The breaking changes of a push the gate refused, from the extensions of the 409. Empty for
    /// every other answer, and when the answer carries them in a form this client cannot read.
    /// </summary>
    public IReadOnlyList<CliSpecDraftPushChange> BreakingChanges { get; init; } = [];

    /// <summary>The page in the app where a refused push is decided, as the server built it.</summary>
    public string? DecisionUrl { get; init; }

    public bool IsBreakingRefusal => ErrorCode is BreakingCode or AcceptInAppCode;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <param name="onBreaking">
    /// What the real push this run stands for sends as <c>onBreaking</c>. It matters only for a
    /// preview, because <c>/push/preview</c> knows no gate: with <see cref="SpecPushOnBreaking.Refuse"/> a
    /// preview with breaking changes counts as refused, as the push would be. Null (the default) keeps the
    /// result of before the gate, which the build tool of <c>Routebase.AspNetCore</c> relies on.
    /// </param>
    public static SpecPushOutcome Evaluate(int statusCode, string body, bool dryRun, bool overwrite, string? onBreaking = null)
    {
        if (statusCode is >= 200 and < 300)
        {
            var result = TryRead<CliSpecDraftPushResult>(body);
            var conflicts = result?.Conflicts ?? [];

            // The server asks the gate before the conflicts, and its refusal lists the conflicts
            // a push without overwrite would meet, so the preview answers the same way.
            if (dryRun && onBreaking == SpecPushOnBreaking.Refuse && result is not null)
            {
                var previewBreaking = (result.Changes ?? []).Where(c => c.IsBreaking).ToList();
                if (previewBreaking.Count > 0 || (result.Summary?.Breaking ?? 0) > 0)
                {
                    return new SpecPushOutcome(
                        ExitCodes.ConflictError, result, BreakingCode, null, overwrite ? [] : conflicts, body)
                    {
                        BreakingChanges = previewBreaking,
                    };
                }
            }

            var refused = dryRun && !overwrite && conflicts.Count > 0;
            return new SpecPushOutcome(
                refused ? ExitCodes.ConflictError : ExitCodes.Success,
                result, refused ? ConflictCode : null, null, conflicts, body);
        }

        if (statusCode == 400)
        {
            var result = TryRead<CliSpecDraftPushResult>(body);
            // A validation problem (problem+json) has no `success`; only a push result does.
            if (result is { Success: false } && HasProperty(body, "success"))
            {
                var message = string.Join("; ", (result.Errors ?? []).Select(e => string.IsNullOrEmpty(e.Path) ? e.Message : $"{e.Path}: {e.Message}"));
                return new SpecPushOutcome(ExitCodes.ConfigurationError, result, "INVALID_DOCUMENT",
                    $"The file could not be read as OpenAPI. {message}".Trim(), [], body);
            }
        }

        var problem = TryRead<Problem>(body);
        var exitCode = statusCode switch
        {
            400 => ExitCodes.ConfigurationError,
            409 => ExitCodes.ConflictError,
            _ => ExitCodes.FromHttpStatus(statusCode),
        };
        // Read apart from the problem, so an unexpected form of the two extensions cannot cost
        // the detail and the code above.
        var (breaking, decisionUrl) = statusCode == 409 ? ReadRefusal(body) : ([], null);
        return new SpecPushOutcome(
            exitCode, null, problem?.Code,
            problem?.Detail ?? problem?.Title ?? $"The request failed with status {statusCode}.",
            problem?.Conflicts ?? [], body)
        {
            BreakingChanges = breaking,
            DecisionUrl = decisionUrl,
        };
    }

    private static (IReadOnlyList<CliSpecDraftPushChange> Breaking, string? DecisionUrl) ReadRefusal(string body)
    {
        IReadOnlyList<CliSpecDraftPushChange> breaking = [];
        string? decisionUrl = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return (breaking, decisionUrl);
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "decisionUrl", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
                    decisionUrl = property.Value.GetString();
                else if (string.Equals(property.Name, "breakingChanges", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.Array)
                    breaking = TryRead<List<CliSpecDraftPushChange>>(property.Value.GetRawText()) ?? [];
            }
        }
        catch (JsonException)
        {
            // Not JSON: the problem above already says what there is to say.
        }
        return (breaking, decisionUrl);
    }

    /// <summary>
    /// The page of the decision, only as an absolute http(s) address; anything else is left out.
    /// </summary>
    public string? DecisionLink =>
        Uri.TryCreate(DecisionUrl, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? uri.AbsoluteUri
            : null;

    /// <summary>
    /// The lines for stdout and stderr in the text format. Every line goes through
    /// <see cref="LogText.SingleLine"/>, because keys, names, fields, reasons and the server's detail come
    /// from the answer, and a line break in one of them could start a CI log command.
    /// </summary>
    public (IReadOnlyList<string> Out, IReadOnlyList<string> Error) Render(bool dryRun)
    {
        var output = new List<string>();
        var error = new List<string>();

        if (Result is { Success: true } result)
        {
            var s = result.Summary ?? new CliSpecDraftPushSummary(0, 0, 0, 0, 0);
            var verb = result.Applied ? "Pushed" : dryRun ? "Preview" : "Not pushed";
            output.Add($"{verb}: {s.Added} added, {s.Modified} changed, {s.Removed} removed, {s.Breaking} breaking.");
            // A push into a line without a draft creates one first.
            if (result.CreatedVersionNumber is { } created)
            {
                output.Add(result.Applied
                    ? $"  Created draft {created} as a copy of the line's latest release."
                    : $"  The push creates draft {created} first, as a copy of the line's latest release.");
            }
            foreach (var c in result.Changes ?? [])
            {
                var fields = c.ChangedFields is { Count: > 0 } f ? $" ({string.Join(", ", f)})" : "";
                var breaking = c.IsBreaking ? "  BREAKING" : "";
                output.Add($"  {c.ChangeType,-8} {c.ItemKind,-20} {c.Key}{fields}{breaking}");
            }
        }
        else if (ErrorMessage is not null && !IsBreakingRefusal)
        {
            error.Add($"Error: {ErrorMessage}{(ErrorCode is null ? "" : $" ({ErrorCode})")}");
        }

        // A file that does not parse can carry warnings as well; they follow the error.
        foreach (var w in Result?.Warnings ?? [])
            error.Add($"Warning: {(string.IsNullOrEmpty(w.Path) ? "" : w.Path + ": ")}{w.Message}");

        if (ExitCode == ExitCodes.ConflictError && IsBreakingRefusal)
        {
            // The gate comes first, as on the server. Its refusal lists the conflicts a push
            // without --overwrite would meet as well.
            RenderBreakingRefusal(error, dryRun);
            if (Conflicts.Count > 0)
            {
                error.Add("Values the file owns were also changed in Routebase since the last push.");
                AddConflicts(error);
                error.Add("Push with --overwrite as well to let the file win.");
            }
        }
        else if (ExitCode == ExitCodes.ConflictError && Conflicts.Count > 0)
        {
            error.Add(dryRun
                ? "The push would be refused: values the file owns were changed in Routebase since the last push."
                : "Not pushed: values the file owns were changed in Routebase since the last push.");
            AddConflicts(error);
            error.Add("Push with --overwrite to let the file win.");
        }

        return (output.Select(LogText.SingleLine).ToList(), error.Select(LogText.SingleLine).ToList());
    }

    private void RenderBreakingRefusal(List<string> error, bool dryRun)
    {
        var count = BreakingChanges.Count;
        var what = count switch
        {
            0 => "breaking changes need",
            1 => "1 breaking change needs",
            _ => $"{count} breaking changes need",
        };
        var inAppOnly = ErrorCode == AcceptInAppCode
            ? ", and this spec lets only a signed-in user in Routebase accept them"
            : "";
        error.Add($"{(dryRun ? "The push would be refused" : "Not pushed")} ({ErrorCode}): {what} a decision against the draft{inAppOnly}.");

        foreach (var c in BreakingChanges)
        {
            var reasons = c.BreakingReasons is { Count: > 0 } r ? "  " + string.Join(" ", r) : "";
            error.Add($"  breaking   {ChangeName(c)}{reasons}");
        }

        if (dryRun)
        {
            // The preview keeps no document, so there is no decision page yet; the push would create it.
            error.Add("Change the code so it matches the contract again, or accept the breaking changes for one run with --accept-breaking, unless the spec allows that only in Routebase.");
            error.Add("The push itself would stop the same way and then link the page in Routebase where the decision is made.");
            return;
        }

        var where = DecisionLink is { } link ? $"at {link}" : "in Routebase";
        error.Add($"Decide {where} and run again, or change the code so it matches the contract again.");
        if (ErrorCode != AcceptInAppCode)
            error.Add("One run can accept the breaking changes with --accept-breaking, unless the spec allows that only in Routebase.");
    }

    private void AddConflicts(List<string> error)
    {
        foreach (var c in Conflicts)
        {
            var field = c.Field is null ? "" : $".{c.Field}";
            error.Add($"  {c.Reason,-22} {c.EntityName}{field}");
        }
    }

    /// <summary>An endpoint's key says what it is ("DELETE /orders/{id}"); a schema or a component needs its kind.</summary>
    public static string ChangeName(CliSpecDraftPushChange change) =>
        string.Equals(change.ItemKind, "endpoint", StringComparison.OrdinalIgnoreCase) ? change.Key : $"{change.ItemKind} {change.Key}";

    private static T? TryRead<T>(string body) where T : class
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try { return JsonSerializer.Deserialize<T>(body, Json); }
        catch (JsonException) { return null; }
    }

    private static bool HasProperty(string body, string name)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.EnumerateObject().Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        }
        catch (JsonException) { return false; }
    }

    private sealed record Problem(string? Title, string? Detail, string? Code, IReadOnlyList<CliSpecDraftPushConflict>? Conflicts);
}
