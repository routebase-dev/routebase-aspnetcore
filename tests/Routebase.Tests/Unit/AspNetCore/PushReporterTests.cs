using Routebase.AspNetCore.Tool.Push;

namespace Routebase.Tests.Unit.AspNetCore;

/// <summary>
/// The answer of a push becomes build output. Canonical lines become MSBuild warnings, or
/// errors with RoutebasePushFailOnError; the outcome itself comes from SpecPushOutcome.
/// </summary>
[Trait("Category", "Unit")]
public class PushReporterTests
{
    private const string Document = "/app/obj/Shop.json";

    private const string Pushed = """
        {"success":true,"applied":true,"specPublicId":"11111111-1111-1111-1111-111111111111",
         "changes":[{"itemKind":"endpoint","key":"POST /orders","changeType":"added","isBreaking":false}],
         "warnings":[{"path":"/paths/~1orders","message":"No summary"}],
         "conflicts":[],"baselineMissing":false,"summary":{"added":1,"modified":0,"removed":0,"breaking":0,"conflicts":0}}
        """;

    private const string Previewed = """
        {"success":true,"applied":false,"specPublicId":"11111111-1111-1111-1111-111111111111",
         "changes":[{"itemKind":"endpoint","key":"DELETE /orders/{id}","changeType":"removed","isBreaking":true}],
         "conflicts":[],"baselineMissing":false,"summary":{"added":0,"modified":0,"removed":1,"breaking":1,"conflicts":0}}
        """;

    private const string PreviewedFive = """
        {"success":true,"applied":false,"specPublicId":"11111111-1111-1111-1111-111111111111",
         "changes":[{"itemKind":"endpoint","key":"DELETE /orders/{id}","changeType":"removed","isBreaking":true},
                    {"itemKind":"schema","key":"Order","changeType":"modified","isBreaking":true},
                    {"itemKind":"parameterComponent","key":"limit","changeType":"modified","isBreaking":true},
                    {"itemKind":"endpoint","key":"GET /orders","changeType":"modified","isBreaking":true},
                    {"itemKind":"endpoint","key":"POST /orders","changeType":"modified","isBreaking":true},
                    {"itemKind":"endpoint","key":"GET /health","changeType":"added","isBreaking":false}],
         "conflicts":[],"baselineMissing":false,"summary":{"added":1,"modified":3,"removed":1,"breaking":5,"conflicts":0}}
        """;

    // The 409 of a push the breaking-change gate refused.
    private const string Refused = """
        {"type":"https://httpstatuses.io/409","title":"Conflict","status":409,
         "detail":"The file has breaking changes against the draft, so nothing was written.","code":"SPEC_PUSH_BREAKING",
         "breakingChanges":[{"itemKind":"endpoint","key":"DELETE /orders/{id}","changeType":"removed","changedFields":[],"isBreaking":true,"breakingReasons":["Endpoint removed."]}],
         "conflicts":[],"proposalId":"7c0d2a55-0000-4000-8000-000000000001",
         "decisionUrl":"https://app.routebase.dev/api-design/push-decisions/7c0d2a55-0000-4000-8000-000000000001?project=p&spec=s"}
        """;

    private const string Conflicted = """
        {"title":"Conflict","detail":"Changed in Routebase","code":"SPEC_PUSH_CONFLICT",
         "conflicts":[{"entityType":"endpoint","entityName":"GET /orders","field":"summary","reason":"EditedInRoutebase"}]}
        """;

    [Fact]
    public void Report_Push_SummarizesAndTurnsServerWarningsIntoRb1104()
    {
        var lines = Report(200, Pushed, dryRun: false);

        lines[0].Should().Be("Routebase: pushed to 'Orders API' (1 added, 0 changed, 0 removed, 0 breaking)");
        lines.Should().Contain(l => l.Contains("POST /orders"));
        lines.Should().Contain($"{Document}(1,1): warning RB1104: /paths/~1orders: No summary");
    }

    // One Problems entry per file, code and position in VS Code, so each RB1104 gets its column.
    [Fact]
    public void Report_TwoServerWarnings_EachRb1104HasItsOwnPosition()
    {
        var body = Pushed.Replace(
            "[{\"path\":\"/paths/~1orders\",\"message\":\"No summary\"}]",
            "[{\"path\":\"/paths/~1orders\",\"message\":\"No summary\"},{\"path\":\"/paths/~1items\",\"message\":\"No summary\"}]");

        var lines = Report(200, body, dryRun: false);

        lines.Where(l => l.Contains("RB1104")).Should().Equal(
            $"{Document}(1,1): warning RB1104: /paths/~1orders: No summary",
            $"{Document}(1,2): warning RB1104: /paths/~1items: No summary");
    }

