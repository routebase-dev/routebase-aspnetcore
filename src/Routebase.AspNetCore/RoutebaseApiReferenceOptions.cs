namespace Routebase.AspNetCore;

/// <summary>Settings of <see cref="ApiReferenceEndpointRouteBuilderExtensions.MapRoutebaseApiReference(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder, string, System.Action{RoutebaseApiReferenceOptions})"/>.</summary>
public sealed class RoutebaseApiReferenceOptions
{
    /// <summary>
    /// URL of an OpenAPI document the app serves at runtime, for example <c>/openapi/v1.json</c> or
    /// <c>/swagger/v1/swagger.json</c>. A URL starting with <c>/</c> gets the request's path base.
    /// When empty, the page shows the document written at build time.
    /// </summary>
    public string? DocumentUrl { get; set; }

    /// <summary>
    /// Name of a build-time document other than the default one, for example <c>internal</c> for a
    /// document registered with <c>AddOpenApi("internal")</c>.
    /// </summary>
    public string? DocumentName { get; set; }

    /// <summary>Title of the browser tab. When empty, the page uses the title of the document.</summary>
    public string? Title { get; set; }

    /// <summary>
    /// Whether the page lists the schemas of the document (<c>components/schemas</c>) with a page each, and links
    /// type names to them. On by default; set it to <c>false</c> to show the endpoints only.
    /// </summary>
    public bool ShowSchemas { get; set; } = true;

    /// <summary>
    /// When the page shows the Routebase toolbar, which takes the document into Routebase to rate it, mock it,
    /// publish its docs or create tests. Only on the developer's machine by default, so a published reference
    /// does not show it.
    /// </summary>
    public RoutebaseToolbar Toolbar { get; set; } = RoutebaseToolbar.Localhost;

    /// <summary>The Routebase app the toolbar opens. Change it only for a test environment of Routebase.</summary>
    public string AppUrl { get; set; } = "https://app.routebase.dev";

    /// <summary>
    /// Whether the app lets the Routebase app at <see cref="AppUrl"/> call it from the browser, so test runs started
    /// in the Routebase web app reach the app on the developer's machine. By default the app answers CORS for that
    /// one origin while it runs in Development, and never otherwise.
    /// </summary>
    public RoutebaseCors Cors { get; set; } = RoutebaseCors.Development;

    /// <summary>Opens a file of the page by its relative path; the embedded files by default. Tests replace it.</summary>
    internal Func<string, Stream?> OpenAsset { get; set; } = ApiReferenceAssets.Open;

    /// <summary>Folder of the build-time documents in the app's output (filled by the package targets).</summary>
    internal string DocumentsDirectory { get; set; } = Path.Combine(AppContext.BaseDirectory, "routebase-openapi");
}
