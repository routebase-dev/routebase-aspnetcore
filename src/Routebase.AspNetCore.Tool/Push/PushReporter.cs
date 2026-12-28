using Routebase.ApiClient;

namespace Routebase.AspNetCore.Tool.Push;

/// <summary>
/// What a push with breaking changes does (<c>RoutebasePushOnBreaking</c>). <see cref="Error"/>
/// and <see cref="Warning"/> ask Routebase to refuse it and differ in how the refusal reaches the build;
/// <see cref="Accept"/> takes the breaking changes on purpose.
/// </summary>
internal enum OnBreaking
{
    Error,
    Warning,
    Accept,
}

/// <summary>
/// Turns the answer of a push or preview into build output. A line in canonical MSBuild
/// format ("file(1,1): warning RB....: text") becomes a real warning or error through Exec; every other
/// line is a message and goes through <see cref="BuildOutput.Message"/>, so no name in it can make it a
/// diagnostic. A failed push is a warning unless the project asks for an error, so it does not break a
/// build by default. The one exception is a push the breaking-change gate refused
/// (<see cref="BreakingRefused"/>): it follows <c>RoutebasePushOnBreaking</c> and is an error by default.
/// </summary>
internal sealed class PushReporter(string documentPath, string spec, bool failOnError, OnBreaking onBreaking = OnBreaking.Error)
{
    public const string MissingKey = "RB1101";
    public const string Conflict = "RB1102";
    public const string Failed = "RB1103";
    public const string ServerWarning = "RB1104";
    public const string Configuration = "RB1105";
    public const string Preview = "RB1106";
    public const string UnlinkedDocument = "RB1108";
    public const string SetupStarted = "RB1109";
    public const string BranchUnknown = "RB1110";
    public const string BreakingRefused = "RB1111";

    /// <summary>
    /// The other way out of RB1102. A summary or a description edited in Routebase can
    /// stay there, which no switch of the build does: it is decided in Routebase, per value
    /// or with the spec's rule. Said for every conflict, because the answer names no kind of field.
    /// </summary>
    internal const string KeepHint =
        " An edited summary or description can stay instead: keep it in Routebase when you update the spec there, " +
        "or switch on 'Keep text edited in Routebase' in the spec settings.";

    /// <summary>How many breaking changes a warning or an error names; all of them follow as messages.</summary>
    public const int MaxNamed = 3;

    private string Severity => failOnError ? "error" : "warning";

    // Every line of one code gets the next column, so an IDE keeps each one, for example several
    // RB1104 of one push (BuildOutput).
    private readonly Dictionary<string, int> _columns = new();

    public string Diagnostic(string code, string text, bool alwaysWarning = false) =>
        BuildOutput.Diagnostic(documentPath, alwaysWarning ? "warning" : Severity, code, text, _columns[code] = _columns.GetValueOrDefault(code) + 1);

