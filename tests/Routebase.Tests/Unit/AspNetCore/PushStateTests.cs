using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Routebase.AspNetCore.Tool.Push;

namespace Routebase.Tests.Unit.AspNetCore;

/// <summary>
/// A CI job that builds the app several times (build, test, publish) pushes an unchanged
/// document once. The state of the last good push lives in the build folder and covers the target, so
/// another spec, project or host pushes again, and a refused push is tried again on the next build.
/// </summary>
[Trait("Category", "Unit")]
public sealed class PushStateTests : IDisposable
{
    private const string ProjectId = "3f2b6c1e-1111-2222-3333-444455556666";
    private const string SpecId = "22222222-2222-2222-2222-222222222222";
    private const string OtherSpecId = "33333333-3333-3333-3333-333333333333";
    private const string VersionId = "44444444-4444-4444-4444-444444444444";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rb-push-state-" + Guid.NewGuid().ToString("N")[..8]);

    public PushStateTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task Push_SameDocumentTwice_PushesOnceAndSaysSoTheSecondTime()
    {
        await using var stub = await Stub.StartAsync(conflictOn: null);

        var first = await RunAsync(stub, SpecId, "v1");
        var second = await RunAsync(stub, SpecId, "v1");

        first.Should().Contain($"Routebase: pushed to '{SpecId}'");
        second.Should().Contain("is unchanged since the last push").And.NotContain("RB12");
        stub.Paths.Count(p => p.EndsWith("/push", StringComparison.Ordinal)).Should().Be(1);
        stub.Paths.Count(p => p.EndsWith("/rating", StringComparison.Ordinal)).Should().Be(1);
    }

    [Fact]
    public async Task Push_ChangedDocument_PushesAgain()
    {
        await using var stub = await Stub.StartAsync(conflictOn: null);

        await RunAsync(stub, SpecId, "v1");
        await RunAsync(stub, SpecId, "v2");

        stub.Paths.Count(p => p.EndsWith("/push", StringComparison.Ordinal)).Should().Be(2);
    }

