namespace Routebase.AspNetCore.Tool.Push;

/// <summary>A generated document that no link pushes. <see cref="Name"/> is null for the default one.</summary>
internal sealed record UnlinkedDocument(string Path, string? Name, string FileStem);

/// <summary>
/// A build with links pushes only the documents its links name, so a document that a
/// new module adds would be skipped without a word. This finds the generated JSON documents that neither a
/// <c>RoutebaseSpecLink</c> nor a <c>RoutebaseIgnoreDocument</c> covers, and the exclusions that name no
/// document. A link covers a document by the same rule as the push (<see cref="PushModeResolver.FindDocument"/>).
/// </summary>
internal static class LinkCoverage
{
    /// <param name="files">The lines of the generated-files list; only <c>.json</c> files count.</param>
    /// <param name="linkedDocuments">The <c>Document</c> of every link; null or empty is the default document.</param>
    /// <param name="ignored">Document names, or for the default document its file name without <c>.json</c>.</param>
    /// <param name="projectName">The MSBuild project name, the prefix of every generated file.</param>
    public static (IReadOnlyList<UnlinkedDocument> Unlinked, IReadOnlyList<string> UnknownIgnores) Check(
        IReadOnlyList<string> files, IEnumerable<string?> linkedDocuments, IEnumerable<string> ignored, string projectName)
    {
        var json = files.Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).ToList();
        var covered = new HashSet<string>(StringComparer.Ordinal);

        foreach (var link in linkedDocuments)
        {
            if (PushModeResolver.FindDocument(json, link, projectName) is { } file)
                covered.Add(file);
        }

        var unknown = new List<string>();
        foreach (var entry in ignored.Where(e => e.Length > 0))
        {
            var file = PushModeResolver.FindDocument(json, entry, projectName)
                ?? json.FirstOrDefault(f => string.Equals(Path.GetFileName(f), entry + ".json", StringComparison.Ordinal));
            if (file is null)
                unknown.Add(entry);
            else
                covered.Add(file);
        }

        var defaultDocument = PushModeResolver.FindDocument(json, null, projectName);
        var unlinked = json
            .Where(f => !covered.Contains(f))
            .Select(f => new UnlinkedDocument(f, f == defaultDocument ? null : NameOf(f, projectName), Path.GetFileNameWithoutExtension(f)))
            .ToList();
        return (unlinked, unknown);
    }

    /// <summary>"&lt;Project&gt;_internal.json" is the document "internal" (the naming rule of the generator).</summary>
    private static string NameOf(string file, string projectName)
    {
        var stem = Path.GetFileNameWithoutExtension(file);
        var prefix = projectName + "_";
        return stem.StartsWith(prefix, StringComparison.Ordinal) && stem.Length > prefix.Length ? stem[prefix.Length..] : stem;
    }

    /// <summary>
    /// <c>rb-openapi links</c>, once per build from the package targets. Lists arrive as
    /// <c>[a];[];[b]</c>, so the empty default document stays distinguishable from no entry. Always exits 0.
    /// </summary>
    public static int Run(string[] args, TextWriter output)
    {
        var options = PushCommand.Parse(args);
        try
        {
            Report(options, output);
        }
        catch (Exception e)
        {
            // No failure of the tool may fail the customer's build.
            var reporter = new PushReporter(options.GetValueOrDefault("project-file") ?? "Routebase", string.Empty, failOnError: false);
            output.WriteLine(reporter.Diagnostic(PushReporter.Configuration,
                $"The check for documents without a RoutebaseSpecLink failed: {e.Message}", alwaysWarning: true));
        }
        return 0;
    }

    private static void Report(Dictionary<string, string> options, TextWriter output)
    {
        var fileList = options.GetValueOrDefault("file-list") ?? string.Empty;
        var projectName = options.GetValueOrDefault("project-name") ?? string.Empty;
        var files = File.Exists(fileList) ? File.ReadAllLines(fileList).Where(l => l.Length > 0).ToList() : [];

        var (unlinked, unknown) = Check(files, ParseList(options.GetValueOrDefault("linked")),
            ParseList(options.GetValueOrDefault("ignored")).Select(e => e ?? string.Empty), projectName);

        foreach (var document in unlinked)
        {
            var reporter = new PushReporter(document.Path, string.Empty, failOnError: false);
            var what = document.Name is null ? "the default OpenAPI document" : $"the OpenAPI document '{document.Name}'";
            var link = document.Name is null
                ? "<RoutebaseSpecLink Include=\"<spec name or ID>\" />"
                : $"<RoutebaseSpecLink Include=\"<spec name or ID>\" Document=\"{document.Name}\" />";
            output.WriteLine(reporter.Diagnostic(PushReporter.UnlinkedDocument,
                $"The build writes {what}, but no RoutebaseSpecLink pushes it. Link it with {link}, or keep it out with <RoutebaseIgnoreDocument Include=\"{document.Name ?? document.FileStem}\" />.",
                alwaysWarning: true));
        }

        // One reporter for all entries, so each RB1105 on the project file gets its own column.
        var projectReporter = new PushReporter(options.GetValueOrDefault("project-file") ?? "Routebase", string.Empty, failOnError: false);
        foreach (var entry in unknown)
        {
            output.WriteLine(projectReporter.Diagnostic(PushReporter.Configuration,
                $"RoutebaseIgnoreDocument '{entry}' names no document the build wrote. Use the name of a named document, or the file name without .json for the default one.",
                alwaysWarning: true));
        }
    }

    private static IEnumerable<string?> ParseList(string? value) =>
        string.IsNullOrEmpty(value)
            ? []
            : value.Split(';').Select(e => e.Trim()).Where(e => e.StartsWith('[') && e.EndsWith(']')).Select(e => (string?)e[1..^1]);
}
