using Routebase.AspNetCore.Tool.Push;

namespace Routebase.Tests.Unit.AspNetCore;

/// <summary>
/// A linked build warns RB1108 for every generated document that no link pushes and
/// no RoutebaseIgnoreDocument keeps out, and RB1105 for an exclusion that names no document.
/// </summary>
[Trait("Category", "Unit")]
public class LinkCoverageTests
{
    private static readonly string[] Files =
    [
        "/app/obj/Shop.Api.json",
        "/app/obj/Shop.Api.yaml",
        "/app/obj/Shop.Api_internal.json",
        "/app/obj/Shop.Api_internal.yaml",
    ];

    [Fact]
    public void Check_EveryDocumentLinked_ReportsNothing()
    {
        var (unlinked, unknown) = LinkCoverage.Check(Files, [null, "internal"], [], "Shop.Api");

        unlinked.Should().BeEmpty();
        unknown.Should().BeEmpty();
    }

    [Fact]
    public void Check_NamedDocumentWithoutLink_ReportsItByName()
    {
        var (unlinked, _) = LinkCoverage.Check(Files, [""], [], "Shop.Api");

        unlinked.Should().ContainSingle()
            .Which.Should().Be(new UnlinkedDocument("/app/obj/Shop.Api_internal.json", "internal", "Shop.Api_internal"));
    }

    [Fact]
    public void Check_DefaultDocumentWithoutLink_ReportsItWithoutName()
    {
        var (unlinked, _) = LinkCoverage.Check(Files, ["internal"], [], "Shop.Api");

        unlinked.Should().ContainSingle()
            .Which.Should().Be(new UnlinkedDocument("/app/obj/Shop.Api.json", null, "Shop.Api"));
    }

    [Fact]
    public void Check_Exclusions_ByDocumentNameAndByFileNameForTheDefault()
    {
        LinkCoverage.Check(Files, [null], ["internal"], "Shop.Api").Unlinked.Should().BeEmpty();
        LinkCoverage.Check(Files, ["internal"], ["Shop.Api"], "Shop.Api").Unlinked.Should().BeEmpty();
    }

    [Fact]
    public void Check_ExclusionWithoutDocument_IsUnknown()
    {
        var (unlinked, unknown) = LinkCoverage.Check(Files, [null, "internal"], ["missing", ""], "Shop.Api");

        unlinked.Should().BeEmpty();
        unknown.Should().Equal("missing");
    }

    [Fact]
    public void Check_NoDocuments_ReportsNothing()
    {
        var (unlinked, unknown) = LinkCoverage.Check([], [null], [], "Shop.Api");

        unlinked.Should().BeEmpty();
        unknown.Should().BeEmpty();
    }

    [Theory]
    // Before, the link "v2" covered Shop_v1_admin_v2.json and RB1108 reported "v2" as unlinked.
    [InlineData(false)]
    [InlineData(true)]
    public void Check_DocumentNamesThatEndAlike_EachLinkCoversItsOwnFile(bool reversed)
    {
        string[] files = ["/app/obj/Shop_v1.json", "/app/obj/Shop_v1_admin_v2.json", "/app/obj/Shop_v1_v2.json"];
        if (reversed)
            Array.Reverse(files);

        LinkCoverage.Check(files, [null, "admin_v2", "v2"], [], "Shop_v1").Unlinked.Should().BeEmpty();

        var (unlinked, _) = LinkCoverage.Check(files, [null, "v2"], [], "Shop_v1");
        unlinked.Should().ContainSingle()
            .Which.Should().Be(new UnlinkedDocument("/app/obj/Shop_v1_admin_v2.json", "admin_v2", "Shop_v1_admin_v2"));
    }

    [Fact]
    public void Check_AmbiguousSuffixInOwnFileNames_CoversNothing()
    {
        string[] files = ["/app/obj/api_admin_v2.json", "/app/obj/api_x_v2.json"];

        LinkCoverage.Check(files, ["v2"], [], "Shop.Api").Unlinked.Should().HaveCount(2);
    }

