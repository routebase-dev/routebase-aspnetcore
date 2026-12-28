using Routebase.AspNetCore.Tool.Push;

namespace Routebase.Tests.Unit.AspNetCore;

/// <summary>
/// Which CI build runs on the default branch. Only that build pushes with
/// RoutebasePush=Auto; another branch, a pull request or a tag previews, an unknown branch warns.
/// </summary>
[Trait("Category", "Unit")]
public class CiBranchTests
{
    private const string GitHubPayload = """{"ref":"refs/heads/main","repository":{"name":"shop","default_branch":"trunk"}}""";

    private static bool? IsDefault(Dictionary<string, string> variables, string? configured = null, string? payload = null) =>
        CiBranch.IsDefault(
            CiBranch.Detect(name => variables.GetValueOrDefault(name), _ => payload),
            configured);

    [Theory]
    [InlineData("push", "branch", "trunk", true)]
    [InlineData("push", "branch", "feature/x", false)]
    [InlineData("pull_request", "branch", "trunk", false)]
    [InlineData("pull_request_target", "branch", "trunk", false)]
    [InlineData("push", "tag", "v1.0.0", false)]
    public void GitHub_UsesTheDefaultBranchOfTheEventPayload(string eventName, string refType, string refName, bool expected)
    {
        var variables = new Dictionary<string, string>
        {
            ["GITHUB_ACTIONS"] = "true", ["GITHUB_EVENT_NAME"] = eventName, ["GITHUB_REF_TYPE"] = refType,
            ["GITHUB_REF_NAME"] = refName, ["GITHUB_EVENT_PATH"] = "/tmp/event.json",
        };

        IsDefault(variables, payload: GitHubPayload).Should().Be(expected);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("""{"repository":{}}""")]
    public void GitHub_WithoutAReadablePayload_FallsBackToMainAndMaster(string? payload)
    {
        var variables = new Dictionary<string, string>
        {
            ["GITHUB_ACTIONS"] = "true", ["GITHUB_EVENT_NAME"] = "push", ["GITHUB_REF_TYPE"] = "branch",
            ["GITHUB_REF_NAME"] = "main", ["GITHUB_EVENT_PATH"] = "/tmp/event.json",
        };

        IsDefault(variables, payload: payload).Should().BeTrue();
        variables["GITHUB_REF_NAME"] = "develop";
        IsDefault(variables, payload: payload).Should().BeFalse();
    }

    [Fact]
    public void GitLab_ComparesTheCommitBranchWithTheDefaultBranch()
    {
        IsDefault(new() { ["GITLAB_CI"] = "true", ["CI_COMMIT_BRANCH"] = "develop", ["CI_DEFAULT_BRANCH"] = "develop" }).Should().BeTrue();
        IsDefault(new() { ["GITLAB_CI"] = "true", ["CI_COMMIT_BRANCH"] = "main", ["CI_DEFAULT_BRANCH"] = "develop" }).Should().BeFalse();
        IsDefault(new() { ["GITLAB_CI"] = "true", ["CI_MERGE_REQUEST_IID"] = "7", ["CI_DEFAULT_BRANCH"] = "main" }).Should().BeFalse();
        IsDefault(new() { ["GITLAB_CI"] = "true", ["CI_COMMIT_TAG"] = "v1.0.0", ["CI_DEFAULT_BRANCH"] = "main" }).Should().BeFalse();
    }

