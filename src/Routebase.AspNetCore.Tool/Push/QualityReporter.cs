using System.Text.Json;
using Routebase.ApiClient;

namespace Routebase.AspNetCore.Tool.Push;

/// <summary>
/// The API rating and the style-guide report of a pushed draft as build warnings,
/// a summary plus at most <see cref="MaxPerKind"/> findings per kind; infos stay
/// out, the full report is one link away in the app. Always warnings, also with RoutebasePushFailOnError:
/// they describe the API, not a failed build step.
/// </summary>
internal sealed class QualityReporter(string documentPath, string spec, string reportLink)
{
    public const string Summary = "RB1201";
    public const string RatingCheck = "RB1202";
    public const string Lint = "RB1203";
    public const string Unavailable = "RB1204";
    public const int MaxPerKind = 10;

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    // Every warning of one code gets the next column, so an IDE keeps each one (BuildOutput).
    private readonly Dictionary<string, int> _columns = new();

    private string Warning(string code, string text) =>
        BuildOutput.Diagnostic(documentPath, "warning", code, text, _columns[code] = _columns.GetValueOrDefault(code) + 1);

    /// <summary>
    /// The app page of a spec version. The app runs on app.routebase.dev next to api.routebase.dev; on
    /// every other host the app and the API share the host.
    /// </summary>
    public static string BuildReportLink(string apiBaseUrl, Guid projectId, Guid specId, Guid versionId)
    {
        var api = new Uri(apiBaseUrl);
        var app = api.Host.Equals("api.routebase.dev", StringComparison.OrdinalIgnoreCase)
            ? "https://app.routebase.dev"
            : api.GetLeftPart(UriPartial.Authority);
        return $"{app}/api-design?project={projectId}&spec={specId}&version={versionId}";
    }

    public IReadOnlyList<string> ReportRating(int status, string body)
    {
        if (status is < 200 or >= 300)
            return [Warning(Unavailable, $"No API rating for '{spec}': {Reason(status, body, "rating")}")];

        var rating = Read<CliSpecRating>(body);
        if (rating is null)
            return [Warning(Unavailable, $"No API rating for '{spec}': the answer could not be read.")];

        var lines = new List<string>();
        var target = rating.Target is { } t
            ? t.Met ? $"; target {t.Grade.ToUpperInvariant()} met" : $"; target {t.Grade.ToUpperInvariant()} not met ({t.Mode})"
            : "";
        // A met target, or none, is news and no warning. As a warning it failed
        // every linked build under -warnaserror, also at grade A. A plain line is a high-importance message
        // (the push Exec), which the CI log shows; a missed target stays a warning.
        // "is" instead of a colon after the name, which made the message line an MSBuild error
        // for a spec named "Client Error Reporting" (see BuildOutput).
        var summary = $"Routebase rating for '{spec}' is {rating.Grade.ToUpperInvariant()} ({rating.Score}/100){target}. Report: {reportLink}";
        lines.Add(rating.Target is { Met: false } ? Warning(Summary, summary) : BuildOutput.Message($"{Summary}: {summary}"));

        var open = (rating.Facets ?? [])
            .SelectMany(f => f.Checks ?? [])
            .Where(c => c.Status is "failed" or "partial")
            .OrderBy(c => c.Status == "failed" ? 0 : 1)
            .ThenByDescending(c => c.Points - c.EarnedPoints)
            .ToList();
        foreach (var check in open.Take(MaxPerKind))
        {
            var affected = check.Affected?.FirstOrDefault();
            var where = affected is null ? ""
                : $"{(affected.Path is { Length: > 0 } p ? $" at {p}" : "")}{(affected.Message is { Length: > 0 } m ? $": {m}" : "")}";
            var more = (check.Affected?.Count ?? 0) > 1 ? $" (+{check.Affected!.Count - 1} more)" : "";
            lines.Add(Warning(RatingCheck, $"{check.Name} ({check.Status}, {check.EarnedPoints:0.#}/{check.Points} points){where}{more}"));
        }
        if (open.Count > MaxPerKind)
            lines.Add(BuildOutput.Message($"  and {open.Count - MaxPerKind} more open checks in the report: {reportLink}"));
        return lines;
    }

    public IReadOnlyList<string> ReportLint(int status, string body)
    {
        if (status is < 200 or >= 300)
            return [Warning(Unavailable, $"No style-guide report for '{spec}': {Reason(status, body, "style guide")}")];

        var report = Read<CliStyleGuideReport>(body);
        if (report is null)
            return [Warning(Unavailable, $"No style-guide report for '{spec}': the answer could not be read.")];

        // One line per rule, like RB1202 per check. Per finding, a
        // single rule that hits every endpoint took all ten places and hid every other rule.
        var rules = (report.Violations ?? [])
            .Where(v => v.Severity is "error" or "warning")
            .GroupBy(v => (v.RuleId, v.Severity))
            .OrderBy(g => g.Key.Severity == "error" ? 0 : 1)
            .ThenByDescending(g => g.Count())
            .ToList();
        var lines = rules.Take(MaxPerKind).Select(g =>
        {
            var first = g.First();
            var more = g.Count() > 1 ? $" (+{g.Count() - 1} more)" : "";
            return Warning(Lint, $"{RuleLabel(first)} ({first.Severity}){(first.Path is { Length: > 0 } p ? $" at {p}" : "")}: {RuleMessage(first)}{more}");
        }).ToList();
        if (rules.Count > MaxPerKind)
        {
            var rest = rules.Skip(MaxPerKind).ToList();
            lines.Add(BuildOutput.Message($"  and {rest.Count} more style-guide rules ({rest.Sum(g => g.Count())} findings) in the report: {reportLink}&issues=true"));
        }
        return lines;
    }

    // A custom rule's ID is "custom-<guid>", which says nothing in a build log; its name does.
    private static bool IsCustom(CliStyleGuideViolation v) =>
        v.RuleId.StartsWith("custom-", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(v.RuleName);

    private static string RuleLabel(CliStyleGuideViolation v) => IsCustom(v) ? $"custom rule '{v.RuleName}'" : v.RuleId;

    // The server appends "(custom rule: <name>)" to a custom rule's message; with the name up front
    // that is said twice.
    private static string RuleMessage(CliStyleGuideViolation v)
    {
        var suffix = $" (custom rule: {v.RuleName})";
        return IsCustom(v) && v.Message.EndsWith(suffix, StringComparison.Ordinal) ? v.Message[..^suffix.Length] : v.Message;
    }

    public string NetworkFailure(string what, string message) =>
        Warning(Unavailable, $"No {what} for '{spec}': Routebase could not be reached ({message}).");

    private static string Reason(int status, string body, string what)
    {
        var problem = Read<Problem>(body);
        return status switch
        {
            402 => $"the {what} is part of the {problem?.RequiredTier ?? "Pro"} plan. With it, every build shows the {what} of the pushed draft.",
            401 or 403 => $"the API key cannot read it; it needs specs:read{(problem?.Detail is { Length: > 0 } d ? $" ({d})" : "")}.",
            404 => $"Routebase did not find the version ({problem?.Code ?? "404"}).",
            _ => $"Routebase answered {status}{(problem?.Detail is { Length: > 0 } d2 ? $": {d2}" : "")}.",
        };
    }

    private static T? Read<T>(string body) where T : class
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try { return JsonSerializer.Deserialize<T>(body, Json); }
        catch (JsonException) { return null; }
    }

    private sealed record Problem(string? Detail, string? Code, string? RequiredTier);
}
