# One type for run settings

Date: 2026-12-06
Status: implemented
Follows up: item 4 of [core/adapter boundary](2026-09-09-core-adapter-boundary-design.md#follow-ups-not-in-this-change)

## Problem

A run setting was a parameter of `RaunTestApplication.RunAsync` (9), `RaunTestFramework` (10) and `RunLoop` (10), and a
property of `AspireRunOptions`. Every new setting had to be added in all four places. The cancellation grace and the
cleanup timeout were not: they could be set on `RunLoop` and on the command line, but not by a suite's `Program.cs`.

## Design

- `Raun.Running.RunOptions` holds how a run behaves: the two parallelism limits, the cancellation grace, the cleanup
  timeout and simulated time. Each setter validates its value. `RunLoop` takes it and reads it once.
- `Raun.Mtp.RaunTestOptions` derives from it and adds `TestGranularity`, which only the test platform adapter knows.
  `RaunTestApplication.RunAsync` takes it, and `AspireRunOptions.Run` is one.
- What a run is made of is not a setting: services, preflight and the platform `configure` callback stay parameters.
  `RaunAspire` supplies those itself, so putting them in the options would offer Aspire users settings that get overwritten.
- The command line overrides settings on a copy made with `with`, so a setting without a command-line option cannot be dropped.

## Compatibility

A clean break, allowed before 1.0. `maxParallelScenarios:`, `maxParallelSteps:`, `simulateTime:` and `testGranularity:`
become properties of the options, and the three settings on `AspireRunOptions` move to `AspireRunOptions.Run`. Calls that
pass only `services:`, `preflight:`, `sessionPreflight:` or `configure:` by name still compile. That includes the generated
`Main`, so the generator does not change and neither does the contract number: `Main` is compiled into the test
application itself, never into a referenced library.

## Alternatives

- **Keep the old `RunAsync` as a forwarding overload.** With every parameter optional, `RunAsync(args)` would be
  ambiguous, and the overload would need each new setting or keep the drift.
- **One options type with everything in it, services and preflight included.** See above: Aspire owns those.
- **`TestGranularity` in the core type.** `RunLoop` would accept a setting it ignores.
- **`AspireRunOptions` derives from `RaunTestOptions`.** Copying a record that also holds lists of callbacks would share
  those lists, and the settings would be lost among the Aspire members.
- **Immutable options (`init`).** Aspire configures through a callback, where `aspire.Run.MaxParallelScenarios = 4` is the
  natural form.
