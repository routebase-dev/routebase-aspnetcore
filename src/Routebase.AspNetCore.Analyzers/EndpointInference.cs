using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Routebase.AspNetCore.Analyzers;

/// <summary>What a <c>Map*</c> call with a handler that returns untyped <c>IResult</c> declares and returns.</summary>
internal sealed class EndpointAnalysis
{
    public required IInvocationOperation Invocation { get; init; }
    public required string HttpMethod { get; init; }
    public required string? Route { get; init; }
    public required IMethodSymbol Handler { get; init; }
    /// <summary>The lambda, or the declaration of the method group's method; null without source.</summary>
    public required SyntaxNode? HandlerSyntax { get; init; }
    /// <summary>The chain already declares responses (Produces, WithMetadata, WithOpenApi, attributes).</summary>
    public required bool Declared { get; init; }
    /// <summary>The builder leaves the statement (variable, argument, return), so the chain is not known.</summary>
    public required bool Escapes { get; init; }
    /// <summary>The endpoint is left out of the OpenAPI document (ExcludeFromDescription on its chain or
    /// its group, or the attribute on the handler), so it has no operation to describe.</summary>
    public required bool Excluded { get; init; }
    public required IReadOnlyList<ReturnLeaf> Leaves { get; init; }
    /// <summary>The distinct responses, or null when not every path is known.</summary>
    public required IReadOnlyList<InferredResponse>? Responses { get; init; }

    /// <summary>Neither declared nor escaping: the endpoint's document comes out without responses.</summary>
    public bool IsUndeclared => !Declared && !Escapes;
}