    public IReadOnlyList<string> Report(SpecPushOutcome outcome, bool dryRun)
    {
        var lines = new List<string>();
        var (output, _) = outcome.Render(dryRun);

        if (outcome.Result is { Success: true } result && outcome.ExitCode == ExitCodes.Success)
        {
            // No colon after the name. With one, a spec named "Client Error Reporting" made this
            // line an MSBuild error (see BuildOutput).
            lines.Add(BuildOutput.Message($"Routebase: {Lead(result.Applied, dryRun)} '{spec}' ({Summary(result.Summary)})"));
            // The terminal logger of .NET 10 (dotnet build in a terminal) hides build messages and shows
            // only warnings and errors, so a local preview that would change the spec is a
            // warning. A preview without changes stays a message.
            if (dryRun && PreviewWarning(result) is { } preview)
                lines.Add(preview);
            lines.AddRange(output.Skip(1).Select(BuildOutput.Message));
            foreach (var w in result.Warnings ?? [])
            {
                // The first push into an empty spec starts the setup
                // (mock server, environment, smoke tests). That is news, not a problem, so it gets a
                // code of its own instead of RB1104. Still a warning, so the terminal logger shows it.
                lines.Add(w.Path == "setup"
                    ? Diagnostic(SetupStarted, $"First push into '{spec}': {w.Message}", alwaysWarning: true)
                    : Diagnostic(ServerWarning, $"{(string.IsNullOrEmpty(w.Path) ? "" : w.Path + ": ")}{w.Message}", alwaysWarning: true));
            }
            return lines;
        }

        // Before the conflicts. The server asks the gate first, and its refusal lists the
        // conflicts too; read as a conflict, a refused push advised RoutebasePushOverwrite, which does
        // not get a breaking change past the gate.
        if (!dryRun && outcome.IsBreakingRefusal)
        {
            lines.Add(BuildOutput.Diagnostic(documentPath, onBreaking == OnBreaking.Warning ? "warning" : "error", BreakingRefused, RefusalText(outcome)));
            lines.AddRange(outcome.BreakingChanges.Select(BreakingLine));
            lines.AddRange(outcome.Conflicts.Select(ConflictLine));
            return lines;
        }

        // Only a conflict is one. The other 409 answers (no draft to push into, more than one)
        // read "values the document owns were changed" before and advised RoutebasePushOverwrite.
        if (outcome.ExitCode == ExitCodes.ConflictError && outcome.ErrorCode == SpecPushOutcome.ConflictCode)
        {
            lines.Add(Diagnostic(Conflict, (dryRun
                ? $"A push to '{spec}' would be refused: values the document owns were changed in Routebase since the last push. Set RoutebasePushOverwrite to let the document win."
                : $"Not pushed to '{spec}': values the document owns were changed in Routebase since the last push. Set RoutebasePushOverwrite to let the document win.")
                + KeepHint));
            lines.AddRange(outcome.Conflicts.Select(ConflictLine));
            // A preview that would hit a conflict still says what the gate would do with it.
            if (dryRun && outcome.Result is { } conflicted && BreakingPreview(conflicted) is { } breaking)
            {
                lines.Add(breaking);
                lines.AddRange(Breaking(conflicted).Select(BreakingLine));
            }
            return lines;
        }

        var reason = outcome.ExitCode switch
        {
            // The Line of the link names a major version the spec has no version of.
            ExitCodes.ResourceNotFound when outcome.ErrorCode == "VERSION_LINE_NOT_FOUND" => "The version line was not found",
            ExitCodes.ConfigurationError => "Routebase rejected the document",
            ExitCodes.AuthenticationError => "The API key was refused (ROUTEBASE_API_KEY)",
            ExitCodes.ResourceNotFound => "The project or spec was not found",
            ExitCodes.ConflictError => "Routebase refused the push",
            _ => "The push failed",
        };
        lines.Add(Diagnostic(Failed, $"{reason}: {outcome.ErrorMessage ?? "no details"}{(outcome.ErrorCode is null ? "" : $" ({outcome.ErrorCode})")}"));
        return lines;
    }

    /// <summary>RB1106 for a preview that would change the spec, or null when it would change nothing.</summary>
    private string? PreviewWarning(CliSpecDraftPushResult result)
    {
        if (BreakingPreview(result) is { } breaking)
            return breaking;
        return result.Summary is { } s && s.Added + s.Modified + s.Removed > 0
            ? Diagnostic(Preview, $"A push to '{spec}' would change it: {Summary(s)}. A CI build of the default branch pushes it.", alwaysWarning: true)
            : null;
    }

