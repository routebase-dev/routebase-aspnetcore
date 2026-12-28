using System.Text.Json;
using Routebase.AspNetCore.Tool.Push;

namespace Routebase.Tests.Unit.AspNetCore;

/// <summary>
/// Rating and style-guide report of a pushed draft as build warnings. A summary plus at most
/// ten findings per kind, infos left out, everything else one link away.
/// </summary>
[Trait("Category", "Unit")]
public class QualityReporterTests
{
    private const string Document = "/app/obj/Shop.json";
    private const string Link = "https://app.routebase.dev/api-design?project=p&spec=s&version=v";

    private static readonly Guid ProjectId = Guid.Parse("3f2b6c1e-1111-2222-3333-444455556666");
    private static readonly Guid SpecId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid VersionId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");

    private readonly QualityReporter _reporter = new(Document, "Orders API", Link);

    [Fact]
    public void ReportRating_SummaryWithTarget_NamesGradeScoreTargetAndLink()
    {
        var lines = _reporter.ReportRating(200, Rating(78, "b", target: new { grade = "a", score = 85, mode = "block", met = false }));

        lines[0].Should().Be($"{Document}(1,1): warning RB1201: Routebase rating for 'Orders API' is B (78/100); target A not met (block). Report: {Link}");
    }

    // Without a target, or with a met one, the summary is a message, so -warnaserror stays green.
    [Fact]
    public void ReportRating_SummaryWithoutTarget_IsAMessageWithoutTargetPart()
    {
        var lines = _reporter.ReportRating(200, Rating(100, "a"));

        lines.Should().ContainSingle().Which.Should().Be($"RB1201: Routebase rating for 'Orders API' is A (100/100). Report: {Link}");
    }

    [Fact]
    public void ReportRating_TargetMet_IsAMessage()
    {
        var lines = _reporter.ReportRating(200, Rating(97, "a", target: new { grade = "b", score = 75, mode = "warn", met = true }));

        lines.Should().ContainSingle().Which.Should().Be($"RB1201: Routebase rating for 'Orders API' is A (97/100); target B met. Report: {Link}");
        lines[0].Should().NotContain("warning", "MSBuild must not read the line as a canonical warning");
    }

    [Fact]
    public void ReportRating_OpenChecks_FailedFirstThenByLostPoints_WithPlaceAndMessage()
    {
        var checks = new object[]
        {
            Check("Pagination", "partial", 4, 2, ("GET /orders", "No limit parameter")),
            Check("Error format", "failed", 5, 0, ("GET /orders/{id}", "No problem+json"), ("POST /orders", null)),
            Check("Summaries", "passed", 3, 3),
            Check("Auth", "notCounted", 2, 0),
        };

        var lines = _reporter.ReportRating(200, Rating(60, "c", checks: checks));

        lines.Should().HaveCount(3);
        lines[1].Should().Be($"{Document}(1,1): warning RB1202: Error format (failed, 0/5 points) at GET /orders/{{id}}: No problem+json (+1 more)");
        lines[2].Should().Be($"{Document}(1,2): warning RB1202: Pagination (partial, 2/4 points) at GET /orders: No limit parameter");
    }

    [Fact]
    public void ReportRating_MoreThanTenOpenChecks_StopsAtTenAndNamesTheRest()
    {
        var checks = Enumerable.Range(1, 13).Select(i => Check($"Check {i}", "failed", 5, 0)).ToArray<object>();

        var lines = _reporter.ReportRating(200, Rating(20, "e", checks: checks));

        lines.Count(l => l.Contains("RB1202")).Should().Be(10);
        lines[^1].Should().Be($"  and 3 more open checks in the report: {Link}");
    }

    // VS Code keeps one Problems entry per file, code, severity and position, without the text,
    // so ten RB1202 at (1,1) showed as one. Each line of one code gets the next column.
    [Fact]
    public void ReportRatingAndLint_TenFindingsEach_EveryLineOfACodeHasItsOwnPosition()
    {
        var checks = Enumerable.Range(1, 12).Select(i => Check($"Check {i}", "failed", 5, 0, ("GET /orders", $"Problem {i}"))).ToArray<object>();
        var body = JsonSerializer.Serialize(new
        {
            violations = Enumerable.Range(1, 12).Select(i => new { ruleId = $"r{i}", ruleName = "R", severity = "warning", message = "m", path = "GET /orders" }),
            errorCount = 0, warningCount = 12, infoCount = 0,
        });

        var lines = _reporter.ReportRating(200, Rating(20, "e", checks: checks, target: new { grade = "b", score = 75, mode = "warn", met = false }))
            .Concat(_reporter.ReportLint(200, body)).ToList();

        Positions(lines, "RB1201").Should().Equal("(1,1)");
        Positions(lines, "RB1202").Should().Equal(Enumerable.Range(1, 10).Select(i => $"(1,{i})"));
        Positions(lines, "RB1203").Should().Equal(Enumerable.Range(1, 10).Select(i => $"(1,{i})"));
    }

    [Fact]
    public void ReportRatingAndLint_BothUnavailable_TwoRb1204OnTwoPositions()
    {
        var lines = _reporter.ReportRating(500, "").Concat(_reporter.ReportLint(500, "")).ToList();

        Positions(lines, "RB1204").Should().Equal("(1,1)", "(1,2)");
    }

    private static IEnumerable<string> Positions(IEnumerable<string> lines, string code) =>
        lines.Where(l => l.Contains($" {code}:", StringComparison.Ordinal))
            .Select(l => l[Document.Length..l.IndexOf(':', Document.Length)]);

