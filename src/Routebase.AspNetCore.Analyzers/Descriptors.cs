using Microsoft.CodeAnalysis;

namespace Routebase.AspNetCore.Analyzers;

/// <summary>
/// The code-analysis diagnostics of Routebase.AspNetCore. Their own prefix RBA, apart from the
/// MSBuild codes RB1xxx and RB12xx. Info by default: a suggestion in the IDE, nothing in
/// the build log, no red build with TreatWarningsAsErrors; `dotnet_diagnostic.RBA0001.severity` in
/// .editorconfig changes it. The IDs are a contract from 1.0.0.
/// </summary>
internal static class Descriptors
{
    private const string Category = "OpenApi";
    // The portal builds the page URL from the guide's title ("Routebase for ASP.NET Core"), not
    // from its file name, so /routebase-aspnetcore/ would never exist. GuideLinkDriftTests keeps the two equal.
    internal const string HelpLink = "https://docs.routebase.dev/routebase-for-aspnet-core/#describing-responses";

    public static readonly DiagnosticDescriptor UndeclaredEndpointResponses = new(
        id: "RBA0001",
        title: "Endpoint responses are not declared",
        messageFormat: "{0} {1} returns IResult without declared responses, so its OpenAPI operation has no response body and no status codes",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "The handler returns untyped IResult, and Routebase cannot infer its responses here. Return TypedResults, or declare the responses with Produces.",
        helpLinkUri: HelpLink);

    public static readonly DiagnosticDescriptor UndeclaredActionResponses = new(
        id: "RBA0002",
        title: "Action responses are not declared",
        messageFormat: "Action '{0}' returns {1} without declared responses, so its OpenAPI operation has no response body and no status codes",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true,
        description: "The action returns IActionResult or ActionResult, which names no type. Declare the responses with [ProducesResponseType], or return ActionResult<T>.",
        helpLinkUri: HelpLink);
}