    /// <summary>
    /// RB1106 for a preview with breaking changes. The preview route knows no gate, so the
    /// build says what the push it stands for would meet: this package asks for the gate on every push.
    /// </summary>
    private string? BreakingPreview(CliSpecDraftPushResult result)
    {
        var breaking = Breaking(result);
        var count = Math.Max(result.Summary?.Breaking ?? 0, breaking.Count);
        if (count == 0)
            return null;
        return Diagnostic(Preview, onBreaking == OnBreaking.Accept
            ? $"A push to '{spec}' would change it: {Summary(result.Summary)}. RoutebasePushOnBreaking is Accept, but this build only previews and accepts nothing. A build that pushes takes the {Changes(count, withNumber: false)}."
            : $"A push to '{spec}' would need a decision: {Changes(count)} against the draft{Named(breaking)}. Routebase refuses that push (RB1111) until the decision is made there or the code matches the contract again. All changes: {Summary(result.Summary)}.",
            alwaysWarning: true);
    }

    private string RefusalText(SpecPushOutcome outcome)
    {
        var count = outcome.BreakingChanges.Count;
        var what = count == 0 ? "breaking changes" : Changes(count);
        var where = DecisionLink(outcome.DecisionUrl) is { } link ? $"at {link}" : "in Routebase";
        var needed = $"Not pushed to '{spec}': a decision is needed for {what} against the draft{Named(outcome.BreakingChanges)}";
        var decide = $"Decide {where} and run this build again, or change the code so it matches the contract again.";
        if (outcome.ErrorCode == SpecPushOutcome.AcceptInAppCode)
            return $"{needed}, and this spec lets only a signed-in user in Routebase accept. {decide}";

        var conflicts = outcome.Conflicts.Count == 0
            ? ""
            : " Values the document owns were also changed in Routebase, so a run that accepts needs -p:RoutebasePushOverwrite=true as well.";
        return $"{needed}. {decide} One run can accept with -p:RoutebasePushOnBreaking=Accept, unless the spec allows that only in Routebase.{conflicts}";
    }

    /// <summary>The page of the decision, only as an absolute http(s) address; anything else is left out.</summary>
    internal static string? DecisionLink(string? decisionUrl) =>
        Uri.TryCreate(decisionUrl, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            ? uri.AbsoluteUri
            : null;

    private static IReadOnlyList<CliSpecDraftPushChange> Breaking(CliSpecDraftPushResult result) =>
        (result.Changes ?? []).Where(c => c.IsBreaking).ToList();

    private static string Changes(int count, bool withNumber = true) =>
        (withNumber ? $"{count} " : "") + (count == 1 ? "breaking change" : "breaking changes");

    /// <summary>" (DELETE /orders/{id}, schema Order and 2 more)", or nothing when the answer names none.</summary>
    private static string Named(IReadOnlyList<CliSpecDraftPushChange> breaking)
    {
        if (breaking.Count == 0)
            return "";
        var names = string.Join(", ", breaking.Take(MaxNamed).Select(Name));
        return breaking.Count > MaxNamed ? $" ({names} and {breaking.Count - MaxNamed} more)" : $" ({names})";
    }

    // An endpoint's key says what it is ("DELETE /orders/{id}"); a schema or a component needs its kind.
    private static string Name(CliSpecDraftPushChange change) =>
        string.Equals(change.ItemKind, "endpoint", StringComparison.OrdinalIgnoreCase) ? change.Key : $"{change.ItemKind} {change.Key}";

    private static string BreakingLine(CliSpecDraftPushChange change) =>
        BuildOutput.Message($"  breaking   {Name(change)}{(change.BreakingReasons is { Count: > 0 } reasons ? "  " + string.Join(" ", reasons) : "")}");

    private static string ConflictLine(CliSpecDraftPushConflict conflict) =>
        BuildOutput.Message($"  {conflict.Reason,-22} {conflict.EntityName}{(conflict.Field is null ? "" : "." + conflict.Field)}");

    private static string Lead(bool applied, bool dryRun) => applied ? "pushed to" : dryRun ? "preview for" : "nothing pushed to";

    private static string Summary(CliSpecDraftPushSummary? s)
    {
        s ??= new CliSpecDraftPushSummary(0, 0, 0, 0, 0);
        return $"{s.Added} added, {s.Modified} changed, {s.Removed} removed, {s.Breaking} breaking";
    }
}