    [Fact]
    public void ReportLint_ErrorsBeforeWarnings_InfosLeftOut()
    {
        var body = JsonSerializer.Serialize(new
        {
            violations = new object[]
            {
                new { ruleId = "operation-summary", ruleName = "Summary", severity = "warning", message = "Missing summary", path = "GET /orders" },
                new { ruleId = "info-contact", ruleName = "Contact", severity = "info", message = "No contact", path = (string?)null },
                new { ruleId = "path-kebab", ruleName = "Kebab", severity = "error", message = "Use kebab-case", path = "GET /orderItems" },
            },
            errorCount = 1, warningCount = 1, infoCount = 1,
        });

        var lines = _reporter.ReportLint(200, body);

        lines.Should().Equal(
            $"{Document}(1,1): warning RB1203: path-kebab (error) at GET /orderItems: Use kebab-case",
            $"{Document}(1,2): warning RB1203: operation-summary (warning) at GET /orders: Missing summary");
    }

    [Fact]
    public void ReportLint_MoreThanTen_StopsAtTenAndLinksTheIssueFilter()
    {
        var body = JsonSerializer.Serialize(new
        {
            violations = Enumerable.Range(1, 12).Select(i => new { ruleId = $"r{i}", ruleName = "R", severity = "warning", message = "m", path = "GET /x" }),
            errorCount = 0, warningCount = 12, infoCount = 0,
        });

        var lines = _reporter.ReportLint(200, body);

        lines.Count(l => l.Contains("RB1203")).Should().Be(10);
        lines[^1].Should().Be($"  and 2 more style-guide rules (2 findings) in the report: {Link}&issues=true");
    }

    [Fact]
    public void ReportLint_OneRuleOnManyEndpoints_IsOneLineAndLeavesRoomForTheOthers()
    {
        // One custom error rule on 24 endpoints took all ten places.
        var custom = Enumerable.Range(1, 24).Select(i => new
        {
            ruleId = "custom-4c5fbf48-f05b-4375-9d32-3fef658a6f5f",
            ruleName = "Every endpoint needs a summary",
            severity = "error",
            message = "Field 'summary' must have a value (custom rule: Every endpoint needs a summary)",
            path = (string?)$"GET /e{i}",
        });
        var kebab = new[] { new { ruleId = "path-kebab", ruleName = "Kebab", severity = "warning", message = "Use kebab-case", path = (string?)"GET /orderItems" } };
        var body = JsonSerializer.Serialize(new { violations = custom.Concat(kebab), errorCount = 24, warningCount = 1, infoCount = 0 });

        var lines = _reporter.ReportLint(200, body);

        lines.Should().Equal(
            $"{Document}(1,1): warning RB1203: custom rule 'Every endpoint needs a summary' (error) at GET /e1: Field 'summary' must have a value (+23 more)",
            $"{Document}(1,2): warning RB1203: path-kebab (warning) at GET /orderItems: Use kebab-case");
    }

    [Fact]
    public void ReportLint_NoFindings_IsSilent()
    {
        _reporter.ReportLint(200, """{"violations":[],"errorCount":0,"warningCount":0,"infoCount":0}""").Should().BeEmpty();
    }

    [Theory]
    [InlineData(402, """{"title":"Payment Required","code":"FEATURE_NOT_AVAILABLE","requiredTier":"Pro"}""", "the rating is part of the Pro plan")]
    [InlineData(403, """{"title":"Forbidden","detail":"API key does not have the required scope: specs:read"}""", "it needs specs:read")]
    [InlineData(404, """{"title":"Not found","code":"VERSION_NOT_FOUND"}""", "did not find the version (VERSION_NOT_FOUND)")]
    [InlineData(500, "", "Routebase answered 500")]
    public void ReportRating_Unavailable_IsOneRb1204WithTheReason(int status, string body, string reason)
    {
        var lines = _reporter.ReportRating(status, body);

        lines.Should().ContainSingle().Which.Should().StartWith($"{Document}(1,1): warning RB1204: No API rating for 'Orders API':").And.Contain(reason);
    }

    [Theory]
    [InlineData("https://api.routebase.dev", "https://app.routebase.dev")]
    [InlineData("https://API.routebase.dev/", "https://app.routebase.dev")]
    [InlineData("https://routebase.example.com", "https://routebase.example.com")]
    [InlineData("http://localhost:5000/", "http://localhost:5000")]
    public void BuildReportLink_UsesTheAppHostOfTheApi(string apiBase, string appBase)
    {
        QualityReporter.BuildReportLink(apiBase, ProjectId, SpecId, VersionId)
            .Should().Be($"{appBase}/api-design?project={ProjectId}&spec={SpecId}&version={VersionId}");
    }

    private static object Check(string name, string status, int points, double earned, params (string Path, string? Message)[] affected) => new
    {
        id = name.ToLowerInvariant(), name, status, points, earnedPoints = earned,
        affected = affected.Select(a => new { path = a.Path, message = a.Message }).ToArray(),
    };

    private static string Rating(int score, string grade, object? target = null, object[]? checks = null) => JsonSerializer.Serialize(new
    {
        specPublicId = SpecId, versionPublicId = VersionId, versionNumber = "1.0.0", score, grade,
        facets = new[] { new { id = "design", name = "Design", score = (int?)score, checks = checks ?? [] } },
        target,
    });
}
