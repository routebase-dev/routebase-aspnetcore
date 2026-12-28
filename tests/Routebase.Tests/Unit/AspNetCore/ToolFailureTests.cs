using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Routebase.AspNetCore.Tool.Push;

namespace Routebase.Tests.Unit.AspNetCore;

/// <summary>Serial, because the YAML case redirects the process-wide console and the timeout case sets
/// the preview budget of the tool.</summary>
[CollectionDefinition(nameof(ToolFailureTests), DisableParallelization = true)]
public sealed class ToolFailureCollection;

/// <summary>
/// No failure of rb-openapi may fail the customer's build. Each case ends with exit code 0 and
/// one warning line, where before the build ended with MSB3073 (measured with the packed package).
/// </summary>
[Trait("Category", "Unit")]
[Collection(nameof(ToolFailureTests))]
public sealed class ToolFailureTests : IDisposable
{
    private const string ProjectId = "3f2b6c1e-1111-2222-3333-444455556666";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rb-tool-" + Guid.NewGuid().ToString("N")[..8]);

    public ToolFailureTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_dir))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task Push_HostAnswersHtml_WarnsRb1103AndExitsZero()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        app.MapGet("/api/projects/{projectId}/specs", () => Results.Content("<html><body>Sign in</body></html>", "text/html"));
        await app.StartAsync();
        using var output = new StringWriter();

        var exit = await PushCommand.RunAsync(PushArgs("Always"), Environment(app.Urls.First()), output);

        exit.Should().Be(0);
        output.ToString().Should().Contain("(1,1): warning RB1103: The host at").And.Contain("did not answer with JSON");
    }

    [Theory]
    [InlineData("Always", "/push")]
    [InlineData("Auto", "/push/preview")]
    public async Task Push_SpecLinkedByIdAndHostAnswersHtml_NamesTheHostInsteadOfNoDetails(string mode, string route)
    {
        // A spec linked by its ID skips the spec list, so the first call is the push itself. The push
        // client hands back status and body, and a 200 with HTML read "The push failed: no details".
        const string specId = "22222222-2222-2222-2222-222222222222";
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        app.MapPost($"/api/projects/{{projectId}}/specs/{specId}{route}", () => Results.Content("<html><body>Sign in</body></html>", "text/html"));
        await app.StartAsync();
        using var output = new StringWriter();
        var args = PushArgs(mode);
        args[Array.IndexOf(args, "--spec") + 1] = specId;

        var exit = await PushCommand.RunAsync(args, Environment(app.Urls.First()), output);

        exit.Should().Be(0);
        output.ToString().Should().Contain("(1,1): warning RB1103: The host at").And.Contain("answered 200 without a push result").And.NotContain("no details");
        // A preview that got no result must run again on the next build.
        Directory.EnumerateFiles(_dir, "*.sha256").Should().BeEmpty();
    }

    [Fact]
    public async Task Preview_HostNeverAnswers_StopsAfterTheBudgetWithRb1103()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var accepted = new List<TcpClient>();
        _ = Task.Run(async () =>
        {
            // Accept and never answer.
            while (true)
                accepted.Add(await listener.AcceptTcpClientAsync());
        });
        var budget = PushCommand.PreviewBudget;
        PushCommand.PreviewBudget = TimeSpan.FromSeconds(1);
        try
        {
            using var output = new StringWriter();
            var started = DateTime.UtcNow;

            var exit = await PushCommand.RunAsync(PushArgs("Auto"), Environment($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}"), output);

            exit.Should().Be(0);
            output.ToString().Should().Contain("warning RB1103: Routebase did not answer within 1 seconds");
            (DateTime.UtcNow - started).Should().BeLessThan(TimeSpan.FromSeconds(30));
        }
        finally
        {
            PushCommand.PreviewBudget = budget;
            listener.Stop();
            foreach (var client in accepted.ToList())
                client.Dispose();
        }
    }

    [Fact]
    public async Task Yaml_ReadOnlyFile_WarnsRb1002AndExitsZero()
    {
        var json = Path.Combine(_dir, "Shop.Api.json");
        var yaml = Path.Combine(_dir, "Shop.Api.yaml");
        await File.WriteAllTextAsync(json, """{"openapi":"3.1.1","info":{"title":"Shop","version":"1"},"paths":{}}""");
        await File.WriteAllTextAsync(yaml, "old: content\n");
        File.SetAttributes(yaml, FileAttributes.ReadOnly);

        var original = Console.Out;
        using var output = new StringWriter();
        int exit;
        Console.SetOut(output);
        try
        {
            // The compiler's synchronous Main of the top-level program, which waits for the async body.
            var entryPoint = typeof(PushCommand).Assembly.EntryPoint!;
            exit = (int)entryPoint.Invoke(null, [new[] { json, "--response-hint", "false" }])!;
        }
        finally
        {
            Console.SetOut(original);
        }

        exit.Should().Be(0);
        output.ToString().Should().Contain($"{yaml}(1,1): warning RB1002: The YAML copy could not be written.");
        (await File.ReadAllTextAsync(yaml)).Should().Be("old: content\n");
    }

    private string[] PushArgs(string mode)
    {
        var document = Path.Combine(_dir, "Shop.Api.json");
        File.WriteAllText(document, """{"openapi":"3.1.1","info":{"title":"Orders API","version":"1"},"paths":{}}""");
        var fileList = Path.Combine(_dir, "files.cache");
        File.WriteAllLines(fileList, [document]);
        return ["--file-list", fileList, "--project-name", "Shop.Api", "--project-file", Path.Combine(_dir, "Shop.Api.csproj"),
            "--project", ProjectId, "--mode", mode, "--state-dir", _dir, "--spec", "Orders API", "--document", ""];
    }

    private static Func<string, string?> Environment(string baseUrl) => name => name switch
    {
        "ROUTEBASE_API_KEY" => "test-key",
        "ROUTEBASE_BASE_URL" => baseUrl,
        _ => null,
    };
}