    [Fact]
    public void Report_FirstPushSetup_GetsItsOwnCodeInsteadOfRb1104()
    {
        var body = Pushed.Replace(
            "[{\"path\":\"/paths/~1orders\",\"message\":\"No summary\"}]",
            "[{\"path\":\"setup\",\"message\":\"Setup started in the background: mock server and rules.\"}]");

        var lines = Report(200, body, dryRun: false);

        lines.Should().Contain($"{Document}(1,1): warning RB1109: First push into 'Orders API': Setup started in the background: mock server and rules.");
        lines.Should().NotContain(l => l.Contains("RB1104"));
    }

    [Fact]
    public void Report_Preview_SaysPreviewAndShowsBreakingChanges()
    {
        var lines = Report(200, Previewed, dryRun: true);

        lines[0].Should().Be("Routebase: preview for 'Orders API' (0 added, 0 changed, 1 removed, 1 breaking)");
        lines.Should().Contain(l => l.Contains("DELETE /orders/{id}") && l.Contains("BREAKING"));
    }

    [Fact]
    public void Report_PreviewWithChanges_IsAlsoAnRb1106WarningForTheTerminalLogger()
    {
        var lines = Report(200, Pushed.Replace("\"applied\":true", "\"applied\":false"), dryRun: true);

        lines.Should().Contain($"{Document}(1,1): warning RB1106: A push to 'Orders API' would change it: 1 added, 0 changed, 0 removed, 0 breaking. A CI build of the default branch pushes it.");
    }

    // The package asks for the breaking-change gate on every push, so a preview with breaking
    // changes says that the push it stands for needs a decision.
    [Fact]
    public void Report_PreviewWithBreakingChanges_NamesThemAndSaysADecisionIsNeeded()
    {
        var lines = Report(200, Previewed, dryRun: true);

        lines.Should().Contain($"{Document}(1,1): warning RB1106: A push to 'Orders API' would need a decision: 1 breaking change against the draft (DELETE /orders/{{id}}). " +
            "Routebase refuses that push (RB1111) until the decision is made there or the code matches the contract again. " +
            "All changes: 0 added, 0 changed, 1 removed, 1 breaking.");
        lines.Should().NotContain(l => l.Contains("would change it"));
    }

    [Fact]
    public void Report_PreviewWithManyBreakingChanges_NamesThreeAndCountsTheRest()
    {
        var lines = Report(200, PreviewedFive, dryRun: true);

        lines.Should().Contain(l => l.Contains("warning RB1106: A push to 'Orders API' would need a decision: 5 breaking changes against the draft " +
            "(DELETE /orders/{id}, schema Order, parameterComponent limit and 2 more)."));
    }

    [Fact]
    public void Report_PreviewWithBreakingChangesAndAccept_SaysThatThisBuildAcceptsNothing()
    {
        var lines = Report(200, Previewed, dryRun: true, onBreaking: OnBreaking.Accept);

        lines.Should().Contain($"{Document}(1,1): warning RB1106: A push to 'Orders API' would change it: 0 added, 0 changed, 1 removed, 1 breaking. " +
            "RoutebasePushOnBreaking is Accept, but this build only previews and accepts nothing. A build that pushes takes the breaking change.");
    }

    [Fact]
    public void Report_PreviewWithConflictsAndBreakingChanges_SaysBoth()
    {
        const string body = """
            {"success":true,"applied":false,"specPublicId":"11111111-1111-1111-1111-111111111111",
             "changes":[{"itemKind":"endpoint","key":"DELETE /orders/{id}","changeType":"removed","isBreaking":true,"breakingReasons":["Endpoint removed."]}],
             "conflicts":[{"entityType":"endpoint","entityName":"GET /orders","field":"summary","reason":"EditedInRoutebase"}],
             "baselineMissing":false,"summary":{"added":0,"modified":0,"removed":1,"breaking":1,"conflicts":1}}
            """;

        var lines = Report(200, body, dryRun: true);

        lines[0].Should().Contain("warning RB1102: A push to 'Orders API' would be refused");
        lines.Should().Contain(l => l.Contains("warning RB1106: A push to 'Orders API' would need a decision: 1 breaking change"));
        lines.Should().Contain("  breaking   DELETE /orders/{id}  Endpoint removed.");
    }

    [Fact]
    public void Report_PreviewWithoutChanges_HasNoWarning()
    {
        const string unchanged = """
            {"success":true,"applied":false,"specPublicId":"11111111-1111-1111-1111-111111111111","changes":[],
             "conflicts":[],"baselineMissing":false,"summary":{"added":0,"modified":0,"removed":0,"breaking":0,"conflicts":0}}
            """;

        var lines = Report(200, unchanged, dryRun: true);

        lines.Should().NotContain(l => l.Contains("warning"));
    }