internal static class EndpointInference
{
    public static readonly IReadOnlyDictionary<string, string> MapMethods = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["MapGet"] = "GET",
        ["MapPost"] = "POST",
        ["MapPut"] = "PUT",
        ["MapDelete"] = "DELETE",
        ["MapPatch"] = "PATCH",
        ["MapMethods"] = "",
        ["Map"] = "",
        ["MapFallback"] = "",
    };

    private static readonly string[] DeclaringCalls =
    [
        "Produces", "ProducesProblem", "ProducesValidationProblem", "WithMetadata", "WithOpenApi", "AddOpenApiOperationTransformer",
    ];

    private const string ExcludeCall = "ExcludeFromDescription";

    /// <summary>Null when the invocation is no <c>Map*</c> call with a <c>Delegate</c> handler that returns
    /// <c>IResult</c> (also in <c>Task&lt;&gt;</c> or <c>ValueTask&lt;&gt;</c>).</summary>
    public static EndpointAnalysis? Analyze(IInvocationOperation invocation, KnownSymbols known, Func<SyntaxTree, SemanticModel?> models, CancellationToken cancellationToken)
    {
        var target = invocation.TargetMethod;
        if (!MapMethods.TryGetValue(target.Name, out var httpMethod)
            || !SymbolEqualityComparer.Default.Equals(target.ContainingType, known.EndpointRouteBuilderExtensions))
            return null;
        var handlerArgument = invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "handler" && SymbolEqualityComparer.Default.Equals(a.Parameter.Type, known.Delegate));
        if (handlerArgument is null)
            return null;

        var created = ReturnPaths.Unwrap(handlerArgument.Value) as IDelegateCreationOperation;
        var targetOperation = created is null ? null : ReturnPaths.Unwrap(created.Target);
        IMethodSymbol? handler;
        SyntaxNode? handlerSyntax = null;
        IOperation? body = null;
        switch (targetOperation)
        {
            case IAnonymousFunctionOperation lambda:
                handler = lambda.Symbol;
                handlerSyntax = lambda.Syntax;
                body = lambda.Body;
                break;
            case IMethodReferenceOperation reference:
                handler = reference.Method;
                (handlerSyntax, body) = MethodBody(handler, models, cancellationToken);
                break;
            default:
                return null;
        }

        if (!SymbolEqualityComparer.Default.Equals(known.UnwrapTask(handler.ReturnType), known.IResult))
            return null;

        var leaves = body is null
            ? []
            : LeavesOf(body, known, models, cancellationToken, via: null, new HashSet<IMethodSymbol>(SymbolEqualityComparer.Default));

        var (declared, escapes, excluded) = Chain(invocation);
        declared |= HasResponseAttributes(handler, known);
        excluded = excluded
            || handler.GetAttributes().Any(a => KnownSymbols.IsOrDerivesFrom(a.AttributeClass, known.ExcludeFromDescriptionAttribute))
            || ReceiverExcluded(invocation, known, models, cancellationToken);

        return new EndpointAnalysis
        {
            Invocation = invocation,
            HttpMethod = httpMethod.Length > 0 ? httpMethod : Methods(invocation) ?? (target.Name == "MapFallback" ? "Fallback" : "ANY"),
            Route = invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "pattern")?.Value.ConstantValue.Value as string,
            Handler = handler,
            HandlerSyntax = handlerSyntax,
            Declared = declared,
            Escapes = escapes,
            Excluded = excluded,
            Leaves = leaves,
            Responses = ReturnPaths.Combine(leaves),
        };
    }

    private const int MaxHelperDepth = 3;

    /// <summary>The leaves of a body. A returned call of a helper method from source that returns IResult
    /// (not generic) is followed into the helper's own paths, up to <see cref="MaxHelperDepth"/> helpers
    /// deep; a helper without readable source stays one unknown leaf.</summary>
    private static List<ReturnLeaf> LeavesOf(IOperation body, KnownSymbols known, Func<SyntaxTree, SemanticModel?> models, CancellationToken cancellationToken, IMethodSymbol? via, HashSet<IMethodSymbol> visiting)
    {
        var leaves = new List<ReturnLeaf>();
        foreach (var value in ReturnPaths.Collect(body))
        {
            var response = Respond(value, known);
            if (response is null
                && value is IInvocationOperation { TargetMethod: { IsGenericMethod: false, DeclaringSyntaxReferences.Length: > 0 } helper }
                && SymbolEqualityComparer.Default.Equals(helper.ReturnType, known.IResult)
                && visiting.Count < MaxHelperDepth
                && visiting.Add(helper))
            {
                var (_, helperBody) = MethodBody(helper, models, cancellationToken);
                var helperLeaves = helperBody is null ? [] : LeavesOf(helperBody, known, models, cancellationToken, via ?? helper, visiting);
                visiting.Remove(helper);
                if (helperLeaves.Count > 0)
                {
                    leaves.AddRange(helperLeaves);
                    continue;
                }
            }
            leaves.Add(new ReturnLeaf(value, response, via));
        }
        return leaves;
    }

    private static (SyntaxNode? Syntax, IOperation? Body) MethodBody(IMethodSymbol method, Func<SyntaxTree, SemanticModel?> models, CancellationToken cancellationToken)
    {
        foreach (var reference in method.DeclaringSyntaxReferences)
        {
            var syntax = reference.GetSyntax(cancellationToken);
            if (syntax is not (MethodDeclarationSyntax or LocalFunctionStatementSyntax))
                continue;
            var operation = models(syntax.SyntaxTree)?.GetOperation(syntax, cancellationToken);
            IOperation? body = operation switch
            {
                IMethodBodyOperation m => (IOperation?)m.BlockBody ?? m.ExpressionBody,
                ILocalFunctionOperation l => l.Body,
                _ => null,
            };
            if (body is not null)
                return (syntax, body);
        }
        return (null, null);
    }

    private static string? Methods(IInvocationOperation invocation)
    {
        var methods = invocation.Arguments.FirstOrDefault(a => a.Parameter?.Name == "httpMethods");
        if (methods is null)
            return null;
        var value = ReturnPaths.Unwrap(methods.Value);
        var elements = value switch
        {
            IArrayCreationOperation { Initializer: { } init } => init.ElementValues,
            ICollectionExpressionOperation collection => collection.Elements,
            _ => default,
        };
        if (elements.IsDefaultOrEmpty)
            return null;
        var names = elements.Select(e => e.ConstantValue.Value as string).ToList();
        return names.All(n => n is not null) ? string.Join(",", names) : null;
    }

    /// <summary>Walks the fluent chain on the returned builder up to its statement.</summary>
    private static (bool Declared, bool Escapes, bool Excluded) Chain(IInvocationOperation invocation)
    {
        IOperation current = invocation;
        var declared = false;
        var excluded = false;
        while (true)
        {
            var parent = current.Parent;
            if (parent is IArgumentOperation { Parameter.Ordinal: 0 } argument
                && argument.Parent is IInvocationOperation { TargetMethod.IsExtensionMethod: true } extension)
            {
                declared |= DeclaringCalls.Contains(extension.TargetMethod.Name);
                excluded |= extension.TargetMethod.Name == ExcludeCall;
                current = extension;
                continue;
            }
            if (parent is IInvocationOperation instanceCall && instanceCall.Instance == current)
            {
                declared |= DeclaringCalls.Contains(instanceCall.TargetMethod.Name);
                excluded |= instanceCall.TargetMethod.Name == ExcludeCall;
                current = instanceCall;
                continue;
            }
            if (parent is IConversionOperation { IsImplicit: true })
            {
                current = parent;
                continue;
            }
            return (declared, parent is not IExpressionStatementOperation, excluded);
        }
    }

    private const int MaxBuilderDepth = 8;

    /// <summary>The builder the endpoint is mapped on is left out of the document: ExcludeFromDescription in the
    /// chain of its group or of a group it is nested in, or called on the local that holds the group anywhere in
    /// that local's scope. A parameter, field or property is not followed, so such an endpoint still reports.</summary>
    private static bool ReceiverExcluded(IInvocationOperation invocation, KnownSymbols known, Func<SyntaxTree, SemanticModel?> models, CancellationToken cancellationToken)
    {
        var receiver = invocation.Instance ?? invocation.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0)?.Value;
        return receiver is not null && ExcludedBuilder(receiver, known, models, cancellationToken, depth: 0);
    }

    private static bool ExcludedBuilder(IOperation value, KnownSymbols known, Func<SyntaxTree, SemanticModel?> models, CancellationToken cancellationToken, int depth)
    {
        if (depth > MaxBuilderDepth)
            return false;
        switch (ReturnPaths.Unwrap(value))
        {
            case IInvocationOperation { Type: { } type } call when KnownSymbols.Implements(type, known.EndpointConventionBuilder):
                if (call.TargetMethod.Name == ExcludeCall)
                    return true;
                var receiver = call.Instance ?? (call.TargetMethod.IsExtensionMethod ? call.Arguments.FirstOrDefault(a => a.Parameter?.Ordinal == 0)?.Value : null);
                return receiver is not null && ExcludedBuilder(receiver, known, models, cancellationToken, depth + 1);
            case ILocalReferenceOperation { Local: var local } when KnownSymbols.Implements(local.Type, known.EndpointConventionBuilder):
                return LocalExcluded(local, known, models, cancellationToken, depth);
            default:
                return false;
        }
    }

    private static bool LocalExcluded(ILocalSymbol local, KnownSymbols known, Func<SyntaxTree, SemanticModel?> models, CancellationToken cancellationToken, int depth)
    {
        foreach (var reference in local.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax(cancellationToken) is not VariableDeclaratorSyntax declarator || models(declarator.SyntaxTree) is not { } model)
                continue;
            if (declarator.Initializer?.Value is { } initializer
                && model.GetOperation(initializer, cancellationToken) is { } value
                && ExcludedBuilder(value, known, models, cancellationToken, depth + 1))
                return true;
            // Group conventions apply when the endpoints are built, so a call anywhere in the local's scope counts.
            var scope = declarator.FirstAncestorOrSelf<BlockSyntax>() ?? declarator.SyntaxTree.GetRoot(cancellationToken);
            foreach (var call in scope.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                if (call.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: ExcludeCall, Expression: IdentifierNameSyntax target }
                    && target.Identifier.ValueText == local.Name
                    && SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(target, cancellationToken).Symbol, local))
                    return true;
            }
        }
        return false;
    }

    private static bool HasResponseAttributes(IMethodSymbol handler, KnownSymbols known) =>
        handler.GetAttributes().Concat(handler.GetReturnTypeAttributes()).Any(a => a.AttributeClass is { } type
            && (KnownSymbols.Implements(type, known.ProducesResponseTypeMetadata) || KnownSymbols.Implements(type, known.ApiResponseMetadataProvider)));

    /// <summary>The status code of a <c>Results.X(value)</c> call that carries a body, whatever the value's
    /// type; null for other calls or a status code that is not a constant.</summary>
    public static int? BodyStatus(IInvocationOperation call, KnownSymbols known)
    {
        if (!SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType, known.Results))
            return null;
        return call.TargetMethod.Name switch
        {
            "Ok" => 200,
            "Json" => ReturnPaths.StatusArgument(call, 200),
            "Created" or "CreatedAtRoute" => 201,
            "Accepted" or "AcceptedAtRoute" => 202,
            "BadRequest" => 400,
            "NotFound" => 404,
            "Conflict" => 409,
            "UnprocessableEntity" => 422,
            "InternalServerError" => 500,
            _ => null,
        };
    }

    /// <summary>What one returned value responds: a <c>Results.X(...)</c> call with a known status code and a
    /// nameable value; null for anything else.</summary>
    public static InferredResponse? Respond(IOperation value, KnownSymbols known)
    {
        if (value is not IInvocationOperation call || !SymbolEqualityComparer.Default.Equals(call.TargetMethod.ContainingType, known.Results))
            return null;
        switch (call.TargetMethod.Name)
        {
            case "Ok":
                return ReturnPaths.WithValue(200, ReturnPaths.Argument(call, "value"));
            case "Json":
                return ReturnPaths.StatusArgument(call, 200) is { } jsonStatus ? ReturnPaths.WithValue(jsonStatus, ReturnPaths.Argument(call, "data")) : null;
            case "Created" or "CreatedAtRoute":
                return ReturnPaths.WithValue(201, ReturnPaths.Argument(call, "value"));
            case "Accepted" or "AcceptedAtRoute":
                return ReturnPaths.WithValue(202, ReturnPaths.Argument(call, "value"));
            case "BadRequest":
                return ReturnPaths.WithValue(400, ReturnPaths.Argument(call, "error"));
            case "NotFound":
                return ReturnPaths.WithValue(404, ReturnPaths.Argument(call, "value"));
            case "Conflict":
                return ReturnPaths.WithValue(409, ReturnPaths.Argument(call, "error"));
            case "UnprocessableEntity":
                return ReturnPaths.WithValue(422, ReturnPaths.Argument(call, "error"));
            case "InternalServerError":
                return ReturnPaths.WithValue(500, ReturnPaths.Argument(call, "error"));
            case "NoContent":
                return new InferredResponse(204, ResponseKind.NoBody, null);
            case "Unauthorized":
                return new InferredResponse(401, ResponseKind.NoBody, null);
            case "StatusCode":
                return ReturnPaths.StatusArgument(call, -1) is { } code and >= 100 ? new InferredResponse(code, ResponseKind.NoBody, null) : null;
            case "Problem" when call.TargetMethod.Parameters.All(p => p.Name != "problemDetails"):
                return ReturnPaths.StatusArgument(call, 500) is { } problemStatus ? new InferredResponse(problemStatus, ResponseKind.Problem, null) : null;
            case "ValidationProblem":
                return ReturnPaths.StatusArgument(call, 400) is { } validationStatus ? new InferredResponse(validationStatus, ResponseKind.ValidationProblem, null) : null;
            default:
                return null;
        }
    }
}