    [Fact]
    public void AzureDevOps_HasNoDefaultBranchVariable_SoMainAndMasterCount()
    {
        IsDefault(new() { ["TF_BUILD"] = "True", ["BUILD_REASON"] = "IndividualCI", ["BUILD_SOURCEBRANCH"] = "refs/heads/main" }).Should().BeTrue();
        IsDefault(new() { ["TF_BUILD"] = "True", ["BUILD_REASON"] = "IndividualCI", ["BUILD_SOURCEBRANCH"] = "refs/heads/master" }).Should().BeTrue();
        IsDefault(new() { ["TF_BUILD"] = "True", ["BUILD_REASON"] = "IndividualCI", ["BUILD_SOURCEBRANCH"] = "refs/heads/feature/tools" }).Should().BeFalse();
        IsDefault(new() { ["TF_BUILD"] = "True", ["BUILD_REASON"] = "PullRequest", ["BUILD_SOURCEBRANCH"] = "refs/pull/1/merge" }).Should().BeFalse();
        IsDefault(new() { ["TF_BUILD"] = "True", ["BUILD_REASON"] = "Manual", ["BUILD_SOURCEBRANCH"] = "refs/tags/v1.0.0" }).Should().BeFalse();
    }

    [Fact]
    public void Buildkite_ComparesTheBranchWithThePipelineDefault()
    {
        IsDefault(new() { ["BUILDKITE"] = "true", ["BUILDKITE_BRANCH"] = "trunk", ["BUILDKITE_PIPELINE_DEFAULT_BRANCH"] = "trunk", ["BUILDKITE_PULL_REQUEST"] = "false" }).Should().BeTrue();
        IsDefault(new() { ["BUILDKITE"] = "true", ["BUILDKITE_BRANCH"] = "trunk", ["BUILDKITE_PIPELINE_DEFAULT_BRANCH"] = "trunk", ["BUILDKITE_PULL_REQUEST"] = "123" }).Should().BeFalse();
        IsDefault(new() { ["BUILDKITE"] = "true", ["BUILDKITE_BRANCH"] = "v1.0.0", ["BUILDKITE_TAG"] = "v1.0.0", ["BUILDKITE_PIPELINE_DEFAULT_BRANCH"] = "trunk", ["BUILDKITE_PULL_REQUEST"] = "false" }).Should().BeFalse();
    }

    [Fact]
    public void Jenkins_ReadsTheBranchAndTreatsAChangeAsNotDefault()
    {
        IsDefault(new() { ["JENKINS_URL"] = "https://ci", ["BRANCH_NAME"] = "main" }).Should().BeTrue();
        IsDefault(new() { ["JENKINS_URL"] = "https://ci", ["GIT_BRANCH"] = "origin/master" }).Should().BeTrue();
        IsDefault(new() { ["JENKINS_URL"] = "https://ci", ["BRANCH_NAME"] = "PR-4", ["CHANGE_ID"] = "4" }).Should().BeFalse();
        IsDefault(new() { ["JENKINS_URL"] = "https://ci" }).Should().BeNull();
    }

    // Four more CIs, variables from their docs (2026-11-21). None names the default branch.
    [Fact]
    public void CircleCi_ReadsTheBranchAndTreatsPullRequestAndTagAsNotDefault()
    {
        IsDefault(new() { ["CIRCLECI"] = "true", ["CIRCLE_BRANCH"] = "main" }).Should().BeTrue();
        IsDefault(new() { ["CIRCLECI"] = "true", ["CIRCLE_BRANCH"] = "feature/x" }).Should().BeFalse();
        IsDefault(new() { ["CIRCLECI"] = "true", ["CIRCLE_BRANCH"] = "main", ["CIRCLE_PULL_REQUEST"] = "https://github.com/o/r/pull/4" }).Should().BeFalse();
        IsDefault(new() { ["CIRCLECI"] = "true", ["CIRCLE_TAG"] = "v1.0.0" }).Should().BeFalse();
        IsDefault(new() { ["CIRCLECI"] = "true" }).Should().BeNull();
    }