    [Fact]
    public async Task Push_SameDocumentIntoAnotherSpec_PushesAgain()
    {
        await using var stub = await Stub.StartAsync(conflictOn: null);

        await RunAsync(stub, SpecId, "v1");
        await RunAsync(stub, OtherSpecId, "v1");

        stub.Paths.Should().Contain(p => p.EndsWith($"/specs/{SpecId}/push", StringComparison.Ordinal))
            .And.Contain(p => p.EndsWith($"/specs/{OtherSpecId}/push", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Push_Conflict_IsNotRememberedAndPushesAgain()
    {
        await using var stub = await Stub.StartAsync(conflictOn: SpecId);

        var first = await RunAsync(stub, SpecId, "v1");
        await RunAsync(stub, SpecId, "v1");

        first.Should().Contain("warning RB1102");
        stub.Paths.Count(p => p.EndsWith("/push", StringComparison.Ordinal)).Should().Be(2);
        Directory.EnumerateFiles(_dir, "*.pushed-*").Should().BeEmpty();
    }

    [Fact]
    public async Task Push_OverwriteSwitchedOn_PushesAgain()
    {
        await using var stub = await Stub.StartAsync(conflictOn: null);

        await RunAsync(stub, SpecId, "v1");
        await RunAsync(stub, SpecId, "v1", "--overwrite", "true");

        stub.Paths.Count(p => p.EndsWith("/push", StringComparison.Ordinal)).Should().Be(2);
    }

    [Fact]
    public void PushedStateFile_KeysOnProjectSpecHostAndRegion()
    {
        var project = Guid.Parse(ProjectId);
        var baseline = PushCommand.PushedStateFile(_dir, "/obj/Shop.json", project, SpecId, "https://api.routebase.dev", null);

        PushCommand.PushedStateFile(_dir, "/obj/Shop.json", project, SpecId, "https://API.routebase.dev/", null).Should().Be(baseline);
        PushCommand.PushedStateFile(_dir, "/obj/Shop.json", project, OtherSpecId, "https://api.routebase.dev", null).Should().NotBe(baseline);
        PushCommand.PushedStateFile(_dir, "/obj/Shop.json", Guid.NewGuid(), SpecId, "https://api.routebase.dev", null).Should().NotBe(baseline);
        PushCommand.PushedStateFile(_dir, "/obj/Shop.json", project, SpecId, "https://routebase.example.com", null).Should().NotBe(baseline);
        PushCommand.PushedStateFile(_dir, "/obj/Shop.json", project, SpecId, "https://api.routebase.dev", "us").Should().NotBe(baseline);
    }

    // A link moved to another line pushes again; without a line the name stays as before.
    [Fact]
    public void PushedStateFile_KeysOnTheLine_AndKeepsTheNameWithoutOne()
    {
        var project = Guid.Parse(ProjectId);
        var baseline = PushCommand.PushedStateFile(_dir, "/obj/Shop.json", project, SpecId, "https://api.routebase.dev", null);

        PushCommand.PushedStateFile(_dir, "/obj/Shop.json", project, SpecId, "https://api.routebase.dev", null, line: null).Should().Be(baseline);
        var line3 = PushCommand.PushedStateFile(_dir, "/obj/Shop.json", project, SpecId, "https://api.routebase.dev", null, line: 3);
        line3.Should().NotBe(baseline);
        PushCommand.PushedStateFile(_dir, "/obj/Shop.json", project, SpecId, "https://api.routebase.dev", null, line: 4).Should().NotBe(line3);
        PushCommand.PreviewStateFile(_dir, "/obj/Shop.json", project, SpecId, "https://api.routebase.dev", null, line: 3)
            .Should().NotBe(PushCommand.PreviewStateFile(_dir, "/obj/Shop.json", project, SpecId, "https://api.routebase.dev", null));
    }

    // The preview marker was keyed by the document alone, so the second link of one document
    // never previewed.
    [Fact]
    public async Task Preview_SameDocumentForTwoSpecs_PreviewsEachOnceAndStaysQuietAfterwards()
    {
        await using var stub = await Stub.StartAsync(conflictOn: null);

        await RunAsync(stub, SpecId, "v1", "--mode", "Auto");
        await RunAsync(stub, OtherSpecId, "v1", "--mode", "Auto");
        await RunAsync(stub, SpecId, "v1", "--mode", "Auto");
        await RunAsync(stub, OtherSpecId, "v1", "--mode", "Auto");

        stub.Paths.Where(p => p.EndsWith("/push/preview", StringComparison.Ordinal)).Should().BeEquivalentTo(
            $"/api/projects/{ProjectId}/specs/{SpecId}/push/preview",
            $"/api/projects/{ProjectId}/specs/{OtherSpecId}/push/preview");
        stub.Paths.Should().NotContain(p => p.EndsWith("/push", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Preview_ChangedDocument_PreviewsAgain()
    {
        await using var stub = await Stub.StartAsync(conflictOn: null);

        await RunAsync(stub, SpecId, "v1", "--mode", "Auto");
        await RunAsync(stub, SpecId, "v2", "--mode", "Auto");

        stub.Paths.Count(p => p.EndsWith("/push/preview", StringComparison.Ordinal)).Should().Be(2);
    }

    // Every real push asks for the breaking-change gate; the preview route knows none.
    [Theory]
    [InlineData(null, "refuse")]
    [InlineData("Error", "refuse")]
    [InlineData("Warning", "refuse")]
    [InlineData("Accept", "accept")]
    public async Task Push_SendsTheGateWithWhatRoutebasePushOnBreakingSays(string? onBreaking, string expected)
    {
        await using var stub = await Stub.StartAsync(conflictOn: null);

        await RunAsync(stub, SpecId, "v1", onBreaking is null ? [] : ["--on-breaking", onBreaking]);

        stub.OnBreaking.Should().Equal(expected);
    }

    [Fact]
    public async Task Preview_SendsNoGate()
    {
        await using var stub = await Stub.StartAsync(conflictOn: null);

        await RunAsync(stub, SpecId, "v1", "--mode", "Auto", "--on-breaking", "Accept");

        stub.Paths.Should().ContainSingle().Which.Should().EndWith("/push/preview");
        stub.OnBreaking.Should().Equal([null]);
    }

    [Fact]
    public async Task Push_UnknownOnBreaking_IsRb1105AndMakesNoCall()
    {
        await using var stub = await Stub.StartAsync(conflictOn: null);

        var output = await RunAsync(stub, SpecId, "v1", "--on-breaking", "Warn");

        output.Should().Contain("warning RB1105: RoutebasePushOnBreaking is 'Warn'. Use Error, Warning or Accept.");
        stub.Paths.Should().BeEmpty();
    }

    [Fact]
    public async Task Push_RefusedForBreakingChanges_IsAnErrorAndPushesAgainOnTheNextBuild()
    {
        await using var stub = await Stub.StartAsync(conflictOn: null);

        var first = await RunAsync(stub, SpecId, Stub.BreakingVersion);
        var second = await RunAsync(stub, SpecId, Stub.BreakingVersion);

        first.Should().Contain("error RB1111: Not pushed to").And.Contain($"Decide at {Stub.DecisionUrl} and run this build again");
        second.Should().Contain("error RB1111");
        stub.Paths.Count(p => p.EndsWith("/push", StringComparison.Ordinal)).Should().Be(2);
        stub.Paths.Should().NotContain(p => p.EndsWith("/rating", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Push_RefusedThenAccepted_PushesAndIsRememberedForThePlainRunAfterwards()
    {
        await using var stub = await Stub.StartAsync(conflictOn: null);

        await RunAsync(stub, SpecId, Stub.BreakingVersion);
        var accepted = await RunAsync(stub, SpecId, Stub.BreakingVersion, "--on-breaking", "Accept");
        var plain = await RunAsync(stub, SpecId, Stub.BreakingVersion);

        accepted.Should().Contain($"Routebase: pushed to '{SpecId}'");
        plain.Should().Contain("is unchanged since the last push");
        stub.OnBreaking.Should().Equal("refuse", "accept");
    }

    // The state of the last good push must not outlive a refusal: with it, the build after the change
    // was taken back found its document "unchanged" and never told Routebase that the code matches again.
    [Fact]
    public async Task Push_RefusedAndTheChangeTakenBack_PushesTheOldDocumentAgain()
    {
        await using var stub = await Stub.StartAsync(conflictOn: null);

        await RunAsync(stub, SpecId, "v1");
        await RunAsync(stub, SpecId, Stub.BreakingVersion);
        var back = await RunAsync(stub, SpecId, "v1");

        back.Should().Contain($"Routebase: pushed to '{SpecId}'").And.NotContain("is unchanged since the last push");
        stub.Paths.Count(p => p.EndsWith("/push", StringComparison.Ordinal)).Should().Be(3);
    }

    private async Task<string> RunAsync(Stub stub, string spec, string version, params string[] extra)
    {
        var document = Path.Combine(_dir, "Shop.json");
        await File.WriteAllTextAsync(document, $$$"""{"openapi":"3.1.1","info":{"title":"Orders API","version":"{{{version}}}"},"paths":{}}""");
        var fileList = Path.Combine(_dir, "files.cache");
        await File.WriteAllLinesAsync(fileList, [document]);
        string[] args = ["--file-list", fileList, "--project-name", "Shop", "--project-file", Path.Combine(_dir, "Shop.csproj"),
            "--project", ProjectId, "--mode", "Always", "--state-dir", _dir, "--spec", spec, "--document", "", .. extra];
        using var output = new StringWriter();

        var exit = await PushCommand.RunAsync(args, name => name switch
        {
            "ROUTEBASE_API_KEY" => "test-key",
            "ROUTEBASE_BASE_URL" => stub.BaseUrl,
            _ => null,
        }, output);

        exit.Should().Be(0);
        return output.ToString();
    }

    /// <summary>Push, rating and lint as Routebase answers them; a conflict for one spec, and the
    /// breaking-change gate for a document of <see cref="BreakingVersion"/>.</summary>
    private sealed class Stub : IAsyncDisposable
    {
        public const string BreakingVersion = "2.0.0-breaking";
        public const string DecisionUrl = "https://app.routebase.dev/api-design/push-decisions/7c0d2a55-0000-4000-8000-000000000001?project=p&spec=s";

        private readonly WebApplication _app;
        private readonly ConcurrentQueue<string> _paths = new();
        private readonly ConcurrentQueue<string?> _onBreaking = new();

        /// <summary>The <c>OnBreaking</c> of every push and preview, null where the request has no such field.</summary>
        public IReadOnlyList<string?> OnBreaking => _onBreaking.ToList();

        private async Task<(string Content, string? OnBreaking)> ReadAsync(HttpContext context)
        {
            using var body = await JsonDocument.ParseAsync(context.Request.Body);
            string content = "";
            string? onBreaking = null;
            foreach (var property in body.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "content", StringComparison.OrdinalIgnoreCase))
                    content = property.Value.GetString() ?? "";
                else if (string.Equals(property.Name, "onBreaking", StringComparison.OrdinalIgnoreCase))
                    onBreaking = property.Value.GetString();
            }
            _onBreaking.Enqueue(onBreaking);
            return (content, onBreaking);
        }

        private Stub(WebApplication app) => _app = app;

        public string BaseUrl => _app.Urls.First();

        public IReadOnlyList<string> Paths => _paths.ToList();

        public static async Task<Stub> StartAsync(string? conflictOn)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            var app = builder.Build();
            var stub = new Stub(app);

            app.MapPost("/api/projects/{projectId}/specs/{specId}/push", async (HttpContext c, string specId) =>
            {
                stub._paths.Enqueue(c.Request.Path.Value!);
                var (content, onBreaking) = await stub.ReadAsync(c);
                if (content.Contains(BreakingVersion, StringComparison.Ordinal) && onBreaking != "accept")
                {
                    return Results.Json(new
                    {
                        title = "Conflict", status = 409, detail = "The file has breaking changes against the draft, so nothing was written.", code = "SPEC_PUSH_BREAKING",
                        breakingChanges = new[] { new { itemKind = "endpoint", key = "DELETE /orders/{id}", changeType = "removed", isBreaking = true, breakingReasons = new[] { "Endpoint removed." } } },
                        conflicts = Array.Empty<object>(), proposalId = "7c0d2a55-0000-4000-8000-000000000001", decisionUrl = DecisionUrl,
                    }, statusCode: 409);
                }
                if (specId == conflictOn)
                {
                    return Results.Json(new
                    {
                        title = "Conflict", detail = "Edited in Routebase.", code = "SPEC_PUSH_CONFLICT",
                        conflicts = new[] { new { entityType = "endpoint", entityName = "GET /orders", field = "summary", reason = "EditedInRoutebase" } },
                    }, statusCode: 409);
                }
                return Results.Json(new
                {
                    success = true, applied = true, specPublicId = specId, specVersionPublicId = VersionId,
                    changes = Array.Empty<object>(), conflicts = Array.Empty<object>(), baselineMissing = false,
                    summary = new { added = 0, modified = 0, removed = 0, breaking = 0, conflicts = 0 },
                });
            });
            app.MapPost("/api/projects/{projectId}/specs/{specId}/push/preview", async (HttpContext c, string specId) =>
            {
                stub._paths.Enqueue(c.Request.Path.Value!);
                await stub.ReadAsync(c);
                return Results.Json(new
                {
                    success = true, applied = false, specPublicId = specId, specVersionPublicId = VersionId,
                    changes = Array.Empty<object>(), conflicts = Array.Empty<object>(), baselineMissing = false,
                    summary = new { added = 0, modified = 0, removed = 0, breaking = 0, conflicts = 0 },
                });
            });
            app.MapGet("/api/projects/{projectId}/specs/{specId}/rating", (HttpContext c, string specId) =>
            {
                stub._paths.Enqueue(c.Request.Path.Value!);
                return Results.Json(new { specPublicId = specId, versionPublicId = VersionId, versionNumber = "1.0.0", score = 90, grade = "a" });
            });
            app.MapPost("/api/projects/{projectId}/specs/{specId}/style-guide/validate", (HttpContext c) =>
            {
                stub._paths.Enqueue(c.Request.Path.Value!);
                return Results.Json(new { violations = Array.Empty<object>(), errorCount = 0, warningCount = 0, infoCount = 0 });
            });

            await app.StartAsync();
            return stub;
        }

        public async ValueTask DisposeAsync() => await _app.DisposeAsync();
    }
}