    [Fact]
    public void Report_PushWithChanges_HasNoPreviewWarning()
    {
        var lines = Report(200, Pushed, dryRun: false);

        lines.Should().NotContain(l => l.Contains("RB1106"));
    }

    [Fact]
    public void Report_Conflict_IsRb1102WithTheConflictsAndTheOverwriteHint()
    {
        var lines = Report(409, Conflicted, dryRun: false);

        lines[0].Should().StartWith($"{Document}(1,1): warning RB1102: Not pushed to 'Orders API'").And.Contain("RoutebasePushOverwrite");
        lines.Should().Contain(l => l.Contains("GET /orders.summary"));
    }

    // The build names the way that keeps the value, next to the one that replaces it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Report_Conflict_AlsoSaysThatTextCanStayInRoutebase(bool dryRun)
    {
        const string conflictedPreview = """
            {"success":true,"applied":false,"specPublicId":"11111111-1111-1111-1111-111111111111","changes":[],
             "conflicts":[{"entityType":"endpoint","entityName":"GET /orders","field":"summary","reason":"EditedInRoutebase"}],
             "baselineMissing":false,"summary":{"added":0,"modified":0,"removed":0,"breaking":0,"conflicts":1}}
            """;

        var lines = Report(dryRun ? 200 : 409, dryRun ? conflictedPreview : Conflicted, dryRun);

        lines[0].Should().Contain("RB1102")
            .And.Contain("An edited summary or description can stay instead")
            .And.Contain("'Keep text edited in Routebase'")
            .And.EndWith("in the spec settings.");
        lines[0].Should().NotContain("\"", "a double quote would end the quoted argument of the build line early");
    }

    [Fact]
    public void Report_PreviewWithConflicts_SaysThePushWouldBeRefused()
    {
        const string body = """
            {"success":true,"applied":false,"specPublicId":"11111111-1111-1111-1111-111111111111","changes":[],
             "conflicts":[{"entityType":"endpoint","entityName":"GET /orders","field":"summary","reason":"EditedInRoutebase"}],
             "baselineMissing":false,"summary":{"added":0,"modified":0,"removed":0,"breaking":0,"conflicts":1}}
            """;

        var lines = Report(200, body, dryRun: true);

        lines[0].Should().Contain("warning RB1102: A push to 'Orders API' would be refused");
    }

