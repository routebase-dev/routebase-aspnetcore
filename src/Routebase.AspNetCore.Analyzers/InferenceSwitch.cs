using System;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Routebase.AspNetCore.Analyzers;

/// <summary>
/// Whether the response inference runs for a syntax tree. One source of truth for the generator and for
/// RBA0001: the package targets add <see cref="Namespace"/> to <c>InterceptorsNamespaces</c> unless
/// <c>RoutebaseInferResponses</c> is false, and Microsoft's Request Delegate Generator adds its own
/// namespace when it runs (PublishAot, trimming, EnableRequestDelegateGenerator). Two interceptors on one
/// call are a compile error, so the inference stays off where the RDG runs.
/// </summary>
internal static class InferenceSwitch
{
    public const string Namespace = "Routebase.AspNetCore.Generated";
    private const string RequestDelegateGeneratorNamespace = "Microsoft.AspNetCore.Http.Generated";

    public static bool IsOn(ParseOptions options)
    {
        if (options is not CSharpParseOptions { LanguageVersion: >= LanguageVersion.CSharp12 } csharp)
            return false;
        var namespaces = csharp.Features
            .Where(f => f.Key is "InterceptorsNamespaces" or "InterceptorsPreviewNamespaces")
            .SelectMany(f => f.Value.Split(';'))
            .Select(n => n.Trim())
            .ToList();
        return namespaces.Contains(Namespace) && !namespaces.Contains(RequestDelegateGeneratorNamespace);
    }
}
