using System.Text.Json;

namespace Routebase.AspNetCore.Tool;

/// <summary>
/// A handler that returns untyped <c>IResult</c>
/// (<c>Results.Json(...)</c>) gives Microsoft's generator no type, so the document lists a bare
/// <c>200</c> without a body. The API reference then shows empty responses and the rating marks them, and
/// both look like a fault of Routebase. One warning per document names how many operations are affected
/// and how to fix it. It reads only the document the build just wrote and sends nothing anywhere.
///
/// Only GET operations count. The document reads the same for
/// <c>TypedResults.Ok()</c>, a handler without a return value and untyped <c>IResult</c>, and for POST, PUT,
/// PATCH and DELETE a success without a body is common and correct. Counting them blamed handlers that
/// were fine, on every build. A GET that succeeds normally returns a body, so there the hint holds; the
/// text still says "most likely", because the document cannot prove it.
/// </summary>
internal static class ResponseCoverage
{
    public const string Code = "RB1003";
    private const int Examples = 3;

    /// <summary>The warning line, or null when every GET operation describes a response body.</summary>
    public static string? Check(string json, string documentPath)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("paths", out var paths) || paths.ValueKind != JsonValueKind.Object)
            return null;

        var total = 0;
        var missing = new List<string>();
        foreach (var path in paths.EnumerateObject())
        {
            if (path.Value.ValueKind != JsonValueKind.Object) continue;
            foreach (var operation in path.Value.EnumerateObject())
            {
                if (!operation.Name.Equals("get", StringComparison.OrdinalIgnoreCase) || operation.Value.ValueKind != JsonValueKind.Object)
                    continue;
                total++;
                if (LacksBody(operation.Value))
                    missing.Add($"GET {path.Name}");
            }
        }

        if (missing.Count == 0)
            return null;

        var examples = string.Join(", ", missing.Take(Examples)) + (missing.Count > Examples ? $" and {missing.Count - Examples} more" : "");
        return $"{documentPath}(1,1): warning {Code}: {missing.Count} of {total} GET operations describe no response body, for example {examples}. " +
               "A GET that succeeds normally returns one, so the handler most likely returns IResult without a declared type. " +
               "Return TypedResults or declare Produces<T>() " +
               "(see \"Describing responses\" in the Routebase.AspNetCore README). Set RoutebaseResponseHint to false to hide this.";
    }

    /// <summary>
    /// True when no response of the operation has content, although one of them is a success that
    /// normally carries a body. 204, 205 and 304 are body-less by definition and do not count.
    /// </summary>
    private static bool LacksBody(JsonElement operation)
    {
        if (!operation.TryGetProperty("responses", out var responses) || responses.ValueKind != JsonValueKind.Object)
            return false;

        var expectsBody = false;
        foreach (var response in responses.EnumerateObject())
        {
            if (response.Value.ValueKind == JsonValueKind.Object
                && response.Value.TryGetProperty("content", out var content)
                && content.ValueKind == JsonValueKind.Object
                && content.EnumerateObject().Any())
                return false;
            if (response.Name is "204" or "205" or "304") continue;
            if (response.Name.StartsWith('2') || response.Name.Equals("default", StringComparison.OrdinalIgnoreCase))
                expectsBody = true;
        }
        return expectsBody;
    }
}
