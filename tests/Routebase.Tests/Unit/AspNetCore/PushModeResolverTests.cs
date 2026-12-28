using Routebase.AspNetCore.Tool.Push;

namespace Routebase.Tests.Unit.AspNetCore;

/// <summary>When a build pushes, previews or does nothing.</summary>
[Trait("Category", "Unit")]
public class PushModeResolverTests
{
    [Theory]
    // mode, CI, default branch ("yes", "no", "?" for unknown), key, changed since the last preview → action
    [InlineData("Auto", true, "yes", true, false, "Push")]
    [InlineData("Auto", true, "yes", false, true, "MissingKey")]
    [InlineData("Auto", true, "no", true, true, "Preview")]
    [InlineData("Auto", true, "no", true, false, "Skip")]
    [InlineData("Auto", true, "no", false, true, "Skip")]
    [InlineData("Auto", true, "?", true, true, "BranchUnknown")]
    [InlineData("Auto", true, "?", false, true, "BranchUnknown")]
    [InlineData("Auto", false, "?", true, true, "Preview")]
    [InlineData("Auto", false, "?", true, false, "Skip")]
    [InlineData("Auto", false, "?", false, true, "Skip")]
    [InlineData("Always", false, "?", true, false, "Push")]
    [InlineData("Always", true, "no", true, false, "Push")]
    [InlineData("Always", false, "?", false, false, "MissingKey")]
    [InlineData("always", true, "?", true, true, "Push")]
    [InlineData("Never", true, "yes", true, true, "Skip")]
    public void Resolve_ModeCiBranchKeyAndChange_GiveTheAction(string mode, bool ci, string defaultBranch, bool key, bool changed, string expected)
    {
        bool? isDefault = defaultBranch switch { "yes" => true, "no" => false, _ => null };

        // The action type is internal to the tool, so the expectation is its name.
        PushModeResolver.Resolve(mode, ci, isDefault, key, changed).ToString().Should().Be(expected);
    }

    [Theory]
    [InlineData("CI", "true", true)]
    [InlineData("CI", "True", true)]
    [InlineData("CI", "1", true)]
    [InlineData("CI", "false", false)]
    [InlineData("GITHUB_ACTIONS", "true", true)]
    [InlineData("TF_BUILD", "True", true)]
    [InlineData("GITLAB_CI", "true", true)]
    [InlineData("JENKINS_URL", "https://jenkins.example", true)]
    [InlineData("BUILDKITE", "true", true)]
    [InlineData("CIRCLECI", "true", true)]
    [InlineData("BITBUCKET_BUILD_NUMBER", "17", true)]
    [InlineData("APPVEYOR", "True", true)]
    [InlineData("TRAVIS", "true", true)]
    [InlineData("HOME", "/Users/dev", false)]
    public void IsCi_ReadsTheCommonCiVariables(string name, string value, bool expected)
    {
        PushModeResolver.IsCi(n => n == name ? value : null).Should().Be(expected);
    }

    [Theory]
    [InlineData("Auto", true)]
    [InlineData("never", true)]
    [InlineData("Sometimes", false)]
    [InlineData("", false)]
    public void IsKnownMode_AcceptsTheThreeModes(string mode, bool expected)
    {
        PushModeResolver.IsKnownMode(mode).Should().Be(expected);
    }

    [Fact]
    public void FindDocument_PicksTheDefaultOrTheNamedDocument()
    {
        string[] files = ["/obj/Shop.Api_internal.json", "/obj/Shop.Api.json", "/obj/Shop.Api.yaml", "/obj/Shop.Api_admin.json"];

        PushModeResolver.FindDocument(files, null, "Shop.Api").Should().Be("/obj/Shop.Api.json");
        PushModeResolver.FindDocument(files, "", "Shop.Api").Should().Be("/obj/Shop.Api.json");
        PushModeResolver.FindDocument(files, "internal", "Shop.Api").Should().Be("/obj/Shop.Api_internal.json");
        PushModeResolver.FindDocument(files, "missing", "Shop.Api").Should().BeNull();
        PushModeResolver.FindDocument([], null, "Shop.Api").Should().BeNull();
    }

    [Theory]
    // Measured with AddOpenApi(); AddOpenApi("admin_v2"); AddOpenApi("v2") in a project named
    // Shop_v1, where the suffix match pushed Shop_v1_admin_v2.json for the document "v2".
    [InlineData(false)]
    [InlineData(true)]
    public void FindDocument_NamedDocument_MatchesExactlyInEitherOrder(bool reversed)
    {
        string[] files = ["/obj/Shop_v1.json", "/obj/Shop_v1_admin_v2.json", "/obj/Shop_v1_v2.json"];
        if (reversed)
            Array.Reverse(files);

        PushModeResolver.FindDocument(files, "v2", "Shop_v1").Should().Be("/obj/Shop_v1_v2.json");
        PushModeResolver.FindDocument(files, "admin_v2", "Shop_v1").Should().Be("/obj/Shop_v1_admin_v2.json");
        PushModeResolver.FindDocument(files, null, "Shop_v1").Should().Be("/obj/Shop_v1.json");
    }

    [Fact]
    public void FindDocument_FilesStartWithTheProjectName_OnlyTheProjectStemCounts()
    {
        // "v1_v2" ends with "_v2", but the project's files are named after the project.
        string[] files = ["/obj/Shop.json", "/obj/Shop_v1_v2.json"];

        PushModeResolver.FindDocument(files, "v2", "Shop").Should().BeNull();
        PushModeResolver.FindDocument(files, "v1_v2", "Shop").Should().Be("/obj/Shop_v1_v2.json");
    }

    [Fact]
    public void FindDocument_OwnFileName_UsesTheStemOfTheDefaultFile()
    {
        string[] files = ["/obj/api.json", "/obj/api_admin_v2.json", "/obj/api_v2.json"];

        PushModeResolver.FindDocument(files, "v2", "Shop.Api").Should().Be("/obj/api_v2.json");
        PushModeResolver.FindDocument(files, "admin_v2", "Shop.Api").Should().Be("/obj/api_admin_v2.json");
    }

    [Fact]
    public void FindDocument_OwnFileNameWithoutDefault_TakesOnlyAUniqueSuffix()
    {
        PushModeResolver.FindDocument(["/obj/api_internal.json", "/obj/api_v2.json"], "v2", "Shop.Api").Should().Be("/obj/api_v2.json");
        PushModeResolver.FindDocument(["/obj/api_internal.json", "/obj/api_admin_v2.json", "/obj/api_x_v2.json"], "v2", "Shop.Api")
            .Should().BeNull("two files end with _v2, and the build never guesses");
    }

    // RoutebasePushOnBreaking. Nothing set is Error; a typo is not known.
    [Theory]
    [InlineData(null, "Error")]
    [InlineData("", "Error")]
    [InlineData("  ", "Error")]
    [InlineData("Error", "Error")]
    [InlineData("warning", "Warning")]
    [InlineData("ACCEPT", "Accept")]
    [InlineData(" Accept ", "Accept")]
    public void TryParseOnBreaking_KnownValueOrNothing_GivesTheHandling(string? value, string expected)
    {
        PushModeResolver.TryParseOnBreaking(value, out var onBreaking).Should().BeTrue();

        onBreaking.ToString().Should().Be(expected);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("Warn")]
    [InlineData("1")]
    [InlineData("Error, Warning")]
    [InlineData("refuse")]
    public void TryParseOnBreaking_AnythingElse_IsNotKnown(string value) =>
        PushModeResolver.TryParseOnBreaking(value, out _).Should().BeFalse();
}
