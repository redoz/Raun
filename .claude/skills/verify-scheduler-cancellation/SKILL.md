---
name: verify-scheduler-cancellation
description: Model-check how Raun's scheduler decides why a running step stopped (the run was cancelled, the scenario timed out or the step timed out), and that teardown waits for every step body and runs every cleanup. Use when a change touches src/Raun/Scheduling/CancellationWatchdog.cs, TeardownRunner.cs, or the cancellation, timeout, loop or teardown parts of ScenarioRun.cs (RunAsync, ScheduleAsync, RunNodeAsync, ApplyFinishedAsync), or when a cancellation, timeout or teardown test flakes.
---

# Verify scheduler cancellation

`verification/scheduler-cancellation/` holds two TLA+ models. TLC checks every interleaving of their actions. A flaky test only reaches some of those interleavings.

- `SchedulerCancellation.tla` models the cancellation watchdog and the step that it stops: the test platform cancelling the run, the two deadlines passing, the watchdog thread's pass, the step body, and the scheduler applying the result.
- `ScenarioTeardown.tla` extends it with the scheduling loop, a second step that either depends on the first or runs beside it, a cleanup that the first step's body may register while it runs, and the end of `RunAsync`, where teardown runs.

## The rules

| Rule | In plain words | Harm when broken |
|---|---|---|
| `NeverFailedForCancellation` | A step that stopped because the run or the scenario was cancelled is reported skipped. It is never reported failed. | A cancelled run reports a failure, with a `TaskCanceledException`, that the scenario did not cause. |
| `TimeoutHasOneOwner` | When both deadlines pass, the deadline that passed first owns the timeout. On a tie the scenario owns it. | The report blames the wrong timeout, and the reader tunes the wrong value. |
| `TeardownWaitsForBodies` | Teardown starts only after every step body has stopped and its result is recorded. | A cleanup deletes what a step body still uses, and the step fails for a reason the scenario did not cause. |
| `EveryCleanupRuns` | `RunAsync` returns only after every cleanup that a body registered has run. | A resource leaks past the scenario, and a later scenario finds it. |
| `EveryStepHasAResult` | When `RunAsync` returns, every step has a result. | The report shows a step with no outcome. |
| `SkipNamesTheCause` | A step skipped because the scenario stopped says "scenario timed out" only when the scenario timed out, and "scenario canceled" only when it did not. | The report blames the host for the suite's own timeout, or the suite for the host's cancellation. |
| `DeadlineFailsAStep` | When the scenario deadline skips a step, another step failed for that deadline. | The scenario ran out of time between two steps, and the run is green. |

`ScenarioTeardown` checks the first two rules again over its larger model.

## Does my change touch it?

The model covers this code. If your diff changes any of it, run the check.

| Code | Model action |
|---|---|
| `CancellationWatchdog.Supervise`, the pass under `gate`, its one `now` reading and its one `runCancelled` reading | `PassStarts` |
| `CancellationWatchdog.TimeOutStepsWhoseDeadlinePassedBeforeTheScenarios`, `Overdue` | `TimeOutSteps` |
| `CancellationWatchdog.Expire` on the scenario, then on each other operation | `ExpireScenario`, `ExpireStep` |
| `Operation.RequestCancellation`, including the scenario's cascade | `CancelStep`, `CancelScenario` |
| `Operation.CompleteAsync`, its two locks | `CompleteMarks`, `CompleteFinishes` |
| `ScenarioRun.RunAsync`: `hostRegistration`, which is `_hostToken.Register(() => scenarioWatch.RequestCancellation())` | `HostCancels`, `HostCallbackRuns` |
| `ScenarioRun.RunNodeAsync`: `operationWatch.CompleteAsync` in the inner `finally`, the checks after the body returns, and the `catch (OperationCanceledException) when (...)` filter | `BodyReturns`, `BodyThrowsOnCancel`, `Classify` |
| `ScenarioRun.ApplyFinishedAsync`: `scenarioWatch.TimedOut && outcome.Canceled && !outcome.StepTimedOut` | `Apply`, `Applied0`, `NextApplied` |
| `ScenarioRun.ScheduleAsync`: `var cancelled = supervision.Token.IsCancellationRequested`, then `_timedOut \|= supervision.Scenario.TimedOut` | `ReadsCancelled`, `ReadsTimedOut` |
| `ScheduleAsync` step 1, `ResolveAsync`: when cancelled, only once `_running.Count == 0`, with `TimedOutSkipReason` or `CanceledSkipReason`; otherwise a failed or skipped dependency, which `NodeReadiness.Of` finds. `deadlineOpen` and `AnswerForTheDeadlineAsync`: a deadline no step failed for yet fails the step that would have run next | `Skips`, `DependencySkips` |
| `ScheduleAsync` step 2, `LaunchAsync` under `if (!cancelled)`, and the launched step's run | `Launches`, `NextRuns` |
| `ScheduleAsync` step 3: with nothing running, go round again or leave the loop; otherwise `ApplyNextFinishedAsync`, which waits with `Task.WhenAny(_running.Keys)` | `NothingToWaitFor`, `ReadsCancelled`, `Applied0`, `NextApplied` |
| `ScenarioContext.OnTeardown` called from a running body | `Registers` |
| `ScenarioRun.RunAsync` after `ScheduleAsync`: `scenarioWatch.CompleteAsync()`, `watchdog.Dispose()`, `RunTeardownAsync` | `ScenarioCompletes`, `WatchdogDisposed`, `TeardownStarts` |
| `TeardownRunner.RunAsync` takes the registered cleanups from the teardown log with `TakeNew` and runs each one, and what a cleanup registers | `TeardownStarts`, `TeardownEnds` |

