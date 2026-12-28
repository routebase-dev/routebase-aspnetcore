using System.Linq;
using Microsoft.CodeAnalysis;

namespace Routebase.AspNetCore.Analyzers;

/// <summary>The ASP.NET Core types the inference needs, resolved once per compilation.</summary>
internal sealed class KnownSymbols
{
    private KnownSymbols(Compilation compilation, INamedTypeSymbol routeExtensions, INamedTypeSymbol result, INamedTypeSymbol results, INamedTypeSymbol @delegate)
    {
        Compilation = compilation;
        EndpointRouteBuilderExtensions = routeExtensions;
        IResult = result;
        Results = results;
        Delegate = @delegate;
        TypedResults = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Http.TypedResults");
        Task1 = compilation.GetTypeByMetadataName("System.Threading.Tasks.Task`1");
        ValueTask1 = compilation.GetTypeByMetadataName("System.Threading.Tasks.ValueTask`1");
        ProducesResponseTypeMetadata = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Http.Metadata.IProducesResponseTypeMetadata");
        ApiResponseMetadataProvider = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ApiExplorer.IApiResponseMetadataProvider");
        ApiDefaultResponseMetadataProvider = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ApiExplorer.IApiDefaultResponseMetadataProvider");
        ApiDescriptionVisibilityProvider = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ApiExplorer.IApiDescriptionVisibilityProvider");
        ControllerBase = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ControllerBase");
        ApiControllerAttribute = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ApiControllerAttribute");
        NonActionAttribute = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.NonActionAttribute");
        ApiConventionMethodAttribute = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ApiConventionMethodAttribute");
        ApiConventionTypeAttribute = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ApiConventionTypeAttribute");
        IActionResult = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.IActionResult");
        ActionResult = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Mvc.ActionResult");
        ExcludeFromDescriptionAttribute = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Routing.ExcludeFromDescriptionAttribute");
        EndpointConventionBuilder = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Builder.IEndpointConventionBuilder");
    }

    public Compilation Compilation { get; }
    public INamedTypeSymbol EndpointRouteBuilderExtensions { get; }
    public INamedTypeSymbol IResult { get; }
    public INamedTypeSymbol Results { get; }
    public INamedTypeSymbol Delegate { get; }
    public INamedTypeSymbol? TypedResults { get; }
    public INamedTypeSymbol? Task1 { get; }
    public INamedTypeSymbol? ValueTask1 { get; }
    public INamedTypeSymbol? ProducesResponseTypeMetadata { get; }
    public INamedTypeSymbol? ApiResponseMetadataProvider { get; }
    public INamedTypeSymbol? ApiDefaultResponseMetadataProvider { get; }
    public INamedTypeSymbol? ApiDescriptionVisibilityProvider { get; }
    public INamedTypeSymbol? ControllerBase { get; }
    public INamedTypeSymbol? ApiControllerAttribute { get; }
    public INamedTypeSymbol? NonActionAttribute { get; }
    public INamedTypeSymbol? ApiConventionMethodAttribute { get; }
    public INamedTypeSymbol? ApiConventionTypeAttribute { get; }
    public INamedTypeSymbol? IActionResult { get; }
    public INamedTypeSymbol? ActionResult { get; }
    public INamedTypeSymbol? ExcludeFromDescriptionAttribute { get; }
    public INamedTypeSymbol? EndpointConventionBuilder { get; }

    /// <summary>Null when the compilation is not an ASP.NET Core app, so nothing is registered.</summary>
    public static KnownSymbols? Create(Compilation compilation)
    {
        var routeExtensions = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Builder.EndpointRouteBuilderExtensions");
        var result = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Http.IResult");
        var results = compilation.GetTypeByMetadataName("Microsoft.AspNetCore.Http.Results");
        var @delegate = compilation.GetTypeByMetadataName("System.Delegate");
        return routeExtensions is null || result is null || results is null || @delegate is null
            ? null
            : new KnownSymbols(compilation, routeExtensions, result, results, @delegate);
    }

    /// <summary><c>Task&lt;T&gt;</c> and <c>ValueTask&lt;T&gt;</c> give <c>T</c>, anything else itself.</summary>
    public ITypeSymbol UnwrapTask(ITypeSymbol type) =>
        type is INamedTypeSymbol { IsGenericType: true, TypeArguments.Length: 1 } named
        && (SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, Task1) || SymbolEqualityComparer.Default.Equals(named.OriginalDefinition, ValueTask1))
            ? named.TypeArguments[0]
            : type;

    public static bool Implements(ITypeSymbol type, INamedTypeSymbol? @interface) =>
        @interface is not null && (SymbolEqualityComparer.Default.Equals(type, @interface) || type.AllInterfaces.Contains(@interface, SymbolEqualityComparer.Default));

    public static bool IsOrDerivesFrom(ITypeSymbol? type, INamedTypeSymbol? baseType)
    {
        for (var current = type; current is not null && baseType is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current.OriginalDefinition, baseType))
                return true;
        }
        return false;
    }
}
