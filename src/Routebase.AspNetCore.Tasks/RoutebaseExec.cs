using Microsoft.Build.Tasks;

namespace Routebase.AspNetCore.Tasks;

/// <summary>
/// <c>Exec</c> for the package's tool. The tool always exits 0 and reports through canonical
/// lines ("file(1,1): error RB1111: text"), which Exec logs as errors. After such a line ToolTask sets the
/// exit code to -1, and Exec then logs an error of its own, MSB3073 "The command ... exited with code -1"
/// (MSB3077 from MSBuild 18.x), so the build showed two errors where the tool reported one; under
/// -warnaserror the same happened after every RB warning. When the tool has logged an error, this task
/// fails without that second error, so the target still stops the build at the first error. A tool that
/// fails without a line of its own, for example because the runtime is missing, still gets Exec's
/// error with the exit code.
/// </summary>
public sealed class RoutebaseExec : Exec
{
    protected override bool HandleTaskExecutionErrors() =>
        !IgnoreExitCode && Log.HasLoggedErrors ? false : base.HandleTaskExecutionErrors();
}
