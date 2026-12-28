using System.Reflection;

namespace Routebase.AspNetCore;

/// <summary>
/// Helpers for apps that generate their OpenAPI document at build time.
/// </summary>
public static class RoutebaseOpenApi
{
    /// <summary>
    /// True while <c>Microsoft.Extensions.ApiDescription.Server</c> runs the app to write its OpenAPI
    /// document during <c>dotnet build</c>. The build starts <c>Program.cs</c> without the app's runtime
    /// configuration, so registrations that need a connection string or a secret fail there. Skip them
    /// while this is true:
    /// <code>
    /// if (!RoutebaseOpenApi.IsGeneratingDocument)
    ///     builder.Services.AddSingleton(new BlobServiceClient(connectionString));
    /// </code>
    /// </summary>
    /// <remarks>
    /// The generation run has the entry assembly <c>GetDocument.Insider</c>; no environment variable marks
    /// it, and the environment name is <c>Production</c> (measured).
    /// </remarks>
    public static bool IsGeneratingDocument { get; } = IsGenerationEntryAssembly(Assembly.GetEntryAssembly()?.GetName().Name);

    internal static bool IsGenerationEntryAssembly(string? entryAssemblyName) =>
        string.Equals(entryAssemblyName, "GetDocument.Insider", StringComparison.Ordinal);
}