**Sync commit: `519c2ebb`.** At that commit the models were confirmed to describe the code above. The loop was still in `ScenarioScheduler.RunAsync` then; it has moved to `ScenarioRun.cs` with the same behaviour. To see what changed since then, run `jj diff --from 519c2ebb --to @ -- src/Raun/Scheduling/CancellationWatchdog.cs src/Raun/Scheduling/ScenarioScheduler.cs src/Raun/Scheduling/ScenarioRun.cs src/Raun/Scheduling/NodeReadiness.cs src/Raun/Scheduling/TeardownRunner.cs src/Raun/ScenarioContext.cs`. Move the sync commit forward only after you have read the covered code at the new commit and confirmed that every row above still matches it.

## Run it

You need Java 11 or later and TLC. TLC is `tla2tools.jar` v1.7.4, at `~/.cache/tlaplus/tla2tools-1.7.4.jar` or at the path in `TLA2TOOLS`. If TLC is missing, the script prints where to get it and the sha256 to check. Downloading TLC is the user's call, so ask before you fetch it.

```sh
bash verification/scheduler-cancellation/check.sh
```

The script takes about 20 seconds. Pass `SchedulerCancellation` or `ScenarioTeardown` as the argument to check one model. It checks each rule on its own and prints `HOLDS`, `BREAKS` with the shortest path as a list of model actions, or `ERROR`. It exits 0 when every rule holds, 1 when a rule breaks, and 2 when TLC is missing or errored.

Read each result with the `/statechart` skill. Run it on `SchedulerCancellation.tla` with `SchedulerCancellation.cfg` and the view `verification/scheduler-cancellation/view.ts`. It tells each broken rule as its shortest path in plain words, and when every rule holds, it draws how a step moves between states. As of c1b65889, `/statechart` does not run on Windows, because its script spawns `/bin/sh`. On Windows, read the action list that `check.sh` prints against the table above.

## Expected result at the sync commit

```
HOLDS  SchedulerCancellation NeverFailedForCancellation (4153 distinct states found)
HOLDS  SchedulerCancellation TimeoutHasOneOwner (4153 distinct states found)
HOLDS  ScenarioTeardown NeverFailedForCancellation (317210 distinct states found)
HOLDS  ScenarioTeardown TimeoutHasOneOwner (317210 distinct states found)
HOLDS  ScenarioTeardown TeardownWaitsForBodies (317210 distinct states found)
HOLDS  ScenarioTeardown EveryCleanupRuns (317210 distinct states found)
HOLDS  ScenarioTeardown EveryStepHasAResult (317210 distinct states found)
HOLDS  ScenarioTeardown SkipNamesTheCause (317210 distinct states found)
HOLDS  ScenarioTeardown DeadlineFailsAStep (317210 distinct states found)
```

`NeverFailedForCancellation` broke on the code before `3738035a`. The CI flake in `StepClassTests.A_cancelled_scenario_still_disposes_its_world` was that break. CI printed `Assert.Null() Failure ... TaskCanceledException ... at Clinic.AppointmentActions.Hangs`. The path:

1. The watchdog starts a pass and checks the scenario. The host token is not cancelled yet, so the scenario stays live.
2. The test platform cancels the run. `CancellationTokenSource` sets the token's flag without taking the watchdog's `gate`.
3. In the same pass, `Expire` on the step reads the host token again and finds it cancelled. It cancels the step's token, with `timedOut: false`, and leaves the scenario token live.
4. The step body throws `TaskCanceledException`. `CompleteAsync` runs, and then the catch filter `scenarioToken.IsCancellationRequested && !operationWatch.TimedOut` is false.
5. The step is reported Failed with the cancellation exception. The host callback or the next pass cancels the scenario after the step has already decided its result.