    [Fact]
    public void BitbucketPipelines_ReadsTheBranchAndTreatsPullRequestAndTagAsNotDefault()
    {
        IsDefault(new() { ["BITBUCKET_BUILD_NUMBER"] = "12", ["BITBUCKET_BRANCH"] = "master" }).Should().BeTrue();
        IsDefault(new() { ["BITBUCKET_BUILD_NUMBER"] = "12", ["BITBUCKET_BRANCH"] = "feature/x" }).Should().BeFalse();
        IsDefault(new() { ["BITBUCKET_BUILD_NUMBER"] = "12", ["BITBUCKET_BRANCH"] = "main", ["BITBUCKET_PR_ID"] = "7", ["BITBUCKET_PR_DESTINATION_BRANCH"] = "main" }).Should().BeFalse();
        IsDefault(new() { ["BITBUCKET_BUILD_NUMBER"] = "12", ["BITBUCKET_TAG"] = "v1.0.0" }).Should().BeFalse();
    }

    [Fact]
    public void AppVeyor_PullRequestIntoMain_IsNotDefault()
    {
        // APPVEYOR_REPO_BRANCH names the base branch of a pull request, so the pull request comes first.
        IsDefault(new() { ["APPVEYOR"] = "True", ["APPVEYOR_REPO_BRANCH"] = "main", ["APPVEYOR_REPO_TAG"] = "false" }).Should().BeTrue();
        IsDefault(new() { ["APPVEYOR"] = "True", ["APPVEYOR_REPO_BRANCH"] = "develop", ["APPVEYOR_REPO_TAG"] = "false" }).Should().BeFalse();
        IsDefault(new() { ["APPVEYOR"] = "True", ["APPVEYOR_REPO_BRANCH"] = "main", ["APPVEYOR_PULL_REQUEST_NUMBER"] = "9", ["APPVEYOR_REPO_TAG"] = "false" }).Should().BeFalse();
        IsDefault(new() { ["APPVEYOR"] = "True", ["APPVEYOR_REPO_BRANCH"] = "main", ["APPVEYOR_REPO_TAG"] = "true", ["APPVEYOR_REPO_TAG_NAME"] = "v1.0.0" }).Should().BeFalse();
    }

    [Fact]
    public void Travis_PullRequestIntoMain_IsNotDefault()
    {
        // TRAVIS_BRANCH names the target of a pull request and the tag of a tag build.
        IsDefault(new() { ["TRAVIS"] = "true", ["TRAVIS_BRANCH"] = "main", ["TRAVIS_PULL_REQUEST"] = "false" }).Should().BeTrue();
        IsDefault(new() { ["TRAVIS"] = "true", ["TRAVIS_BRANCH"] = "develop", ["TRAVIS_PULL_REQUEST"] = "false" }).Should().BeFalse();
        IsDefault(new() { ["TRAVIS"] = "true", ["TRAVIS_BRANCH"] = "main", ["TRAVIS_PULL_REQUEST"] = "12" }).Should().BeFalse();
        IsDefault(new() { ["TRAVIS"] = "true", ["TRAVIS_BRANCH"] = "v1.0.0", ["TRAVIS_TAG"] = "v1.0.0", ["TRAVIS_PULL_REQUEST"] = "false" }).Should().BeFalse();
    }

    [Fact]
    public void ConfiguredBranch_WinsOverTheDetectedDefault()
    {
        var gitLab = new Dictionary<string, string> { ["GITLAB_CI"] = "true", ["CI_COMMIT_BRANCH"] = "release", ["CI_DEFAULT_BRANCH"] = "main" };

        IsDefault(gitLab, configured: "release").Should().BeTrue();
        IsDefault(gitLab, configured: " release ").Should().BeTrue();
        IsDefault(new() { ["TF_BUILD"] = "True", ["BUILD_SOURCEBRANCH"] = "refs/heads/main" }, configured: "release").Should().BeFalse();
    }

    [Fact]
    public void PlainCi_WithoutBranchVariables_IsUnknown()
    {
        IsDefault(new() { ["CI"] = "true" }).Should().BeNull();
        IsDefault(new() { ["CI"] = "true" }, configured: "main").Should().BeNull();
    }
}
