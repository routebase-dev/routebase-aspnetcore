using System.Text.RegularExpressions;

namespace Routebase.AspNetCore.Tool;

/// <summary>
/// The package targets run this tool through Exec, and Exec reads every output line shaped like
/// "[origin:] [subcategory] error|warning [code]: text" as a diagnostic, also Clang's
/// "file:1:2: error: text". A spec named "Client Error Reporting" turned the line
/// "pushed to 'Client Error Reporting': 1 added" into a build error after a good push (measured against
/// MSBuild of SDK 10.0.102). So a line that is meant as a message goes through <see cref="Message"/>.
/// </summary>
internal static partial class BuildOutput
{
    // Wider than both MSBuild patterns (CanonicalError): the category after the line start, a colon or a
    // space, then at most one code, then the colon that completes the shape.
    [GeneratedRegex(@"(?:^\s*|[: ])(?:error|warning)(?:\s+[^: ]*)?\s*:", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DiagnosticShape();

    // Two or more '#' right before "[" or "vso[". Azure Pipelines ("##vso[") and the first
    // command format of GitHub Actions ("##[") find their prefix anywhere in a line (IndexOf in
    // Command.TryParse of microsoft/azure-pipelines-agent and in ActionCommand.TryParse of actions/runner,
    // both read 2026-11-24). The "::" format of GitHub Actions only counts at the start of a line, where
    // this tool writes its own text.
    [GeneratedRegex(@"#{2,}(?=(?:vso)?\[)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LogCommandPrefix();

    /// <summary>
    /// Text that stays one line and starts no log command, whatever a name from the spec or an
    /// answer of the server contains. Exec reads the tool's output line by line, so a line break inside a
    /// schema name or an enum value started a second line, and "x\nfile(1,1): error RB9: y" was a real
    /// build error. Control characters and line separators become a space; a log command prefix keeps one
    /// '#'. Text without either comes back unchanged.
    /// </summary>
    public static string SingleLine(string text)
    {
        var line = text.Any(IsLineBreaking)
            ? string.Create(text.Length, text, static (span, source) =>
            {
                for (var i = 0; i < source.Length; i++)
                    span[i] = IsLineBreaking(source[i]) ? ' ' : source[i];
            })
            : text;
        return line.Contains("##", StringComparison.Ordinal) ? LogCommandPrefix().Replace(line, "#") : line;
    }

    private static bool IsLineBreaking(char c) => char.IsControl(c) || c is '\u2028' or '\u2029';

    /// <summary>
    /// A line in the canonical format Exec turns into a warning or an error. Origin and text go
    /// through <see cref="SingleLine"/>, so nothing in them can end the line and start another diagnostic.
    /// <para>
    /// The position is always line 1, the document as a whole. The Problems panel of VS Code keeps
    /// one entry per file, code, severity and position, without the text (the marker key of its problem
    /// matcher), so ten RB1202 lines at (1,1) showed as one. A reporter that writes several lines of one
    /// code to one file numbers them through <paramref name="column"/>.
    /// </para>
    /// </summary>
    public static string Diagnostic(string origin, string severity, string code, string text, int column = 1) =>
        $"{SingleLine(origin)}(1,{column}): {severity} {code}: {SingleLine(text)}";

    /// <summary>
    /// The line as a build message. Every colon that would complete a diagnostic shape becomes a semicolon;
    /// a line without such a shape comes back unchanged. The line goes through
    /// <see cref="SingleLine"/> first.
    /// </summary>
    public static string Message(string line)
    {
        line = SingleLine(line);
        // One replaced colon can complete the shape with the next one ("error :a:"), so until none is left.
        while (DiagnosticShape().Match(line) is { Success: true } match)
        {
            var colon = match.Index + match.Length - 1;
            line = string.Concat(line.AsSpan(0, colon), ";", line.AsSpan(colon + 1));
        }
        return line;
    }
}