The fix reads the host token once per pass, as `runCancelled` next to `now`, and passes it to `TimeOutStepsWhoseDeadlinePassedBeforeTheScenarios` and to `Expire`. In the model, `PassStarts` records it as `snap.host`. `TimeoutOwnershipTests.A_run_cancelled_while_the_watchdog_looks_never_stops_a_step_before_its_scenario` replays this path in the real watchdog, so it fails on every run when the fix is undone.

## Real bug or modeling error?

When a rule breaks, walk the printed path against the code in the table.

- **Real bug.** Each action on the path is something the code can do in that order. Check that each span the model treats as one action runs under `gate` in the code, or is a single flag read. Report it in the code's words, as in the numbered list above. Do not weaken a rule or the model so that it passes, and do not change product code unless the user asks.
- **Modeling error.** Some action on the path does something the code cannot do. For example, it does two things the code does in separate lock spans, it reads a value that the code reads at another time, or it misses a guard that the code has. Fix the model so that it matches the code. Then show that the fixed model still breaks on the broken variants under "Able to fail".

## When you change the covered code on purpose

Change the model in the same change. Each action keeps a comment that names the code it stands for. Keep that comment true, and keep one action for each lock span or flag read. Add a variable when the code gains state that the rules depend on. Run `check.sh`. Then move the sync commit, and update the expected result above.

## Able to fail

Each rule was seen to break:

- `NeverFailedForCancellation` breaks when the pass reads the host token per operation, as before the sync commit. In the model, use `hostFlag` instead of `snap.host` in `TimeOutSteps`, `ExpireScenario` and `ExpireStep`. TLC then finds the 11-step path above.
- `TimeoutHasOneOwner` breaks when `TimeOutStepsWhoseDeadlinePassedBeforeTheScenarios` no longer runs. With the call removed from `Supervise`, and `TimeOutSteps` made to change nothing in the model, TLC finds a step whose deadline passed first being reported as a scenario timeout.

- `SkipNamesTheCause` breaks when the loop reads `scenarioWatch.TimedOut` before `scenarioToken.IsCancellationRequested`. In `ScenarioTeardown`, run `ReadsTimedOut` before `ReadsCancelled`. TLC finds a pass that reads "not timed out". Then the scenario times out, the pass reads "cancelled", and step 1 is skipped as "scenario canceled".
- `TeardownWaitsForBodies` and `EveryStepHasAResult` break when the loop ends while a step still runs. In `ReadsCancelled`, drop `Running0` from the condition that keeps the loop going. TLC finds step 1 finishing first and teardown starting while step 0's body runs.
- `EveryCleanupRuns` breaks when, on top of that, `watchdog.Dispose()` does not wait for running operations. Also drop `step.completed` from `WatchdogDisposed`. TLC finds the body registering its cleanup after teardown read the teardown log.
- `DeadlineFailsAStep` breaks when a deadline that passes between two steps only skips what is left. In `Skips`, use `TRUE` for `reported = "ScenarioTimeout"`.

After a change to a model, repeat one of these breaks in a scratch copy, so that you know the rule can still fail.

## What it does not cover

- One scenario and two steps. Only step 0 has its own timeout and goes through the watchdog's pass in detail. Step 1's run is one action: it is cancelled at once if the scenario was cancelling when it launched, and it passes otherwise.
- Plumbing nodes (`IsSynthetic`), which cannot answer for a scenario deadline. `ScenarioTimeoutTests` covers them.
- A fault of the scheduler itself, which goes to `AbandonAsync`, and the stall guard in `ScheduleAsync`.
- Inside `TeardownRunner`: cleanups registered by cleanups, cleanup order, each cleanup's own watchdog and deadline, and the `Run.OnSuccess` and `Run.Never` policies. The model has one required cleanup. `SchedulerGraphPropertyTests` checks cleanup order on generated graphs.
- The cancellation grace, and the host termination when a body does not stop within it.
- A step registered with `WatchBeforeItsTimeoutStarts` whose `StartTimeout` has not run yet. The model starts the step with its timeout running.
- Thread-pool starvation. Starvation changes which interleaving happens and how late it happens, but it adds no interleaving. So the rules hold under load when they hold here. A test that waits too short a time for a deadline has a test bug, and this model cannot see it.
- Simulated time, which is `DeadlineClock` and `SimulatedClock`.
