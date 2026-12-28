using System.Text.RegularExpressions;

namespace Routebase.ApiClient;

/// <summary>
/// Text from an answer of the server, made safe for one line of a CI log. A CI runner reads a
/// command from a log line: GitHub Actions <c>::error::</c> at the start of a line, Azure Pipelines
/// <c>##vso[</c> and the first GitHub format <c>##[</c> anywhere in it. A line break inside a key, a schema
/// name or a reason from the spec would start a line of its own and could forge such a command. The same
/// rule as <c>BuildOutput.SingleLine</c> of the package, which keeps its own copy so its output
/// does not depend on this one.
/// </summary>
public static partial class LogText
{
    // Two or more '#' right before "[" or "vso[" (see BuildOutput of Routebase.AspNetCore.Tool).
    [GeneratedRegex(@"#{2,}(?=(?:vso)?\[)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LogCommandPrefix();

    /// <summary>
    /// Control characters and line separators become a space; a log command prefix keeps one '#'. Text
    /// without either comes back unchanged.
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
}
