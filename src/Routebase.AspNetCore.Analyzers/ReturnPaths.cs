using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace Routebase.AspNetCore.Analyzers;

internal enum ResponseKind
{
    /// <summary>A status code with a JSON body of <see cref="InferredResponse.Type"/>.</summary>
    Body,
    /// <summary>A status code without a body.</summary>
    NoBody,
    /// <summary>A problem details body (<c>Results.Problem</c>).</summary>
    Problem,
    /// <summary>A validation problem details body (<c>Results.ValidationProblem</c>).</summary>
    ValidationProblem,
}

/// <summary>One response a handler can return.</summary>
internal sealed record InferredResponse(int Status, ResponseKind Kind, ITypeSymbol? Type)
{
    public bool Equals(InferredResponse? other) =>
        other is not null && Status == other.Status && Kind == other.Kind && SymbolEqualityComparer.Default.Equals(Type, other.Type);

    public override int GetHashCode() => (Status * 31) + (int)Kind;
}

/// <summary>A returned expression after <c>?:</c> and switch arms are split, with what it responds, if
/// known. <paramref name="Via"/> is the helper method the expression was found in, when the handler returned
/// a call of a helper that itself returns IResult (such as <c>Auth.Unauthorized()</c>).</summary>
internal sealed record ReturnLeaf(IOperation Value, InferredResponse? Response, IMethodSymbol? Via = null);

/// <summary>Collects the values a handler body can return and maps them to responses.</summary>
internal static class ReturnPaths
{
    /// <summary>Every returned value of the body, with <c>?:</c> and switch-expression arms split; nested
    /// lambdas and local functions are skipped, because their returns are not the handler's.</summary>
    public static List<IOperation> Collect(IOperation body)
    {
        var values = new List<IOperation>();
        Walk(body, values);
        return values;
    }

    private static void Walk(IOperation operation, List<IOperation> values)
    {
        foreach (var child in operation.ChildOperations)
        {
            switch (child)
            {
                case IAnonymousFunctionOperation or ILocalFunctionOperation:
                    continue;
                case IReturnOperation { ReturnedValue: { } value }:
                    Split(value, values);
                    continue;
                default:
                    Walk(child, values);
                    continue;
            }
        }
    }

    private static void Split(IOperation value, List<IOperation> values)
    {
        value = Unwrap(value);
        switch (value)
        {
            case IConditionalOperation { WhenFalse: { } whenFalse } conditional:
                Split(conditional.WhenTrue, values);
                Split(whenFalse, values);
                break;
            case ISwitchExpressionOperation @switch:
                foreach (var arm in @switch.Arms)
                    Split(arm.Value, values);
                break;
            case IThrowOperation:
                break;
            default:
                values.Add(value);
                break;
        }
    }

    public static IOperation Unwrap(IOperation operation)
    {
        while (operation is IConversionOperation conversion)
            operation = conversion.Operand;
        return operation;
    }

    /// <summary>The distinct responses of the leaves, or null when one leaf is unknown or two leaves give
    /// the same status code different bodies (OpenAPI has one schema per status code).</summary>
    public static IReadOnlyList<InferredResponse>? Combine(IReadOnlyList<ReturnLeaf> leaves)
    {
        if (leaves.Count == 0 || leaves.Any(l => l.Response is null))
            return null;
        var distinct = new List<InferredResponse>();
        foreach (var response in leaves.Select(l => l.Response!))
        {
            var same = distinct.FirstOrDefault(r => r.Status == response.Status);
            if (same is null)
                distinct.Add(response);
            else if (!same.Equals(response))
                return null;
        }
        return distinct;
    }

    /// <summary>The value of the argument bound to one of <paramref name="names"/>: null when none was
    /// passed (or a default value), else the unwrapped operation.</summary>
    public static IOperation? Argument(IInvocationOperation invocation, params string[] names)
    {
        foreach (var argument in invocation.Arguments)
        {
            if (argument.Parameter is { } parameter && names.Contains(parameter.Name))
                return argument.ArgumentKind == ArgumentKind.DefaultValue ? null : Unwrap(argument.Value);
        }
        return null;
    }

    /// <summary>The constant status code passed as <c>statusCode</c>, the default when none was passed or
    /// it is null, and null when it is not a constant.</summary>
    public static int? StatusArgument(IInvocationOperation invocation, int @default)
    {
        foreach (var argument in invocation.Arguments)
        {
            if (argument.Parameter?.Name != "statusCode")
                continue;
            if (argument.ArgumentKind == ArgumentKind.DefaultValue)
                return @default;
            var constant = Unwrap(argument.Value).ConstantValue;
            if (!constant.HasValue)
                return null;
            return constant.Value is int status ? status : @default;
        }
        return @default;
    }

    /// <summary>A response with the static type of <paramref name="value"/> as body, without a body when no
    /// value was passed, and null when the type cannot be named in generated code.</summary>
    public static InferredResponse? WithValue(int status, IOperation? value)
    {
        if (value is null || value.ConstantValue is { HasValue: true, Value: null })
            return new InferredResponse(status, ResponseKind.NoBody, null);
        return IsNameable(value.Type) ? new InferredResponse(status, ResponseKind.Body, value.Type!.WithNullableAnnotation(NullableAnnotation.None)) : null;
    }

    /// <summary>Whether generated code in the same assembly can write the type: not object, dynamic,
    /// anonymous, a type parameter, an error, nested private or protected, or a <c>file</c> type (or nested in
    /// one), which only its own file can name (CS0400 in the generated file). A type nested in a
    /// generic type carries that type's arguments, so <c>Page&lt;T&gt;.Item</c> inside a generic method is
    /// as little nameable as <c>T</c> itself (CS0246 in the generated file).</summary>
    public static bool IsNameable(ITypeSymbol? type)
    {
        switch (type)
        {
            case null or IErrorTypeSymbol or ITypeParameterSymbol or IDynamicTypeSymbol or IPointerTypeSymbol or IFunctionPointerTypeSymbol:
                return false;
            case { SpecialType: SpecialType.System_Object }:
                return false;
            case IArrayTypeSymbol array:
                return IsNameable(array.ElementType);
            case INamedTypeSymbol named:
                if (named.IsAnonymousType || named.IsTupleType && named.TupleElements.Any(e => !IsNameable(e.Type)))
                    return false;
                for (var current = named; current is not null; current = current.ContainingType)
                {
                    if (current.IsFileLocal
                        || current.DeclaredAccessibility is Accessibility.Private or Accessibility.Protected or Accessibility.ProtectedAndInternal
                        || !current.TypeArguments.All(IsNameable))
                        return false;
                }
                return true;
            default:
                return false;
        }
    }
}
