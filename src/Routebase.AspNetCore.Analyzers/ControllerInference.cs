using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Routebase.AspNetCore.Analyzers;

/// <summary>What a controller action that returns IActionResult or ActionResult returns.</summary>
internal static class ControllerInference
{
    /// <summary>Whether the method is an action of an [ApiController] that returns IActionResult or
    /// ActionResult (also in Task or ValueTask) and declares no responses.</summary>
    public static bool IsUndeclaredAction(IMethodSymbol method, KnownSymbols known)
    {
        if (known.ControllerBase is null || known.ApiControllerAttribute is null
            || method is not { MethodKind: MethodKind.Ordinary, DeclaredAccessibility: Accessibility.Public, IsStatic: false, IsGenericMethod: false }
            || !KnownSymbols.IsOrDerivesFrom(method.ContainingType, known.ControllerBase))
            return false;
        var returned = known.UnwrapTask(method.ReturnType);
        if (!SymbolEqualityComparer.Default.Equals(returned, known.IActionResult) && !SymbolEqualityComparer.Default.Equals(returned, known.ActionResult))
            return false;
        if (Has(method.GetAttributes(), known.NonActionAttribute) || !IsApiController(method.ContainingType, known) || IgnoresApi(method, known))
            return false;
        if (Declares(method.GetAttributes(), known) || Has(method.GetAttributes(), known.ApiConventionMethodAttribute))
            return false;
        for (var type = method.ContainingType; type is not null; type = type.BaseType)
        {
            if (Declares(type.GetAttributes(), known) || Has(type.GetAttributes(), known.ApiConventionTypeAttribute))
                return false;
        }
        return !Has(method.ContainingAssembly.GetAttributes(), known.ApiConventionTypeAttribute);
    }

    private static bool IsApiController(INamedTypeSymbol type, KnownSymbols known)
    {
        for (var current = type; current is not null; current = current.BaseType)
        {
            if (Has(current.GetAttributes(), known.ApiControllerAttribute))
                return true;
        }
        return Has(type.ContainingAssembly.GetAttributes(), known.ApiControllerAttribute);
    }

    /// <summary>MVC's ApiExplorer leaves the action out of the document. The nearest
    /// <c>[ApiExplorerSettings]</c> decides, on the action before the controller before its base classes, and
    /// one without <c>IgnoreApi</c> shows the action again. <c>[ExcludeFromDescription]</c> does not hide a
    /// controller action. Measured on ASP.NET Core 10.0.2 on 2026-12-27.</summary>
    private static bool IgnoresApi(IMethodSymbol method, KnownSymbols known)
    {
        if (IgnoreApi(method.GetAttributes(), known) is { } onAction)
            return onAction;
        for (var type = method.ContainingType; type is not null; type = type.BaseType)
        {
            if (IgnoreApi(type.GetAttributes(), known) is { } onType)
                return onType;
        }
        return false;
    }

    /// <summary>Null without a visibility attribute. A custom one whose value cannot be read counts as visible.</summary>
    private static bool? IgnoreApi(IEnumerable<AttributeData> attributes, KnownSymbols known) =>
        attributes.FirstOrDefault(a => a.AttributeClass is { } type && KnownSymbols.Implements(type, known.ApiDescriptionVisibilityProvider)) is { } visibility
            ? visibility.NamedArguments.Any(n => n is { Key: "IgnoreApi", Value.Value: true })
            : null;

    private static bool Has(IEnumerable<AttributeData> attributes, INamedTypeSymbol? attribute) =>
        attribute is not null && attributes.Any(a => KnownSymbols.IsOrDerivesFrom(a.AttributeClass, attribute));

    private static bool Declares(IEnumerable<AttributeData> attributes, KnownSymbols known) =>
        attributes.Any(a => a.AttributeClass is { } type
            && (KnownSymbols.Implements(type, known.ApiResponseMetadataProvider) || KnownSymbols.Implements(type, known.ApiDefaultResponseMetadataProvider)));

    /// <summary>The returned values of the action's body with what each responds.</summary>
    public static IReadOnlyList<ReturnLeaf> Leaves(IMethodSymbol method, KnownSymbols known, SemanticModel model, CancellationToken cancellationToken)
    {
        foreach (var reference in method.DeclaringSyntaxReferences)
        {
            var operation = model.GetOperation(reference.GetSyntax(cancellationToken), cancellationToken);
            IOperation? body = operation is IMethodBodyOperation m ? (IOperation?)m.BlockBody ?? m.ExpressionBody : null;
            if (body is not null)
                return ReturnPaths.Collect(body).Select(v => new ReturnLeaf(v, Respond(v, known))).ToList();
        }
        return [];
    }

    /// <summary>What one returned value responds: a call of a ControllerBase result helper with a known
    /// status code and a nameable value; null for anything else.</summary>
    public static InferredResponse? Respond(IOperation value, KnownSymbols known)
    {
        if (value is not IInvocationOperation call || !SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType, known.ControllerBase))
            return null;
        switch (call.TargetMethod.Name)
        {
            case "Ok":
                return ReturnPaths.WithValue(200, ReturnPaths.Argument(call, "value"));
            case "Created" or "CreatedAtAction" or "CreatedAtRoute":
                return ReturnPaths.WithValue(201, ReturnPaths.Argument(call, "value"));
            case "Accepted" or "AcceptedAtAction" or "AcceptedAtRoute":
                return ReturnPaths.WithValue(202, ReturnPaths.Argument(call, "value"));
            case "NoContent":
                return new InferredResponse(204, ResponseKind.NoBody, null);
            case "BadRequest" when call.TargetMethod.Parameters.All(p => p.Name != "modelState"):
                return ReturnPaths.WithValue(400, ReturnPaths.Argument(call, "error"));
            case "Unauthorized":
                return ReturnPaths.WithValue(401, ReturnPaths.Argument(call, "value"));
            case "NotFound":
                return ReturnPaths.WithValue(404, ReturnPaths.Argument(call, "value"));
            case "Conflict":
                return ReturnPaths.WithValue(409, ReturnPaths.Argument(call, "error"));
            case "UnprocessableEntity" when call.TargetMethod.Parameters.All(p => p.Name != "modelState"):
                return ReturnPaths.WithValue(422, ReturnPaths.Argument(call, "error"));
            case "StatusCode":
                return ReturnPaths.StatusArgument(call, -1) is { } code and >= 100 ? ReturnPaths.WithValue(code, ReturnPaths.Argument(call, "value")) : null;
            case "Problem":
                return ReturnPaths.StatusArgument(call, 500) is { } problemStatus ? new InferredResponse(problemStatus, ResponseKind.Problem, null) : null;
            case "ValidationProblem":
                return ReturnPaths.StatusArgument(call, 400) is { } validationStatus ? new InferredResponse(validationStatus, ResponseKind.ValidationProblem, null) : null;
            default:
                return null;
        }
    }
}
