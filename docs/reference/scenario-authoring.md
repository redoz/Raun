# Writing scenarios

[Start here](../../README.md) · [Sample walkthrough](../../samples/AppointmentTests/README.md) · [Resources](resources.md) · [Running tests](running-tests.md) · [Execution model](../explanation/execution-model.md)

## Scenarios and steps

A scenario class derives from `Scenarios`. When steps need shared state, use `Scenarios<TWorld>`.
Properties such as `Given => Steps<AppointmentGiven>()` select step classes.
Steps are public instance methods on classes derived from `Given`, `When`, `Then`, or a custom `Phase`.
Use the generic forms to access a typed `World`; both forms provide `Context`.
Use any assertion library. Put retries and polling inside steps.

Generated code names your scenario classes, worlds, and step classes, so they must be at least `internal`:
not private, protected, or `file`. Scenario classes and methods cannot be generic.

World-independent steps can also run in a suite with a world. A step that declares a world type must
match the suite's world. Existing generic forms using `NoWorld` remain supported.

The source generator processes scenario bodies at build time, so do not call them directly. The analyzer reports unsupported syntax.
See the [scenario](../../samples/AppointmentTests/Scenarios.cs) and [step definitions](../../samples/AppointmentTests/AppointmentDsl.cs).

## A complete starter example

