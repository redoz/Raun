# Running tests

[Start here](../../README.md) · [Writing scenarios](scenario-authoring.md) · [Resources](resources.md)

## Install and run

Use .NET SDK 10.0.400 or later. Create a console project and add Raun:

```bash
dotnet new console -n MyScenarios
cd MyScenarios
dotnet add package Raun.Mtp --prerelease
dotnet add package xunit.v3.assert
```

Delete the template's `Program.cs`; Raun generates the entry point. Add your scenario and step classes.
Keep scenarios in the executable project. Referenced libraries can contain shared steps and domain types.

```bash
dotnet run -- --report-html --results-directory "$PWD/out"
```

Use an absolute results path, as above. MTP resolves a relative results path from the test executable directory.

For `dotnet test`, select MTP in the solution's `global.json`:

```json
{ "test": { "runner": "Microsoft.Testing.Platform" } }
```

## Concurrent scenarios and shared capacity

Scenarios run concurrently, up to the processor count by default. Each gets its own DI scope and trace.
Scenario scopes are disposed asynchronously after teardown, including async-only scoped services.
Resource admission waits for disposal to finish. Disposal gets the same deadline and grace as
[one cleanup](scenario-authoring.md#cleanup-and-timeouts). If it outlasts both, Raun terminates the test host. Raun reports disposal failures as framework errors after
already-running scenarios drain; they do not change an already-reported teardown result.
Use isolated test data. Start an existing suite with `--max-parallel-scenarios 1`.
Limit concurrent independent steps with `--max-parallel-steps 8`. This limit applies per scenario, not to the
whole run; four active scenarios with eight steps each can run up to 32 steps concurrently.
`0`, the default, leaves steps unbounded; `1` runs one step at a time within each scenario. Dependencies
and resource-conflict rules still apply. Work started inside a step is outside this scheduler limit.
Set the code default with `MaxParallelSteps` in the [run settings](#run-settings-in-code).
Declare shared infrastructure with resource tokens:

```csharp
[SharedResource] public sealed class Database : IContendedResource;
[ExclusiveResource] public sealed class SerialPort : IContendedResource;
[PooledResource(3)] public sealed class Smtp : IContendedResource;

// Put this on a scenario that needs the database to itself:
[Uses<Database>(LockMode.Exclusive)]
```

Put `[Uses<T>]` on steps, scenarios, classes, or assemblies. Shared use permits concurrent holders; a pool limits their number.
Exclusive use waits for all holders to finish. Raun acquires the full set before Setup and releases it after teardown.
The report shows time spent waiting.
On RAUN015, a token with no kind or more than one, the IDE fix offers `[ExclusiveResource]`,
`[SharedResource]` or `[PooledResource(2)]` with the capacity selected, keeps one of several kinds, or
raises a pool capacity below 1 to 1.

### Run settings in code

A custom `Program.cs` sets the suite's defaults with `RaunTestOptions`. The command line overrides them for one run.

```csharp
return await RaunTestApplication.RunAsync(args, new RaunTestOptions
{
    MaxParallelScenarios = 4,
    CleanupTimeout = TimeSpan.FromMinutes(2),
});
```

| Setting | Default | Command line |
|---|---|---|
| `MaxParallelScenarios` | `0`, the processor count | `--max-parallel-scenarios` |
| `MaxParallelSteps`, per scenario | `0`, unbounded | `--max-parallel-steps` |
| `CancellationGracePeriod` | 60 seconds | `--cancellation-grace-ms` |
| `CleanupTimeout` | 60 seconds | `--cleanup-timeout-ms` |
| `SimulateTime` | `false` | |
| `TestGranularity` | automatic | the variable `RAUN_TEST_GRANULARITY` |

With Aspire, the same settings are on `aspire.Run`, as in `aspire.Run.MaxParallelScenarios = 4`.
`RunLoop` takes their base type, `RunOptions`, which has all of them but `TestGranularity`.

## Reports and test selection

`--report-html` writes a self-contained report into the results directory. The file is named after the test assembly and its target framework, for example `Clinic.Tests_net10.0.html`, so several projects or frameworks can share one results directory. `--report-html-filename` sets another name. The run lists the report among its artifacts. If the report could not be written, the console says so. A failure outside every step, such as a scope that could not be disposed, and scenarios the run never started get a banner at the top, and the run counts as failed. Its Scenarios view shows step results, timing, a resource matrix, logs, attachments, and errors.
Raun does not redact. The report contains logs, attachments, errors, and a JSON snapshot of every object used as a resource, so use synthetic
test data or treat the file as confidential. `--report-html-no-snapshots` leaves the snapshots out.
[Snapshot rules](resources.md#choosing-what-a-snapshot-captures) limit them per type. Neither changes logs, attachments, titles, or keys.
A step's log keeps its first and last 256 K characters in the report; a marker shows where lines are missing.
Select a resource reference to highlight its uses; click outside the matrix or press Esc to clear the selection.
The IDE reports each step as a test. Selecting a step runs its dependencies, branch conditions, merge sources, and cleanup, but no later steps.

```bash
dotnet run -- --treenode-filter '/*/*/*/customer books an appointment/*'
dotnet run -- --treenode-filter '/*/*/*/*/*[Phase=When]'
dotnet run -- --treenode-filter '/**[area=users]'
dotnet run -- --treenode-filter '/**[(area=booking)&(tier!=smoke)]'
dotnet run -- --max-parallel-scenarios 4 --maximum-failed-tests 1
```

[Tags](scenario-authoring.md#tags) are filter properties on every step of their scenario. A key with
several values matches when any value does; `[key!=value]` matches only when none does. Combine with
`&` and `|`, and use `*` wildcards in values. Matching ignores case. Use `!=` to exclude. The
platform's `!(...)` does not negate reliably. In the HTML report, select tags in the bar above the
scenarios or on a scenario's chips to show scenarios with any of them. The report keeps the selection in the
URL, as in `?tag=area:users&tag=area:lifecycle`, so you can reload or share a filtered report. A tag every
scenario carries is offered in the bar but left off the chips.

Paths are `/{assembly}/{namespace}/{class}/{scenario}/{step}`.
Remove numbering prefixes from `--list-tests` step names when filtering. Get scenario names from `[Scenario]` or the report.
Escape `%` as `%25`, `/` as `%2F`, and literal filter operators with a backslash.
IDEs use `--filter-uid`. MTP does not accept `--filter` or `--nologo` here.
`--maximum-failed-tests` stops new scenarios; running scenarios finish.

Expanded scenarios include a small dependency pixel matrix next to the status marks. Each column
represents a step in narrative order. A hollow square marks the current step; colored cells mark its
dependencies. Diamonds mark branch conditions, hollow dependency cells mark alternative merge inputs,
and short bars mark ordering constraints. Untaken paths remain visible in muted colors. Hover or focus a cell
to show the name of the connection and highlight its two steps. Wide matrices scroll sideways with all rows aligned.

### Source navigation

Resource lanes collapse to a compact activity column when they do not fit. Click its symbol to open a wider resource-lane overlay. It matches the expanded scenario's height, keeps each lane aligned with its step, and moves with the report's vertical scroll. Scroll horizontally or use the arrow controls to see more lanes. Escape or a click outside closes it. Type and method names appear in italics when you hover over or focus a group or scenario heading.

To link those names to source, pass a file-view base URL that includes your branch or commit:

```sh
dotnet run -- --report-html --report-source-base-url "https://github.com/owner/repo/blob/commit/"
# Azure DevOps:
dotnet run -- --report-html --report-source-base-url "https://dev.azure.com/org/project/_git/repo?version=GCcommit"
```

Raun makes paths relative to the source file's Git checkout root. Set `--report-source-root <build-checkout-root>` when the build checkout is unavailable at report time. A user name or token in the base URL is left out of the links. Files outside that root and locations without a known line remain plain text. For a custom host, pass `HtmlReportSourceOptions` as the fourth argument to `HtmlReportSink`. Source links select the class declaration for groups and the scenario method for scenarios. Omitting the base URL keeps the names as plain text.


## Preflight, extensions, and coverage

For a custom `Program.cs`, set `<RaunGenerateProgram>false</RaunGenerateProgram>` in the project file.
Build and dispose your service provider there. Pass it to Raun and register MTP extensions:

```csharp
return await RaunTestApplication.RunAsync(args,
    services: services,
    preflight: ctx => StartEnvironment(ctx.CancellationToken),
    sessionPreflight: ctx => ResetData(ctx.CancellationToken),
    configure: builder => builder.AddTrxReportProvider());
```

Preflight runs once and reports as a test node. Failure skips all scenarios.
A host that serves several test sessions, such as an IDE or Stryker.NET running one session per mutant, still starts it only once.
Later sessions reuse a successful start and retry a failed one.
`sessionPreflight` is optional. It is for cheap resets, such as clearing a database, and runs at the start of every session
after `preflight`, in the same node. A failure skips only that session's scenarios.
See [Mutation testing with Stryker.NET](#mutation-testing-with-strykernet) for how scenarios are reported there.
The TRX example needs `Microsoft.Testing.Extensions.TrxReport` and `using Microsoft.Testing.Extensions;`; enable it with `--report-trx`.
The generated entry point does not register optional extensions.

Coverlet or Microsoft Code Coverage records which code ran.
Raun.Coverage maps those execution hits to source branches and classifies their purpose.
The report shows coverage for logical branches and for all branches.

Every branch has one outcome: covered, partly covered, not covered, or can't tell. With Microsoft coverage XML, an argument check counts as covered once a test triggers it. With Coverlet, it needs both the passing and the rejecting path. Microsoft coverage XML can show whether expressions such as `??` and `?:` ran, but not which path they took.

Classified coverage is optional. Add a `Raun.Coverage` package reference alongside a compatible collector.
`Raun.Mtp` and `Raun.Aspire` do not depend on coverage or its Roslyn and MSBuild analysis assets.
Generated entry points enable the integration when the leaf package is referenced. For a custom `Main`,
register `builder.UseClassifiedCoverage()` in `RaunTestApplication.RunAsync`'s `configure` callback,
or in Aspire's `ConfigureTestApplication`, using namespace `Raun.Mtp`.
Middleware registration also enables the integration. The middleware API retains its source namespace
and ships in `Raun.Coverage`.

The source in the report is the test project and what it references, plus the projects the run hosts.
A hosted project runs because of the tests, but in a process of its own. `Raun.Aspire` names every .NET project
the AppHost runs, read from the application itself, so it does not matter how the AppHost adds them.
`AddDotnetProject` by path needs no project reference. For a process you start yourself, name its
project in `configure`: `builder.GetCoverageSourceProjects().Add(pathToCsproj)`.
A hosted project the collector reported nothing from is a warning, printed when the run ends and listed
in the report. Its numbers are all "can't tell". The usual cause is a collector that does not follow
child processes or does not include that assembly.

Register a compatible collector for the report's Coverage view.
Use `--report-html --coverage --coverage-output-format xml`, or `--report-html --coverlet --coverlet-output-format json`.
Without the format option the Microsoft collector writes a binary file, which Raun cannot read.
When the run ends, Raun prints `analysing coverage...` and reads your solution. The host waits for that, for at most ten minutes.
The solution is the one around the directory you start the tests in. If the tests were built from another one, as with
`dotnet run --project` into another clone or worktree, it is the one around the test output.
On Windows the Microsoft collector measures nothing when the path of the test output is longer than about 185 characters.
If the report ends up without branch coverage, the reason is printed as a warning and shown in the Coverage view.
To see the full errors behind such a warning, set the environment variable `RAUN_NODE_DEBUG` to a file path, or to `stderr`.
It also traces each test node Raun publishes, so a file is easier to read.
On Linux and macOS, the Microsoft collector instruments assemblies in place by default. The test host controller
has the test app and Raun loaded from those files, so it can crash with `BadImageFormatException` after the run.
Set `EnableStaticManagedInstrumentation` to `false` and `EnableDynamicManagedInstrumentation` to `true` under
`codeCoverage:Configuration:CodeCoverage`, as in the [AppointmentTests testconfig.json](../../samples/AppointmentTests/testconfig.json).
This is the upstream collector bug [microsoft/codecoverage#203](https://github.com/microsoft/codecoverage/issues/203), still open.
Dynamic instrumentation is not supported on Linux or macOS Arm64, where this setting gives empty coverage; use Coverlet there.
Raun classifies branches as argument checks, error handling, null propagation, logging, or logic.
Add project rules with `builder.UseBranchClassificationMiddleware(() => new ProjectRule())` and `IBranchClassificationMiddleware` from `Raun.Coverage`.
See the [provider setup](../../samples/AspireAppointments/AspireAppointments.Tests/Program.cs).

For **which test hit this statement**, use compiler instrumentation instead of a branch collector. Reference
`Raun.Coverage.Runtime` in measured C# projects and compile them with `<Instrument>TestCoverage</Instrument>`
in a dedicated configuration. Add `Raun.Coverage` to the test host and run with `--report-html --trace-coverage`.
In a custom entry point, `builder.UseTraceCoverage()` enables this mode whenever an HTML report is requested.
The [Aspire example](../../samples/AspireAppointments/README.md#coverage-and-traces) shows how to include
owned service processes. Hover over a statement in the Coverage source pane for the tests and steps that hit it.
Combine trace coverage with a branch collector to keep the classified scope tree and branch filters.

An instrumented assembly is for tests only. `dotnet publish` and `dotnet pack` refuse it with `RAUNCOV003`.
For a test image that should be instrumented, set `<RaunAllowInstrumentedOutput>true</RaunAllowInstrumentedOutput>`
in the configuration that publishes it.

### Branch probes (experimental)

Statement hits do not say which path a `?:`, `??`, `&&` or an `if` without an `else` took. To measure that too, add
`<RaunBranchProbes>true</RaunBranchProbes>` next to `<Instrument>TestCoverage</Instrument>`. It is off by default.
The build then compiles a rewritten copy of your source with probes on the paths. Your files do not change.
Without it, the report shows "can't tell" for paths that only a probe can separate.

Code that cannot safely be rewritten gets no probes. That includes every file with a `[Scenario]` method, generated
files, and methods that call source-generated code. Warning `RAUNCOV002` names a file that would not have compiled with
probes; it is compiled unchanged. The probes need C# 10. `RAUNCOV001` means the rewriting tool could not run: it needs the
.NET 10 runtime or later.

For eligible ternary returns, the build probes the condition and each selected return separately,
including awaited results and null arms. Hover over the arm itself to see which tests selected it.
For an `if` without an `else`, it emits probes on both exits from the condition; the Microsoft XML report can
therefore distinguish taking the body from bypassing it. Reference-valued `return value ?? fallback` expressions
can also be measured separately on the non-null and fallback paths.
For a reference-valued local initializer `var x = value ?? throw ...`, the source viewer shows the successful
non-null path on `??` and the failure path on `throw ...`. This also works when the value is awaited.
For built-in boolean `&&` and `||`, it can record two distinct operator paths: **entered the right operand**
and **bypassed it**. A throw from the left operand takes neither path. This applies to supported conditions and
statement expressions independently of their final result; expression trees and overloaded operators are left alone.
Switch expressions in an expression-bodied method or a `return` statement can also have separate arm probes.
For example, in `value switch { > 0 when enabled => 1, > 0 => 2, _ => 3 }`, evaluating `enabled` does not count
as selecting the first arm. The probe records the selected result, including an arm that throws.
It currently handles switches ending in an unguarded `_` whose non-throwing arms already have the
method's return type. Switches in assignments or arguments are not rewritten.
Ordinary statement hits (including a hit on an `if` condition or `switch` expression) do not by themselves establish which outcome ran.

## Mutation testing with Stryker.NET

Run Stryker with its Microsoft.Testing.Platform runner: `dotnet stryker --test-runner mtp`.
That runner is a preview feature of Stryker.NET.
The [mutation testing sample](../../samples/MutationTesting/README.md) runs it in CI and checks the reports.

Under Stryker, Raun reports each scenario as one test instead of one test per step.
Stryker runs every test on its own to learn which code it covers. Running one step means running the steps before it,
so with a test per step a ten-step scenario costs 55 step runs instead of 10.
With a test per scenario each step runs once, and a mutant is checked against whole scenarios.

A scenario test fails when any of its steps fails, and its output lists every step with its outcome.
A branch that was not taken does not count against it. A scenario in which nothing ran is skipped.
The HTML report still shows steps.

Raun detects Stryker by the `STRYKER_MUTANT_FILE` variable Stryker sets on the test host. No setup is needed.
To choose yourself, set `TestGranularity` in a custom `Program.cs`:

```csharp
return await RaunTestApplication.RunAsync(args, new RaunTestOptions { TestGranularity = TestGranularity.Scenario });
```

`TestGranularity.Step` keeps one test per step even under Stryker. With Aspire, set `aspire.Run.TestGranularity`.
For a single run, set the environment variable `RAUN_TEST_GRANULARITY` to `step` or `scenario`; it overrides both.
The choice is fixed when the test host starts.

In this mode a scenario test's uid is the scenario id. A step uid selects nothing.
`--treenode-filter` selects every scenario in which it matches a step.

## Tracing, simulated time, and Aspire

Subscribe to `RaunTelemetry.SourceName` with OpenTelemetry. Raun emits scenario and step spans, with logs and resource events.
Instrumented HTTP calls link application spans to the active step. Your exporter sends the spans; Raun does not export them.

For report samples, set `SimulateTime = true` in the [run settings](#run-settings-in-code) and call `Context.SimulateElapsed(TimeSpan.FromSeconds(1))` in steps.
This advances the simulated clock without a real delay. It has no effect in normal runs.

`Raun.Aspire` starts your AppHost in preflight, waits for named resources, and registers the running application:

```csharp
return await RaunAspire.RunAsync<Projects.MyAppHost>(args, aspire => aspire.WaitFor("api"));
```

The AppHost starts once per test host. To reset state at the start of each test session, register `SessionPreflight`:

```csharp
aspire.SessionPreflight(ctx => ResetDatabase(ctx.Aspire(), ctx.CancellationToken));
```

If the application does not come up, the `Preflight` node fails and says why. It lists the state, exit code, health checks
and last log lines of every resource that failed, is unhealthy, or was still being waited for.
Those log lines also end up in the HTML report, so a secret that a resource logs at startup can appear there.
`StartupTimeout` (default five minutes) limits the whole start.

After the run, `ShutdownTimeout` (default one minute) limits how long stopping the application and your registered services may take.
If stopping fails or takes longer, the error goes to standard error. A run that failed keeps its exit code,
and a run that succeeded exits with code 70: the tests passed, but containers or processes may still be running.

See [AspireAppointments](../../samples/AspireAppointments) for clients, service registration, and trace export.
