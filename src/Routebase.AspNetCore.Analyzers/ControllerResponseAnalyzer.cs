using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Routebase.AspNetCore.Analyzers;

/// <summary>RBA0002: an [ApiController] action returns IActionResult or ActionResult and declares no
/// responses. Controllers cannot be intercepted (actions are not called when they are mapped), so there is
/// no inference for them, only this diagnostic and its fix.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ControllerResponseAnalyzer : DiagnosticAnalyzer
{
    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = [Descriptors.UndeclaredActionResponses];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(start =>
        {
            if (KnownSymbols.Create(start.Compilation) is not { ControllerBase: not null, ApiControllerAttribute: not null } known)
                return;
            start.RegisterSymbolAction(symbol =>
            {
                var method = (IMethodSymbol)symbol.Symbol;
                if (!ControllerInference.IsUndeclaredAction(method, known) || method.Locations.FirstOrDefault(l => l.IsInSource) is not { } location)
                    return;
                var returned = method.ReturnType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
                symbol.ReportDiagnostic(Diagnostic.Create(Descriptors.UndeclaredActionResponses, location, method.Name, returned));
            }, SymbolKind.Method);
        });
    }
}
