namespace Routebase.AspNetCore;

/// <summary>
/// When the app lets the Routebase app call it from the browser (<see cref="RoutebaseApiReferenceOptions.Cors"/>), so
/// test runs started in the Routebase web app can reach the app on the developer's machine.
/// </summary>
public enum RoutebaseCors
{
    /// <summary>
    /// While the app runs in the Development environment, it answers CORS for the origin of
    /// <see cref="RoutebaseApiReferenceOptions.AppUrl"/> and for no other origin.
    /// </summary>
    Development,

    /// <summary>Never. The app's own CORS setup decides alone.</summary>
    Never,
}