    [Fact]
    public void Run_UnreadableFileList_WarnsRb1105AndExitsZero()
    {
        // No failure of the tool fails the build. A file list held open exclusively cannot be read.
        var fileList = Path.Combine(Path.GetTempPath(), $"rb-links-{Guid.NewGuid():N}.cache");
        File.WriteAllLines(fileList, Files);
        try
        {
            using var output = new StringWriter();
            int exit;
            using (new FileStream(fileList, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                exit = LinkCoverage.Run(["--file-list", fileList, "--project-file", "/app/Shop.Api.csproj", "--linked", "[]"], output);

            exit.Should().Be(0);
            output.ToString().Should().StartWith("/app/Shop.Api.csproj(1,1): warning RB1105: The check for documents without a RoutebaseSpecLink failed:");
        }
        finally
        {
            File.Delete(fileList);
        }
    }

    // Both RB1105 name the project file, so each gets its own column for VS Code's Problems panel.
    [Fact]
    public void Run_TwoUnknownExclusions_EachRb1105HasItsOwnPosition()
    {
        var fileList = Path.Combine(Path.GetTempPath(), $"rb-links-{Guid.NewGuid():N}.cache");
        File.WriteAllLines(fileList, Files);
        try
        {
            using var output = new StringWriter();

            LinkCoverage.Run(
                ["--file-list", fileList, "--project-name", "Shop.Api", "--project-file", "/app/Shop.Api.csproj",
                 "--linked", "[];[internal]", "--ignored", "[nothing];[other]"],
                output);

            output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(l => l[..l.IndexOf(": warning", StringComparison.Ordinal)])
                .Should().Equal("/app/Shop.Api.csproj(1,1)", "/app/Shop.Api.csproj(1,2)");
        }
        finally
        {
            File.Delete(fileList);
        }
    }

    [Fact]
    public void Run_WritesRb1108PerUnlinkedDocumentAndRb1105PerUnknownExclusion()
    {
        var fileList = Path.Combine(Path.GetTempPath(), $"rb-links-{Guid.NewGuid():N}.cache");
        File.WriteAllLines(fileList, Files);
        try
        {
            using var output = new StringWriter();

            var exit = LinkCoverage.Run(
                ["--file-list", fileList, "--project-name", "Shop.Api", "--project-file", "/app/Shop.Api.csproj",
                 "--linked", "[]", "--ignored", "[nothing]"],
                output);

            exit.Should().Be(0);
            var lines = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            lines.Should().Equal(
                "/app/obj/Shop.Api_internal.json(1,1): warning RB1108: The build writes the OpenAPI document 'internal', but no RoutebaseSpecLink pushes it. Link it with <RoutebaseSpecLink Include=\"<spec name or ID>\" Document=\"internal\" />, or keep it out with <RoutebaseIgnoreDocument Include=\"internal\" />.",
                "/app/Shop.Api.csproj(1,1): warning RB1105: RoutebaseIgnoreDocument 'nothing' names no document the build wrote. Use the name of a named document, or the file name without .json for the default one.");
        }
        finally
        {
            File.Delete(fileList);
        }
    }

    [Fact]
    public void Run_UnlinkedDefaultDocument_SuggestsTheLinkWithoutDocumentAndTheFileNameExclusion()
    {
        var fileList = Path.Combine(Path.GetTempPath(), $"rb-links-{Guid.NewGuid():N}.cache");
        File.WriteAllLines(fileList, Files);
        try
        {
            using var output = new StringWriter();

            LinkCoverage.Run(["--file-list", fileList, "--project-name", "Shop.Api", "--linked", "[internal]", "--ignored", ""], output);

            output.ToString().Trim().Should().Be(
                "/app/obj/Shop.Api.json(1,1): warning RB1108: The build writes the default OpenAPI document, but no RoutebaseSpecLink pushes it. Link it with <RoutebaseSpecLink Include=\"<spec name or ID>\" />, or keep it out with <RoutebaseIgnoreDocument Include=\"Shop.Api\" />.");
        }
        finally
        {
            File.Delete(fileList);
        }
    }
}