After the [installation steps](running-tests.md#install-and-run), save this as PatientScenarios.cs.
This example shows how the classes connect. Replace the local name step with calls to your application.

```csharp
using Raun;
using Xunit;

namespace MyScenarios;

public sealed class PatientScenarios : Scenarios
{
    public PatientGiven Given => Steps<PatientGiven>();
    public PatientThen Then => Steps<PatientThen>();

    [Scenario("a patient keeps their name")]
    public async Task PatientName()
    {
        var name = await Given.PatientName("Jane");
        await Then.NameIs(name, "Jane");
    }
}

public sealed class PatientGiven : Given
{
    [StepName("Given a patient named {name}")]
    public Task<string> PatientName(string name) => Task.FromResult(name);
}

public sealed class PatientThen : Then
{
    [StepName("Then the patient is named {expected}")]
    public Task NameIs(string actual, string expected)
    {
        Assert.Equal(expected, actual);
        return Task.CompletedTask;
    }
}
```

Run it with `dotnet run -- --report-html`. For a larger example, follow the
[appointment sample](../../samples/AppointmentTests/README.md).

## Inline scenario cases

Add named constant rows beside a parameterized scenario. The analyzer checks each row against the
method's parameter types and reports missing, extra or incompatible arguments during the build.

```csharp
[Scenario("endpoint access")]
[ScenarioCase("anonymous", "/appointments", EndpointRole.Anonymous, HttpStatusCode.Unauthorized)]
[ScenarioCase("reader", "/appointments", EndpointRole.Reader, HttpStatusCode.OK)]
public async Task EndpointAccess(string endpoint, EndpointRole role, HttpStatusCode expected)
{
    var status = await When.Request(endpoint, role);
    await Then.StatusIs(status, expected);
}
```

Each row appears as a separate scenario, such as `endpoint access [reader]`, with its own world,
DI scope, Setup and teardown. You can discover, filter and report its steps on their own. See the
runnable [authorization example](../../samples/AppointmentTests/AuthorizationScenarios.cs), which also checks
forbidden access to an admin endpoint with a local handler.

Case parameters are read-only inside step argument expressions.

Use positional primitive/string constants, enum values, flags enums included, and null for nullable
parameters. Arguments follow C# implicit conversion rules. Arrays, `typeof` values, member-data
providers and DI-created argument values are not supported. Case methods cannot be generic,
overloaded, or use optional, `params` or by-reference parameters.

Case names must be nonblank and unique within the method; they are case-sensitive. Keep those names
stable. Scenario and step IDs use the method identity and case name. Editing values or reordering rows
preserves their IDs; renaming a case changes them. Rows appear in source order. Parameterized scenarios
require at least one row; parameterless scenarios continue to use `[Scenario]` alone.

Escape the display name's brackets when using the platform tree-filter grammar. This runs the reader
case, including Setup and teardown:

```bash
dotnet run --project samples/AppointmentTests -- --treenode-filter '/*/*/*/endpoint access \[reader\]/*'
```

Selecting a step UID in the IDE also runs a single case.

## Step titles

`[StepName]` uses C# interpolation syntax inside its ordinary string literal: `{{` and `}}` escape
literal braces, and `{value,8:D2}` combines alignment and formatting. `$return` is the extra token
for the step result; put a common format after the whole fallback: `{$return ?? name:id}`.
Parameter/member paths remain the supported title expressions.

`[StepName]` sets the title. `{$return ?? name}` shows the input until a non-null result is available,
then shows and links that result. A failed or skipped step, or a null result, keeps the available fallback.
`{$return}` without a fallback shows `…` until completion. Input references keep their captured data.

Parameter placeholders can read public or internal instance properties and fields, such as
`{appointment.Patient.Name}`. Member paths are null-safe in titles. `IFormattable` values accept formats
such as `{slot.Id:D2}` or `{booking.When:yyyy-MM-dd}`, using invariant culture.
An array or .NET collection shows up to ten elements, as in `[anna, bo, …]`, and a format applies to each.
Raun never enumerates a LINQ query or an iterator for a title; call `ToArray()` on it to show its elements.

For optional parameters, declare multiple `[StepName]` titles. At each call, Raun chooses the title
whose placeholder parameters are explicitly supplied and which uses the most distinct parameters.
Named arguments count; omitted defaults do not. Ties use declaration order. Member paths count
against their root parameter, and a return placeholder's fallback must also be supplied.
If no declared title matches, `RAUN023` reports an error at the call. Steps without `[StepName]`
use the method name without an error.

```csharp
[StepName("create {name}")]
[StepName("create {name} at {time}")]
public Task Create(string name, string? time = null) => Task.CompletedTask;
```

In the example, `Create("Jane")` selects the shorter title;
`Create("Jane", time: "09:00")` selects the title that also mentions the time.
A null value passed explicitly counts as a supplied argument for title selection.

See the [title examples](../../samples/AppointmentTests/ResourceTrackingScenarios.cs) for a runnable example.

Use `Steps<T>()` properties inside step classes to group methods, such as `Given.Patients.Exists(...)`.
For a custom phase, derive from `Phase` or `Phase<TWorld>` and add `[PhaseName("Eventually")]`.

## Parallel groups, arguments, and branches

Steps run in source order. Await a tuple, array, or constant LINQ range for parallel work:

```csharp
await (Then.PatientIsRegistered(patient), Then.SlotIsHeld(slot));
var users = await new[] { Given.UserExists("alice"), Given.UserExists("bob") };
var more = await Enumerable.Range(1, 3).Select(i => Given.UserExists($"u{i}")).ToArray();
```

Tuples support 2 to 8 steps. Groups support `Task` and `Task<T>`, but not `ValueTask`.
A group returns values only when every step returns `Task<T>`.
Arguments can construct objects or read earlier results, such as `Then.AppointmentExists(booked.Appointment)`.
Raun records those dependencies and evaluates arguments when the consuming step starts.

Each read of a struct result gives you a copy. Use `readonly` instance members when
reading a mutable struct in an argument. Raun rejects potentially mutating calls and
getters on that local with `RAUN007` because their changes would be lost. To update
the value, pass it to a step and assign the returned value back to the local.

A lambda in an argument gets the value a step local has at that point, not the variable. This matters only
when a step keeps the lambda and the scenario assigns the local again: the kept lambda still sees the old value.

```csharp
var x = await Given.Number(1);
await When.Keep(() => x);
x = await Given.Number(2);
await Then.KeptReturns(1); // plain C# would return 2
```

Use `if` with an awaited condition step, or `switch` with an awaited result:

```csharp
switch (await When.TryToBook(patient, slot))
{
    case Booked booked:
        await Then.AppointmentExists(booked.Appointment);
        break;
    case Waitlisted waitlisted:
        await Then.PatientIsOnWaitlist(patient, waitlisted.Position);
        break;
    case Refused refused:
        await Then.PatientWasTold(patient, refused.Reason);
        break;
}
```

Only the selected branch runs. Other branches report `not taken`. Values assigned in both `if` branches merge after the condition.
See the [branch examples](../../samples/AppointmentTests/BookingOutcomeScenarios.cs).

## Worlds, Setup, and services

Implement `IScenarioWorld<TWorld>.CreateAsync(ScenarioContext)` to create scenario state.
Raun calls it in each scenario's `Setup` node. Steps access that state through `World` and runtime services through `Context`.
A failed Setup skips the scenario's steps. Raun releases disposable worlds during teardown.

Resolve services from `context.Services` in the factory. Use `context.Scenario` for scenario metadata.
Parallel steps share one world and step-class instance, so keep references stable and services safe for concurrent use.
See the [world example](../../samples/AppointmentTests/CancellationScenarios.cs).

## Tags

Tags are `key=value` pairs. Put `[Tag]` on a scenario, on its class, or on the assembly. A tag on a class applies to every
scenario in it, nested classes included. `[Tag]` can repeat, and one key can have several values:

```csharp
[assembly: Tag("suite", "appointments")]

[Tag("area", "booking")]
public sealed class Scenarios : AppointmentSuite
{
    [Scenario("customer books an appointment")]
    [Tag("tier", "smoke")]
    [Tag("owner", "payments")]
    public async Task Booking() { ... }
}
```

To name a set of tags, put them on your own attribute class. Applying the attribute applies all its
tags. Such an attribute class can itself be marked with another one:

```csharp
[Tag("area", "users")]
[Tag("owner", "identity")]
[AttributeUsage(AttributeTargets.Method)]
public sealed class UserImportAttribute : Attribute;
```

The generator reads tags at compile time, so an attribute from a shared library works too. A
scenario's tags come in this order: assembly, then classes from the outermost, then the method.
A pair that appears twice is kept once, and the comparison ignores case. Use `--treenode-filter` to
select runs by tag, as [running tests](running-tests.md#reports-and-test-selection) describes. Tags
also appear as traits in the IDE and as properties in the TRX report, and they filter the HTML report.

`RAUN037` rejects these tags:

- an empty key or value
- leading or trailing whitespace
- any of `= [ ] ( ) & | ! / *`, which are filter syntax
- `:` in a key, because the report writes tags as `key:value`
- the keys `Phase` and `Scenario`, which the filter already matches

See the [tag sample](../../samples/AppointmentTests/Tags.cs).

## Notes, logs, and attachments

Attach explanations to `Task` or `Task<T>` with `.Note("why")` or `.Note($"why {patient}")`.
Notes remain on skipped steps when their inputs are available. Inside a step, log and attach text through `Context`:

```csharp
Context.Log($"Booked {appointment} for {patient:id}");
Context.GetLogger<AppointmentWhen>().LogInformation("Created {Count} bookings", count);
Context.AddAttachment("response.json", responseJson);
```

Logs belong to the active step and include elapsed time. Text attachments become run artifacts.
Add `new RaunLoggerProvider()` to application logging to capture its logs under the active step.
Code that a step calls can read the context from `ScenarioContext.Current`.

## Cleanup and timeouts

Register cleanup when you create a resource. Use the callback's context for cleanup output:

```csharp
Context.OnTeardown(async teardown =>
{
    await Db.DeletePatient(patient.Id);
    teardown.Log("Patient deleted");
});
Context.OnTeardown(Cleanup.Required, () => container.StopAsync());
```

Every scenario has a `Teardown` node. Cleanup runs in reverse dependency order; one error does not stop later callbacks.
A cleanup may register another one, which runs right after it.
`[Teardown(Run.OnSuccess)]` keeps data after failure. `Run.Never` disables optional cleanup.
Required cleanup still runs after failure, cancellation, or timeout.

Set limits in milliseconds: `[Scenario("booking", Timeout = 30000)]` or `[StepName("When booking", TimeoutMs = 5000)]`.
When a scenario runs out of time between two steps, the step that would have run next fails.
A timeout requests cancellation and allows **60 seconds of grace** for the operation to stop. During grace,
Raun retains its services and resource ownership and waits before cleanup. Work that stops during grace
still reports the original timeout failure. Host cancellation uses the same grace period. Raun reports
work that stops cooperatively after host cancellation as skipped.

Each selected cleanup also has its own **60-second deadline**, independent of the scenario timeout.
Each callback gets a fresh `ScenarioContext.CancellationToken`. When the deadline expires, Raun
requests cancellation and applies the same grace period. Cleanup that stops during grace records a
timeout failure for that callback. Later callbacks still receive fresh tokens and run in the existing
reverse dependency/registration order. Scope disposal and resource release wait until cleanup stops.
Override the callback deadline with `--cleanup-timeout-ms 60000`, which takes a positive value, or set
`CleanupTimeout` in the [run settings](running-tests.md#run-settings-in-code). If a callback still runs after grace, Raun
terminates the host before later cleanup can run. Each callback has its own limit, and the teardown
as a whole has no shared budget. Disposing the scenario's service scope has the same deadline and grace.

Override grace per run with `--cancellation-grace-ms 60000`, where `0` allows no grace. In
a custom `Program.cs`, set `CancellationGracePeriod` in the same settings.
If work or its cancellation callbacks still run after grace, Raun **terminates the entire test-host
process**, including other scenarios. This bypasses managed shutdown handlers. Required cleanup may not
run, external resources can remain, and HTML/TRX reports or buffered logs can be incomplete. Grace is
measured in real time, including when step timing is simulated.
Pass `Context.CancellationToken` to asynchronous work so it can stop.

## Fixes in the IDE

The Raun package ships code fixes for the mistakes the analyzer and the generator report while you
write a scenario. Each fix offers explicit choices and guesses nothing from names:

- **RAUN001**, a scenario that is not `async Task`: the fix adds `async` and turns `void` into `Task`.
  It keeps `ValueTask` and refuses a body that returns a value.
- **RAUN002**, plain code in a scenario body: "Move into a new Given step" (or When, Then, or any other
  phase the scenario class exposes) moves the statement, or a run of such statements, into a new
  method on that step class and calls it with `await`. Locals the code reads become parameters, and
  one local it declares and the scenario uses later becomes the step's result. The new method is
  called `NewStep` and opens for renaming. The fix refuses code that writes to an outer local, has
  two results, uses `this` or other scenario members, or would move into generated or referenced
  code.
- **RAUN008**, a `[StepName]` placeholder that does not bind: the fix offers each name that would
  bind, closest spelling first, and keeps any member path, alignment and format.
- **RAUN014**, a cleanup that uses the registering step's context: the fix rewrites the lambda to take
  the teardown context, so `() => ctx.Log(...)` becomes `teardown => teardown.Log(...)`.
- **RAUN022**, mutable state on a step class: the fix makes the field `readonly`, or removes an auto
  property's setter, only when nothing outside its own initializer and constructors writes it. Otherwise
  move the state into the world or a step result yourself.

[Resources](resources.md#writing-them-from-usage-in-the-ide) and
[contended resources](running-tests.md) have fixes of their own. The fixes never change generated
source and have no Fix All. They have been tested through Roslyn, not yet inside Visual Studio or
ReSharper.
