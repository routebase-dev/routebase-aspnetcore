using System.Text.Json;
using System.Text.RegularExpressions;
using Routebase.AspNetCore.Tool;
using Routebase.AspNetCore.Tool.Push;

namespace Routebase.Tests.Unit.AspNetCore;

/// <summary>
/// Exec reads a tool line shaped like a diagnostic as one. A spec named "Client Error Reporting"
/// made the line "pushed to 'Client Error Reporting': 1 added" a build error after a good push, and
/// "Early Warning System" made it a warning that failed -warnaserror. No message line may have that shape,
/// whatever the names in it.
/// </summary>
[Trait("Category", "Unit")]
public class BuildOutputTests
{
    private const string Document = "/app/obj/Shop.json";
    private const string Link = "https://app.routebase.dev/api-design?project=p&spec=s&version=v";

    // The two patterns MSBuild reads a diagnostic with (CanonicalError), read from
    // Microsoft.Build.Utilities.Core of SDK 10.0.102. They are the oracle of these tests, not what
    // BuildOutput matches with.
    private static readonly Regex[] MsBuild =
    [
        new(@"^\s*(((?<ORIGIN>(((\d+>)?[a-zA-Z]?:[^:]*)|([^:]*))):)|())(?<SUBCATEGORY>(()|([^:]*? )))(?<CATEGORY>(error|warning))( \s*(?<CODE>[^: ]*))?\s*:(?<TEXT>.*)$", RegexOptions.IgnoreCase),
        new(@"^\s*(?<ORIGIN>(?<FILENAME>.*):(?<LOCATION>(?<LINE>[0-9]*):(?<COLUMN>[0-9]*))):(?<CATEGORY> error| warning):(?<TEXT>.*)", RegexOptions.IgnoreCase),
    ];

    public static readonly TheoryData<string> Names =
    [
        "Client Error Reporting",
        "Early Warning System",
        "Billing Error: v2",
        "error",
        "API warning : beta",
        "a:1:2: error: x",
        "x error :a: b",
    ];

    [Theory]
    [InlineData("Routebase: pushed to 'Client Error Reporting': 1 added", "Routebase: pushed to 'Client Error Reporting'; 1 added")]
    [InlineData("Routebase: pushed to 'Billing Error: v2' (1 added)", "Routebase: pushed to 'Billing Error; v2' (1 added)")]
    [InlineData("Routebase: pushed to 'a:1:2: error: x' (1 added)", "Routebase: pushed to 'a:1:2: error; x' (1 added)")]
    [InlineData("Routebase: wrote /src/Early Warning: Api/obj/Shop.yaml", "Routebase: wrote /src/Early Warning; Api/obj/Shop.yaml")]
    [InlineData("Routebase: pushed to 'x error :a: b'", "Routebase: pushed to 'x error ;a; b'")]
    [InlineData("warning: nothing to do", "warning; nothing to do")]
    public void Message_LineShapedLikeADiagnostic_LosesTheShape(string line, string expected)
    {
        MsBuild.Should().Contain(p => p.IsMatch(line), "the case has to be one MSBuild reads as a diagnostic");

        var message = BuildOutput.Message(line);

        message.Should().Be(expected);
        MsBuild.Should().NotContain(p => p.IsMatch(message));
    }

    [Theory]
    [InlineData("Routebase: pushed to 'Client Error Reporting' (1 added, 0 changed, 0 removed, 0 breaking)")]
    [InlineData("RB1201: Routebase rating for 'Early Warning System' is A (97/100); target B met. Report: https://app.routebase.dev/api-design?project=p")]
    [InlineData("Routebase: 'Shop.json' is unchanged since the last push to 'Client Error Reporting' from this build folder, nothing pushed.")]
    [InlineData("  modified schema               Error (description)")]
    [InlineData("  EditedInRoutebase      Error.summary")]
    [InlineData("  and 3 more open checks in the report: http://error:8080/api-design?project=p")]
    [InlineData("Routebase: wrote C:\\src\\Error Api\\openapi\\Shop.yaml")]
    public void Message_LineWithoutTheShape_ComesBackUnchanged(string line)
    {
        BuildOutput.Message(line).Should().Be(line);
        MsBuild.Should().NotContain(p => p.IsMatch(line));
    }

