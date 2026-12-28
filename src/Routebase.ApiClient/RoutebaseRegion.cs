namespace Routebase.ApiClient;

/// <summary>Home region of an API key, sent as <c>X-RB-Region</c>.</summary>
public static class RoutebaseRegion
{
    /// <summary>
    /// Accepts <c>us</c> and <c>eu</c> in any casing and returns null for everything else.
    /// <para>
    /// Ignoring rather than failing is deliberate: the value usually arrives from a CI variable,
    /// and an unexpanded <c>${ROUTEBASE_REGION}</c> must not become a header. Falling back to the
    /// EU default there is the same behaviour as not setting the variable at all.
    /// </para>
    /// </summary>
    public static string? Normalize(string? region)
    {
        var normalized = region?.Trim().ToLowerInvariant();
        return normalized is "us" or "eu" ? normalized : null;
    }
}
