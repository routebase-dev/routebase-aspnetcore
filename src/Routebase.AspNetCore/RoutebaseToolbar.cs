namespace Routebase.AspNetCore;

/// <summary>When the API reference shows the Routebase toolbar (<see cref="RoutebaseApiReferenceOptions.Toolbar"/>).</summary>
public enum RoutebaseToolbar
{
    /// <summary>Only when the page is opened on the developer's machine (localhost, 127.0.0.1, [::1], *.localhost).</summary>
    Localhost,

    /// <summary>On every host, for example on a shared test environment.</summary>
    Always,

    /// <summary>Never.</summary>
    Never,
}
