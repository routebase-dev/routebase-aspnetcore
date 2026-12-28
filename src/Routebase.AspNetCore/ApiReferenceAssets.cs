namespace Routebase.AspNetCore;

/// <summary>
/// The files of the API reference page, embedded under <c>rbui/</c> when the package is packed:
/// <c>index.html</c> as is, every other file gzip-compressed as <c>&lt;path&gt;.gz</c>.
/// </summary>
internal static class ApiReferenceAssets
{
    private const string Prefix = "rbui/";

    public static Stream? Open(string relativePath) =>
        typeof(ApiReferenceAssets).Assembly.GetManifestResourceStream(Prefix + relativePath);
}