    // Exec reads the output line by line, so a line break inside a name starts a second line.
    [Theory]
    [InlineData("Order\nStatus", "Order Status")]
    [InlineData("Order\r\nStatus", "Order  Status")]
    [InlineData("tab\there", "tab here")]
    [InlineData("nel\u0085here", "nel here")]
    [InlineData("ls\u2028here", "ls here")]
    [InlineData("ps\u2029here", "ps here")]
    [InlineData("nul\0here", "nul here")]
    public void SingleLine_ControlCharactersAndLineSeparators_BecomeASpace(string text, string expected) =>
        BuildOutput.SingleLine(text).Should().Be(expected);

    // Azure Pipelines and the first command format of GitHub Actions find their prefix anywhere in a line.
    [Theory]
    [InlineData("x ##vso[task.setvariable variable=a]b", "x #vso[task.setvariable variable=a]b")]
    [InlineData("x ##VSO[task.complete result=Failed]", "x #VSO[task.complete result=Failed]")]
    [InlineData("x ##[error]made up", "x #[error]made up")]
    [InlineData("x ###[error]made up", "x #[error]made up")]
    [InlineData("x ####vso[a.b]c", "x #vso[a.b]c")]
    public void SingleLine_LogCommandPrefix_KeepsOneHash(string text, string expected)
    {
        var line = BuildOutput.SingleLine(text);

        line.Should().Be(expected);
        line.Should().NotContain("##vso[").And.NotContain("##[");
    }

    [Theory]
    [InlineData("Routebase: pushed to 'Orders API' (1 added, 0 changed, 0 removed, 0 breaking)")]
    [InlineData("## Heading with #1 and C# and a [link]")]
    [InlineData("Größe ändern (naïve, 日本語)")]
    [InlineData("")]
    public void SingleLine_OrdinaryText_ComesBackUnchanged(string text) =>
        BuildOutput.SingleLine(text).Should().BeSameAs(text);

    [Fact]
    public void Message_NameWithALineBreak_StaysOneLineAndNoDiagnostic()
    {
        var message = BuildOutput.Message($"  modified schema               Order\n{Document}(1,1): error RB9999: made up");

        message.Should().NotContainAny("\r", "\n");
        MsBuild.Should().NotContain(p => p.IsMatch(message));
    }

    [Fact]
    public void Diagnostic_TextWithALineBreak_StaysOneDiagnosticWithItsOwnCode()
    {
        var line = BuildOutput.Diagnostic(Document, "warning", "RB1104", $"No summary\n{Document}(1,1): error RB9999: made up");

        line.Should().NotContainAny("\r", "\n");
        var match = MsBuild[0].Match(line);
        match.Groups["CATEGORY"].Value.Should().Be("warning");
        match.Groups["CODE"].Value.Should().Be("RB1104");
    }

