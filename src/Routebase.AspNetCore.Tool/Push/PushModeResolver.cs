namespace Routebase.AspNetCore.Tool.Push;

/// <summary>What one build does with one linked document.</summary>
internal enum PushAction
{
    Skip,
    Preview,
    Push,
    MissingKey,
    BranchUnknown,
}

/// <summary>
/// Decides between push, preview and nothing. <c>Auto</c> pushes in CI (only
/// from the default branch) and previews locally,
/// and a local preview runs only when the document changed since the last one, so an unchanged build
/// makes no network call. A local build without a key stays silent; a CI build without one warns.
/// </summary>
internal static class PushModeResolver
{
    // Set by GitHub Actions, GitLab, CircleCI, Travis, Bitbucket and others as CI=true; the rest set
    // a variable of their own. The variable of each CI that CiBranch reads, also where CI is set.
    private static readonly string[] CiVariables =
        ["GITHUB_ACTIONS", "TF_BUILD", "GITLAB_CI", "JENKINS_URL", "BUILDKITE", "CIRCLECI", "BITBUCKET_BUILD_NUMBER", "APPVEYOR", "TRAVIS"];

    public static bool IsKnownMode(string mode) =>
        mode.Equals("Auto", StringComparison.OrdinalIgnoreCase)
        || mode.Equals("Always", StringComparison.OrdinalIgnoreCase)
        || mode.Equals("Never", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <c>RoutebasePushOnBreaking</c>. Nothing set is <see cref="OnBreaking.Error"/>; a value
    /// that is none of the three is not known, so a typo cannot turn a red build into a quiet one.
    /// </summary>
    public static bool TryParseOnBreaking(string? value, out OnBreaking onBreaking)
    {
        onBreaking = OnBreaking.Error;
        if (string.IsNullOrWhiteSpace(value))
            return true;
        // Not Enum.TryParse: it also takes "1" and "Error, Warning".
        foreach (var known in Enum.GetValues<OnBreaking>())
        {
            if (!value.Trim().Equals(known.ToString(), StringComparison.OrdinalIgnoreCase))
                continue;
            onBreaking = known;
            return true;
        }
        return false;
    }

    public static bool IsCi(Func<string, string?> environment)
    {
        var ci = environment("CI");
        return string.Equals(ci, "true", StringComparison.OrdinalIgnoreCase)
            || ci == "1"
            || CiVariables.Any(v => !string.IsNullOrEmpty(environment(v)));
    }

    /// <param name="isDefaultBranch">
    /// Only read in CI: true on the default branch, false on another branch, a pull request
    /// or a tag, null when the build does not say. <c>Auto</c> pushes only from the default branch and
    /// previews everywhere else, as on a developer machine.
    /// </param>
    public static PushAction Resolve(string mode, bool isCi, bool? isDefaultBranch, bool hasKey, bool changedSincePreview)
    {
        if (mode.Equals("Never", StringComparison.OrdinalIgnoreCase))
            return PushAction.Skip;

        if (mode.Equals("Always", StringComparison.OrdinalIgnoreCase) || (isCi && isDefaultBranch == true))
            return hasKey ? PushAction.Push : PushAction.MissingKey;

        if (isCi && isDefaultBranch is null)
            return PushAction.BranchUnknown;

        return hasKey && changedSincePreview ? PushAction.Preview : PushAction.Skip;
    }

    /// <summary>
    /// The generated file of a document: "&lt;Project&gt;.json" for the default one (the shortest name,
    /// every named file starts with it), "&lt;Project&gt;_&lt;name&gt;.json" for a named one. Measured on
    /// Microsoft.Extensions.ApiDescription.Server 10.0.15; same rule as the API reference.
    /// A named document is matched exactly, because a suffix match took "Shop_v1_admin_v2.json"
    /// for the document "v2". Where the files start with the project name, only
    /// "&lt;projectName&gt;_&lt;name&gt;.json" counts. Otherwise (a file name of its own) the stem of the
    /// default file plus "_&lt;name&gt;.json", and only without that a suffix match that is unique. An
    /// ambiguous match is no match, never a guess.
    /// </summary>
    public static string? FindDocument(IEnumerable<string> files, string? documentName, string? projectName)
    {
        var json = files.Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).ToList();
        var shortest = json.OrderBy(f => Path.GetFileName(f).Length).ThenBy(f => f, StringComparer.Ordinal).FirstOrDefault();
        if (documentName is not { Length: > 0 } name)
            return shortest;

        string? Named(string stem) => json.FirstOrDefault(f => string.Equals(Path.GetFileName(f), $"{stem}_{name}.json", StringComparison.Ordinal));

        if (projectName is { Length: > 0 } project && json.Any(f =>
                Path.GetFileName(f) is var file
                && (string.Equals(file, project + ".json", StringComparison.Ordinal) || file.StartsWith(project + "_", StringComparison.Ordinal))))
            return Named(project);

        if (shortest is not null && Named(Path.GetFileNameWithoutExtension(shortest)) is { } exact)
            return exact;

        var suffix = json.Where(f => Path.GetFileName(f).EndsWith($"_{name}.json", StringComparison.Ordinal)).Take(2).ToList();
        return suffix.Count == 1 ? suffix[0] : null;
    }
}
