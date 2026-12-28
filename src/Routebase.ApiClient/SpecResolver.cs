namespace Routebase.ApiClient;

/// <summary>
/// Resolves the <c>promote</c> arguments, which take a spec and a version either by name
/// ("orders", "1.0.0") or by id. A pipeline script should not have to carry GUIDs around.
/// </summary>
public static class SpecResolver
{
    /// <summary>
    /// True when the input parses as a GUID — no API lookup needed.
    /// </summary>
    public static bool TryParseId(string input, out Guid id) => Guid.TryParse(input, out id);

    /// <summary>
    /// Resolves a spec name against the project's specs, case-insensitively.
    /// Returns null when nothing matches.
    /// </summary>
    public static Guid? ResolveSpecByName(string name, IReadOnlyList<CliSpecDto> specs)
    {
        return specs
            .FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
            ?.Id;
    }

    /// <summary>
    /// Resolves a version number ("1.0.0") against the spec's versions, case-insensitively.
    /// Returns null when nothing matches.
    /// </summary>
    public static Guid? ResolveVersionByNumber(string versionNumber, IReadOnlyList<CliSpecVersionDto> versions)
    {
        return versions
            .FirstOrDefault(v => string.Equals(v.VersionNumber, versionNumber, StringComparison.OrdinalIgnoreCase))
            ?.Id;
    }

    public static string BuildSpecNotFoundMessage(string name, IReadOnlyList<CliSpecDto> specs)
    {
        var available = specs.Count > 0
            ? string.Join(", ", specs.Select(s => $"'{s.Name}'"))
            : "(none)";
        return $"Error: spec '{name}' not found, available: {available}";
    }

    public static string BuildVersionNotFoundMessage(
        string versionNumber, IReadOnlyList<CliSpecVersionDto> versions)
    {
        var available = versions.Count > 0
            ? string.Join(", ", versions.Select(v => $"'{v.VersionNumber}'"))
            : "(none)";
        return $"Error: version '{versionNumber}' not found, available: {available}";
    }
}
