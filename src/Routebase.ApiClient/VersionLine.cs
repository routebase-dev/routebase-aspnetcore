using System.Globalization;

namespace Routebase.ApiClient;

/// <summary>
/// The line of a push, a major version as <c>4</c> or <c>v4</c>, read the same way by
/// <c>routebase spec push --line</c> and the <c>Line</c> metadata of the build tool. The server's
/// version resolver reads a bare major with the same rule.
/// </summary>
public static class VersionLine
{
    public static bool TryParse(string? value, out int major)
    {
        major = 0;
        if (string.IsNullOrWhiteSpace(value)) return false;
        var text = value.Trim();
        if (text.StartsWith('v') || text.StartsWith('V')) text = text[1..];
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out major);
    }

    public static string InvalidMessage(string value) =>
        $"'{value}' is not a version line. Name the major version, such as 4 or v4.";
}
