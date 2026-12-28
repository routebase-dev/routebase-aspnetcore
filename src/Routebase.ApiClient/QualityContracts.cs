namespace Routebase.ApiClient;

// Wire records of the API rating (SpecRatingDto) and of the style-guide report
// (StyleGuideValidationReportDto), read by the build tool of Routebase.AspNetCore after a push.
// Enums arrive as camelCase strings and stay strings here.

public record CliSpecRating(
    Guid SpecPublicId,
    Guid VersionPublicId,
    string? VersionNumber,
    int Score,
    string Grade,
    IReadOnlyList<CliRatingFacet>? Facets,
    CliRatingTarget? Target);

public record CliRatingFacet(string Id, string Name, int? Score, IReadOnlyList<CliRatingCheck>? Checks);

public record CliRatingCheck(
    string Id,
    string Name,
    string Status,
    int Points,
    double EarnedPoints,
    IReadOnlyList<CliRatingAffected>? Affected,
    string? Description);

public record CliRatingAffected(string? Path, string? Message);

public record CliRatingTarget(string Grade, int Score, string Mode, bool Met);

public record CliStyleGuideReport(
    IReadOnlyList<CliStyleGuideViolation>? Violations,
    int ErrorCount,
    int WarningCount,
    int InfoCount);

public record CliStyleGuideViolation(
    string RuleId,
    string RuleName,
    string Severity,
    string Message,
    string? Path);