    // A push the breaking-change gate refused. An error without RoutebasePushFailOnError,
    // because RoutebasePushOnBreaking decides, and its default is Error.
    [Fact]
    public void Report_BreakingRefusal_IsAnRb1111ErrorWithTheDecisionPage()
    {
        var lines = Report(409, Refused, dryRun: false);

        lines[0].Should().Be($"{Document}(1,1): error RB1111: Not pushed to 'Orders API': a decision is needed for 1 breaking change against the draft (DELETE /orders/{{id}}). " +
            "Decide at https://app.routebase.dev/api-design/push-decisions/7c0d2a55-0000-4000-8000-000000000001?project=p&spec=s and run this build again, " +
            "or change the code so it matches the contract again. " +
            "One run can accept with -p:RoutebasePushOnBreaking=Accept, unless the spec allows that only in Routebase.");
        lines.Should().Contain("  breaking   DELETE /orders/{id}  Endpoint removed.");
        lines.Should().NotContain(l => l.Contains("RB1102") || l.Contains("RoutebasePushOverwrite"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Report_BreakingRefusal_WithWarning_IsAWarningWhateverFailOnErrorSays(bool failOnError)
    {
        var reporter = new PushReporter(Document, "Orders API", failOnError, OnBreaking.Warning);

        var lines = reporter.Report(SpecPushOutcome.Evaluate(409, Refused, false, false), dryRun: false);

        lines[0].Should().StartWith($"{Document}(1,1): warning RB1111: Not pushed to 'Orders API'");
        lines.Should().NotContain(l => l.Contains(": error "));
    }

    [Fact]
    public void Report_BreakingRefusal_WithConflicts_NamesOverwriteAndListsBoth()
    {
        var body = Refused.Replace("\"conflicts\":[]",
            "\"conflicts\":[{\"entityType\":\"endpoint\",\"entityName\":\"GET /orders\",\"field\":\"summary\",\"reason\":\"edited\"}]");

        var lines = Report(409, body, dryRun: false);

        lines[0].Should().StartWith($"{Document}(1,1): error RB1111:")
            .And.EndWith("Values the document owns were also changed in Routebase, so a run that accepts needs -p:RoutebasePushOverwrite=true as well.");
        lines.Should().Contain("  breaking   DELETE /orders/{id}  Endpoint removed.");
        lines.Should().Contain(l => l.Contains("edited") && l.Contains("GET /orders.summary"));
    }

    [Fact]
    public void Report_BreakingRefusal_WithoutListAndLink_StillSaysWhatToDo()
    {
        const string body = """{"title":"Conflict","status":409,"detail":"Nothing was written.","code":"SPEC_PUSH_BREAKING"}""";

        var lines = Report(409, body, dryRun: false);

        lines.Should().ContainSingle().Which.Should().Be($"{Document}(1,1): error RB1111: Not pushed to 'Orders API': a decision is needed for breaking changes against the draft. " +
            "Decide in Routebase and run this build again, or change the code so it matches the contract again. " +
            "One run can accept with -p:RoutebasePushOnBreaking=Accept, unless the spec allows that only in Routebase.");
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("/api-design/push-decisions/1")]
    [InlineData("file:///etc/passwd")]
    [InlineData("not a link")]
    public void Report_BreakingRefusal_LinkThatIsNoWebAddress_IsLeftOut(string decisionUrl)
    {
        var body = Refused.Replace("https://app.routebase.dev/api-design/push-decisions/7c0d2a55-0000-4000-8000-000000000001?project=p&spec=s", decisionUrl);

        var lines = Report(409, body, dryRun: false);

        lines[0].Should().Contain("Decide in Routebase and run this build again").And.NotContain(decisionUrl);
    }

    [Fact]
    public void Report_AcceptOnlyInApp_IsAnRb1111ErrorThatSendsToTheApp()
    {
        var lines = Report(409, Refused.Replace("SPEC_PUSH_BREAKING", "SPEC_PUSH_ACCEPT_IN_APP"), dryRun: false, onBreaking: OnBreaking.Accept);

        lines[0].Should().Be($"{Document}(1,1): error RB1111: Not pushed to 'Orders API': a decision is needed for 1 breaking change against the draft (DELETE /orders/{{id}}), " +
            "and this spec lets only a signed-in user in Routebase accept. " +
            "Decide at https://app.routebase.dev/api-design/push-decisions/7c0d2a55-0000-4000-8000-000000000001?project=p&spec=s and run this build again, " +
            "or change the code so it matches the contract again.");
        lines[0].Should().NotContain("RoutebasePushOnBreaking=Accept");
    }

    // A 409 that is no conflict read "values the document owns were changed" before and
    // advised RoutebasePushOverwrite, which helps a spec without a draft as little as a refused change.
    [Theory]
    [InlineData("VERSION_IMMUTABLE", false)]
    [InlineData("DRAFT_AMBIGUOUS", false)]
    [InlineData("VERSION_IMMUTABLE", true)]
    public void Report_RefusalThatIsNoConflict_IsRb1103WithTheTextOfTheServer(string code, bool dryRun)
    {
        var body = $$"""{"title":"Conflict","status":409,"detail":"The spec has no draft to push into.","code":"{{code}}"}""";

        var lines = Report(409, body, dryRun);

        lines.Should().ContainSingle().Which.Should().Be(
            $"{Document}(1,1): warning RB1103: Routebase refused the push: The spec has no draft to push into. ({code})");
    }

    [Theory]
    [InlineData(400, """{"success":false,"applied":false,"specPublicId":"11111111-1111-1111-1111-111111111111","errors":[{"path":"/info","message":"Missing"}],"baselineMissing":false}""", "Routebase rejected the document")]
    [InlineData(401, """{"title":"Unauthorized"}""", "The API key was refused")]
    [InlineData(404, """{"title":"Not found","detail":"Spec not found"}""", "The project or spec was not found")]
    [InlineData(503, "", "The push failed")]
    public void Report_Failure_IsRb1103WithTheReason(int status, string body, string reason)
    {
        var lines = Report(status, body, dryRun: false);

        lines.Should().ContainSingle().Which.Should().StartWith($"{Document}(1,1): warning RB1103: {reason}");
    }

    [Fact]
    public void Report_FailOnError_TurnsTheWarningIntoAnError()
    {
        var reporter = new PushReporter(Document, "Orders API", failOnError: true);

        var lines = reporter.Report(SpecPushOutcome.Evaluate(409, Conflicted, false, false), dryRun: false);

        lines[0].Should().StartWith($"{Document}(1,1): error RB1102:");
    }

    [Fact]
    public void Report_FailOnError_KeepsServerWarningsAsWarnings()
    {
        var reporter = new PushReporter(Document, "Orders API", failOnError: true);

        var lines = reporter.Report(SpecPushOutcome.Evaluate(200, Pushed, false, false), dryRun: false);

        lines.Should().Contain(l => l.Contains("warning RB1104"));
        lines.Should().NotContain(l => l.Contains(": error "));
    }

    private static IReadOnlyList<string> Report(int status, string body, bool dryRun, OnBreaking onBreaking = OnBreaking.Error) =>
        new PushReporter(Document, "Orders API", failOnError: false, onBreaking).Report(SpecPushOutcome.Evaluate(status, body, dryRun, overwrite: false), dryRun);
}
