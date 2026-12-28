using System.Text.Json;

namespace Routebase.AspNetCore.Tool.Push;

/// <summary>The branch a CI build runs on. <see cref="IsChange"/> is a pull request, merge request or tag.</summary>
internal sealed record CiBranchInfo(string? Current, bool IsChange, string? Default);

/// <summary>
/// <c>Auto</c> pushes in CI only from the default branch, so a pull request build that
/// holds the secret does not write its state into the draft. Reads the variables the nine detected CIs
/// set (checked in their docs on 2026-11-18, the last four on 2026-11-21). Where a CI does not name its default branch, <c>main</c> and
/// <c>master</c> count, and <c>RoutebasePushBranch</c> overrides any detection.
/// </summary>
internal static class CiBranch
{
    private static readonly string[] FallbackDefaults = ["main", "master"];

    public static CiBranchInfo Detect(Func<string, string?> environment, Func<string, string?> readFile)
    {
        string? Get(string name) => environment(name) is { Length: > 0 } value ? value : null;

        if (Get("GITHUB_ACTIONS") is not null)
        {
            var isPullRequest = Get("GITHUB_EVENT_NAME")?.StartsWith("pull_request", StringComparison.Ordinal) == true;
            var isBranch = Get("GITHUB_REF_TYPE") == "branch";
            return new CiBranchInfo(
                isBranch ? Get("GITHUB_REF_NAME") : null,
                isPullRequest || !isBranch,
                Get("GITHUB_EVENT_PATH") is { } path ? GitHubDefaultBranch(readFile(path)) : null);
        }

        if (Get("GITLAB_CI") is not null)
        {
            var branch = Get("CI_COMMIT_BRANCH");
            return new CiBranchInfo(branch, branch is null && (Get("CI_MERGE_REQUEST_IID") ?? Get("CI_COMMIT_TAG")) is not null, Get("CI_DEFAULT_BRANCH"));
        }

        if (Get("TF_BUILD") is not null)
        {
            var source = Get("BUILD_SOURCEBRANCH");
            var isPullRequest = string.Equals(Get("BUILD_REASON"), "PullRequest", StringComparison.OrdinalIgnoreCase);
            var branch = source?.StartsWith("refs/heads/", StringComparison.Ordinal) == true ? source["refs/heads/".Length..] : null;
            return new CiBranchInfo(isPullRequest ? null : branch, isPullRequest || (source is not null && branch is null), null);
        }

        if (Get("BUILDKITE") is not null)
        {
            var pullRequest = Get("BUILDKITE_PULL_REQUEST");
            var isChange = (pullRequest is not null && pullRequest != "false") || Get("BUILDKITE_TAG") is not null;
            return new CiBranchInfo(isChange ? null : Get("BUILDKITE_BRANCH"), isChange, Get("BUILDKITE_PIPELINE_DEFAULT_BRANCH"));
        }

        if (Get("JENKINS_URL") is not null)
        {
            if (Get("CHANGE_ID") is not null)
                return new CiBranchInfo(null, true, null);
            var branch = Get("BRANCH_NAME") ?? Get("GIT_BRANCH");
            if (branch?.StartsWith("origin/", StringComparison.Ordinal) == true)
                branch = branch["origin/".Length..];
            return new CiBranchInfo(branch, false, null);
        }

        // Four more CIs, variables checked in their docs on 2026-11-21. None of them names the
        // default branch in an environment variable, so main and master count.
        if (Get("CIRCLECI") is not null)
        {
            var isChange = (Get("CIRCLE_PULL_REQUEST") ?? Get("CIRCLE_TAG")) is not null;
            return new CiBranchInfo(isChange ? null : Get("CIRCLE_BRANCH"), isChange, null);
        }

        if (Get("BITBUCKET_BUILD_NUMBER") is not null)
        {
            var isChange = (Get("BITBUCKET_PR_ID") ?? Get("BITBUCKET_TAG")) is not null;
            return new CiBranchInfo(isChange ? null : Get("BITBUCKET_BRANCH"), isChange, null);
        }

        // AppVeyor and Travis name the base branch of a pull request in their branch variable, so the pull
        // request has to be detected first, or a pull request into main would push.
        if (Get("APPVEYOR") is not null)
        {
            var isChange = Get("APPVEYOR_PULL_REQUEST_NUMBER") is not null
                || string.Equals(Get("APPVEYOR_REPO_TAG"), "true", StringComparison.OrdinalIgnoreCase);
            return new CiBranchInfo(isChange ? null : Get("APPVEYOR_REPO_BRANCH"), isChange, null);
        }

        if (Get("TRAVIS") is not null)
        {
            var pullRequest = Get("TRAVIS_PULL_REQUEST");
            var isChange = (pullRequest is not null && pullRequest != "false") || Get("TRAVIS_TAG") is not null;
            return new CiBranchInfo(isChange ? null : Get("TRAVIS_BRANCH"), isChange, null);
        }

        return new CiBranchInfo(null, false, null);
    }

    /// <summary>
    /// True on the default branch, false on another branch, a pull request or a tag, null when the build
    /// does not say which branch it runs on.
    /// </summary>
    public static bool? IsDefault(CiBranchInfo info, string? configuredDefault)
    {
        if (info.IsChange)
            return false;
        if (info.Current is null)
            return null;
        if (!string.IsNullOrWhiteSpace(configuredDefault))
            return string.Equals(info.Current, configuredDefault.Trim(), StringComparison.Ordinal);
        if (info.Default is not null)
            return string.Equals(info.Current, info.Default, StringComparison.Ordinal);
        return FallbackDefaults.Contains(info.Current, StringComparer.Ordinal);
    }

    /// <summary><c>repository.default_branch</c> of the GitHub event payload, null when absent or unreadable.</summary>
    private static string? GitHubDefaultBranch(string? payload)
    {
        if (string.IsNullOrEmpty(payload))
            return null;
        try
        {
            using var document = JsonDocument.Parse(payload);
            return document.RootElement.TryGetProperty("repository", out var repository)
                && repository.ValueKind == JsonValueKind.Object
                && repository.TryGetProperty("default_branch", out var branch)
                && branch.ValueKind == JsonValueKind.String
                ? branch.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Reads a file, or null when it cannot be read.</summary>
    public static string? ReadFileOrNull(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
