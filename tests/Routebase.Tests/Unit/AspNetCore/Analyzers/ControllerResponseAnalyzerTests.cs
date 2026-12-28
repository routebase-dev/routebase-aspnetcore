using Microsoft.CodeAnalysis.Testing;
using Routebase.AspNetCore.Analyzers;

namespace Routebase.Tests.Unit.AspNetCore.Analyzers;

/// <summary>RBA0002 reports an [ApiController] action that returns IActionResult or ActionResult
/// without declared responses.</summary>
[Trait("Category", "Unit")]
public class ControllerResponseAnalyzerTests
{
    private const string Usings = """
        using System.Threading.Tasks;
        using Microsoft.AspNetCore.Http;
        using Microsoft.AspNetCore.Mvc;

        """;

    [Fact]
    public async Task UntypedActions_Report()
    {
        await new AnalyzerTest<ControllerResponseAnalyzer>(Usings + """
            [ApiController]
            [Route("products")]
            public class ProductsController : ControllerBase
            {
                [HttpGet("{id}")]
                public IActionResult {|#0:Get|}(int id) => id > 0 ? Ok(new Product(id, "Desk")) : NotFound();

                [HttpPost]
                public async Task<ActionResult> {|#1:Create|}(Product product)
                {
                    await Task.Yield();
                    return CreatedAtAction(nameof(Get), new { id = product.Id }, product);
                }
            }

            public record Product(int Id, string Name);
            """)
        {
            ExpectedDiagnostics =
            {
                new DiagnosticResult(Descriptors.UndeclaredActionResponses).WithLocation(0).WithArguments("Get", "IActionResult"),
                new DiagnosticResult(Descriptors.UndeclaredActionResponses).WithLocation(1).WithArguments("Create", "Task<ActionResult>"),
            },
        }.RunAsync();
    }

    [Fact]
    public async Task ApiControllerOnTheAssembly_Reports()
    {
        await new AnalyzerTest<ControllerResponseAnalyzer>(Usings + """
            [assembly: ApiController]

            public class OrdersController : ControllerBase
            {
                [HttpGet]
                public IActionResult {|#0:List|}() => Ok(new[] { 1, 2 });
            }
            """)
        {
            ExpectedDiagnostics = { new DiagnosticResult(Descriptors.UndeclaredActionResponses).WithLocation(0).WithArguments("List", "IActionResult") },
        }.RunAsync();
    }

    [Theory]
    [InlineData("[ProducesResponseType<int>(200)] public IActionResult A() => Ok(1);")]
    [InlineData("[Produces(\"application/json\")] public IActionResult A() => Ok(1);")]
    [InlineData("[ApiConventionMethod(typeof(DefaultApiConventions), nameof(DefaultApiConventions.Get))] public IActionResult A(int id) => Ok(id);")]
    [InlineData("public ActionResult<int> A() => 1;")]
    [InlineData("[NonAction] public IActionResult A() => Ok(1);")]
    [InlineData("private IActionResult A() => Ok(1);")]
    public async Task DeclaredTypedOrNoAction_StaysSilent(string action)
    {
        await new AnalyzerTest<ControllerResponseAnalyzer>(Usings + $$"""
            [ApiController]
            public class AController : ControllerBase
            {
                {{action}}
            }
            """).RunAsync();
    }

    [Fact]
    public async Task HiddenFromApiExplorer_StaysSilent_UnlessANearerSettingShowsIt()
    {
        // Measured on ASP.NET Core 10.0.2 (ApiExplorer and Microsoft.AspNetCore.OpenApi agree):
        // the nearest [ApiExplorerSettings] decides, action before controller before base class, and one
        // without IgnoreApi shows the action again. [ExcludeFromDescription] does not hide a controller action.
        await new AnalyzerTest<ControllerResponseAnalyzer>(Usings + """
            [ApiController]
            public class MixedController : ControllerBase
            {
                [ApiExplorerSettings(IgnoreApi = true)]
                public IActionResult Hidden() => Ok(1);

                [Microsoft.AspNetCore.Routing.ExcludeFromDescription]
                public IActionResult {|#0:StillShown|}() => Ok(1);
            }

            [ApiController]
            [ApiExplorerSettings(IgnoreApi = true)]
            public class InternalController : ControllerBase
            {
                public IActionResult Hidden() => Ok(1);

                [ApiExplorerSettings(GroupName = "v1")]
                public IActionResult {|#1:ShownAgain|}() => Ok(1);
            }

            [ApiExplorerSettings(IgnoreApi = true)]
            public abstract class InternalBase : ControllerBase { }

            [ApiController]
            public class DerivedController : InternalBase
            {
                public IActionResult Hidden() => Ok(1);
            }

            [ApiController]
            [ApiExplorerSettings(IgnoreApi = false)]
            public class ShownDerivedController : InternalBase
            {
                public IActionResult {|#2:Shown|}() => Ok(1);
            }
            """)
        {
            ExpectedDiagnostics =
            {
                new DiagnosticResult(Descriptors.UndeclaredActionResponses).WithLocation(0).WithArguments("StillShown", "IActionResult"),
                new DiagnosticResult(Descriptors.UndeclaredActionResponses).WithLocation(1).WithArguments("ShownAgain", "IActionResult"),
                new DiagnosticResult(Descriptors.UndeclaredActionResponses).WithLocation(2).WithArguments("Shown", "IActionResult"),
            },
        }.RunAsync();
    }

    [Fact]
    public async Task ControllerWithoutApiControllerOrWithConventionType_StaysSilent()
    {
        await new AnalyzerTest<ControllerResponseAnalyzer>(Usings + """
            public class ViewsController : ControllerBase
            {
                public IActionResult Index() => Ok();
            }

            [ApiController]
            [ApiConventionType(typeof(DefaultApiConventions))]
            public class ConventionController : ControllerBase
            {
                public IActionResult Get(int id) => Ok(id);
            }

            [ApiController]
            [ProducesResponseType(StatusCodes.Status500InternalServerError)]
            public class DeclaredController : ControllerBase
            {
                public IActionResult Get(int id) => Ok(id);
            }
            """).RunAsync();
    }
}