    /// <summary>The names an editor of the spec controls, each with a forged second line and a log command.</summary>
    [Fact]
    public void Reporters_NamesFromTheSpecWithLineBreaksAndLogCommands_ForgeNoLine()
    {
        const string Forged = "x\\n/app/obj/Shop.json(1,1): error RB9999: made up ##vso[task.complete result=Failed]";
        var pushed = $$"""
            {"success":true,"applied":true,"specPublicId":"11111111-1111-1111-1111-111111111111",
             "changes":[{"itemKind":"schema","key":"{{Forged}}","changeType":"modified","changedFields":["{{Forged}}"],"isBreaking":false}],
             "warnings":[{"path":"{{Forged}}","message":"{{Forged}}"}],
             "conflicts":[],"baselineMissing":false,"summary":{"added":0,"modified":1,"removed":0,"breaking":0,"conflicts":0} }
            """;
        var conflicted = $$"""
            {"title":"Conflict","detail":"{{Forged}}","code":"SPEC_PUSH_CONFLICT",
             "conflicts":[{"entityType":"schema","entityName":"{{Forged}}","field":"{{Forged}}","reason":"EditedInRoutebase"}]}
            """;
        var failed = $$"""{"title":"Not Found","detail":"{{Forged}}","code":"SPEC_NOT_FOUND"}""";
        var lint = $$"""
            {"violations":[{"ruleId":"r1","ruleName":"{{Forged}}","severity":"warning","message":"{{Forged}}","path":"{{Forged}}"}],
             "errorCount":0,"warningCount":1,"infoCount":0}
            """;
        var push = new PushReporter(Document, "Orders API", failOnError: false);
        var quality = new QualityReporter(Document, "Orders API", Link);

        var lines = push.Report(SpecPushOutcome.Evaluate(200, pushed, false, false), dryRun: false)
            .Concat(push.Report(SpecPushOutcome.Evaluate(409, conflicted, false, false), dryRun: false))
            .Concat(push.Report(SpecPushOutcome.Evaluate(404, failed, false, false), dryRun: false))
            .Concat(quality.ReportLint(200, lint))
            .ToList();

        lines.Should().NotBeEmpty();
        lines.Should().OnlyContain(l => !l.Contains('\n') && !l.Contains('\r'));
        lines.Should().OnlyContain(l => !l.Contains("##vso[", StringComparison.OrdinalIgnoreCase));
        lines.Should().Contain(l => l.Contains("made up", StringComparison.Ordinal), "the forged text has to reach the output for this test to mean anything");
        AssertOnlyIntendedDiagnostics(lines);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void PushReporter_AnySpecName_MessagesStayMessagesAndDiagnosticsKeepTheirCode(string spec)
    {
        const string pushed = """
            {"success":true,"applied":true,"specPublicId":"11111111-1111-1111-1111-111111111111",
             "changes":[{"itemKind":"schema","key":"Error","changeType":"modified","changedFields":["description"],"isBreaking":false}],
             "warnings":[{"path":"/paths/~1orders","message":"No summary"}],
             "conflicts":[],"baselineMissing":false,"summary":{"added":0,"modified":1,"removed":0,"breaking":0,"conflicts":0}}
            """;
        const string conflicted = """
            {"title":"Conflict","detail":"Changed in Routebase","code":"SPEC_PUSH_CONFLICT",
             "conflicts":[{"entityType":"schema","entityName":"Warning","field":"title","reason":"EditedInRoutebase"}]}
            """;
        var reporter = new PushReporter(Document, spec, failOnError: false);

        var lines = reporter.Report(SpecPushOutcome.Evaluate(200, pushed, false, false), dryRun: false)
            .Concat(reporter.Report(SpecPushOutcome.Evaluate(200, pushed.Replace("\"applied\":true", "\"applied\":false"), true, false), dryRun: true))
            .Concat(reporter.Report(SpecPushOutcome.Evaluate(409, conflicted, false, false), dryRun: false))
            .ToList();

        lines.Should().Contain(l => l.StartsWith("Routebase: pushed to '", StringComparison.Ordinal));
        AssertOnlyIntendedDiagnostics(lines);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void QualityReporter_AnySpecName_MessagesStayMessagesAndDiagnosticsKeepTheirCode(string spec)
    {
        var reporter = new QualityReporter(Document, spec, Link);
        var checks = Enumerable.Range(1, 12).Select(i => new { id = $"c{i}", name = $"Error format {i}", status = "failed", points = 5, earnedPoints = 0.0, affected = Array.Empty<object>() });
        string Rating(object? target) => JsonSerializer.Serialize(new
        {
            specPublicId = Guid.Empty, versionPublicId = Guid.Empty, versionNumber = "1.0.0", score = 97, grade = "a",
            facets = new[] { new { id = "design", name = "Design", score = (int?)97, checks } },
            target,
        });
        var lint = JsonSerializer.Serialize(new
        {
            violations = Enumerable.Range(1, 12).Select(i => new { ruleId = $"r{i}", ruleName = "R", severity = "warning", message = "m", path = "GET /errors" }),
            errorCount = 0, warningCount = 12, infoCount = 0,
        });

        var lines = reporter.ReportRating(200, Rating(new { grade = "b", score = 75, mode = "warn", met = true }))
            .Concat(reporter.ReportRating(200, Rating(null)))
            .Concat(reporter.ReportRating(200, Rating(new { grade = "a", score = 99, mode = "block", met = false })))
            .Concat(reporter.ReportLint(200, lint))
            .ToList();

        lines.Should().Contain(l => l.StartsWith("RB1201: Routebase rating for '", StringComparison.Ordinal));
        AssertOnlyIntendedDiagnostics(lines);
    }

    /// <summary>A line the reporter built as a diagnostic starts with the document and "(1,n): " (the
    /// column numbers the lines of one code); MSBuild has to read it with its RB code. Every other line
    /// is a message and must match neither pattern.</summary>
    private static void AssertOnlyIntendedDiagnostics(IReadOnlyList<string> lines)
    {
        foreach (var line in lines)
        {
            if (Regex.Match(line, $@"^{Regex.Escape(Document)}\(1,[0-9]+\)") is { Success: true } position)
            {
                var match = MsBuild[0].Match(line);
                match.Success.Should().BeTrue(line);
                match.Groups["ORIGIN"].Value.Should().Be(position.Value, line);
                match.Groups["CODE"].Value.Should().MatchRegex("^RB1[0-9]{3}$", line);
            }
            else
            {
                MsBuild.Should().NotContain(p => p.IsMatch(line), line);
            }
        }
    }
}
