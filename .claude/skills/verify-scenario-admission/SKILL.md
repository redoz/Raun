---
name: verify-scenario-admission
description: Model-check which scenarios Raun lets run at the same time, through ContentionGate and RunLoop.LaunchAsync. Checks that exclusive, shared and pooled resource tokens are never over-admitted, that the gate's slots match the running scenarios, and that every scenario eventually runs. Use when a change touches src/Raun/Scheduling/ContentionGate.cs or the admission loop in src/Raun/Running/RunLoop.cs, when deciding on writer preference in admission, or when a resource-contention test flakes.
---

# Verify scenario admission

`verification/scenario-admission/ScenarioAdmission.tla` is a TLA+ model of how scenarios get admitted. `RunLoop.LaunchAsync` walks the pending scenarios in registration order while a slot is free. `ContentionGate.Acquire` takes all of a scenario's `[Uses<T>]` or none of them. A refused scenario stays pending and is tried again after each running scenario finishes. TLC checks every choice of declared uses, resource capacities and `MaxParallelScenarios` in the bounds below, and every order in which the running scenarios finish.

## The rules

| Rule | In plain words | Harm when broken |
|---|---|---|
| `ExclusiveRunsAlone` | While a scenario holds a resource exclusively, no other scenario uses that resource. | Two scenarios share a resource that only one may hold. Both see each other's writes and fail at random. |
| `CapacityHolds` | A `[PooledResource(N)]` or `[ExclusiveResource]` token never has more shared users than its capacity. | The pool is over-subscribed, and scenarios fail on a resource limit. |
| `GateMatchesRunning` | The gate's slots are exactly the uses of the scenarios that are running. | A slot leaks, and scenarios that need it never start, or a slot is freed early and over-admits. |
| `ParallelismHolds` | No more scenarios run than `MaxParallelScenarios` allows. | The machine is over-subscribed, and timeouts fire. |
| `EndsOnlyWhenAllRan` | The loop ends only when no scenario is pending or running. | A scenario is never run and never reported. |
| `EveryScenarioRuns` | Every run ends, so every scenario is eventually admitted. This assumes that every admitted scenario finishes. | The run hangs. |

## Does my change touch it?

The model covers this code. If your diff changes any of it, run the check.

| Code | Model action or operator |
|---|---|
| `RunLoop.LaunchAsync`, the inner `while (i < pending.Count && running.Count < MaxParallelScenarios)` | `Refused`, `Launched`, `LoopEnds` |
| `LaunchAsync`: `refusedBy is not null` then `i++` | `Refused` |
| `LaunchAsync`: `pending.RemoveAt(i)` and `RunOneAsync` | `Launched` |
| `LaunchAsync`: `if (running.Count == 0) break;` | `LoopEnds` |
| `LaunchAsync`: `Task.WhenAny(running.Keys)`, `running.Remove`, `gate.Release(done.Uses)`, where `done` is the `Candidate`, and the outer loop starting again at `i = 0` | `Finishes`, `Released` |
| `ContentionGate.Acquire`, all or nothing under `_lock` | `Launched`, `Take` |
| `ContentionGate.Release` | `Released`, `Give` |
| `ContentionGate.Reduce`, once per scenario before the first scan: one use per type, Exclusive wins over Shared | `Reduced` |
| `ContentionGate.Admits`: capacity 0 is unbounded, 1 is exclusive, N is pooled | `Admits` |
| `ContentionGate.CapacityOf`, read once per token type | `capacity` |

**Sync commit: `84fd82fd`.** At that commit the model was confirmed to describe the code above. To see what changed since then, run `jj diff --from 84fd82fd --to @ -- src/Raun/Scheduling/ContentionGate.cs src/Raun/Running/RunLoop.cs`. Move the sync commit forward only after you have read the covered code at the new commit and confirmed that every row above still matches it.

## Run it

You need Java 11 or later and TLC. TLC is `tla2tools.jar` v1.7.4, at `~/.cache/tlaplus/tla2tools-1.7.4.jar` or at the path in `TLA2TOOLS`. If TLC is missing, the script prints where to get it and the sha256 to check. Downloading TLC is the user's call, so ask before you fetch it.

```sh
bash verification/scenario-admission/check.sh
```

The script checks every rule in one TLC run, on all cores, in about 75 seconds. It prints `HOLDS` for each rule, or `BREAKS` with the first broken rule and its shortest path, or `ERROR`. Each state on the path shows the declared uses, the capacities, `maxPar`, the pending list, the running set and the gate's slots. It exits 0 when every rule holds, 1 when a rule breaks, and 2 when TLC is missing or errored.

Read each result with the `/statechart` skill. Run it on `ScenarioAdmission.tla` with `ScenarioAdmission.cfg`. It tells a broken rule as its shortest path in plain words. As of c1b65889, `/statechart` does not run on Windows, because its script spawns `/bin/sh`. On Windows, read the path that `check.sh` prints against the table above.

The bounds are in `ScenarioAdmission.cfg`: three scenarios, two token types, capacities 0, 1 and 2, and `MaxParallelScenarios` from 1 to 3. Each scenario declares any subset of the six uses of the two types in the two modes.

## Expected result at the sync commit

```
HOLDS  ExclusiveRunsAlone
HOLDS  CapacityHolds
HOLDS  GateMatchesRunning
HOLDS  ParallelismHolds
HOLDS  EndsOnlyWhenAllRan
HOLDS  EveryScenarioRuns
2653630 distinct states found
```

## The writer-preference question

```sh
bash verification/scenario-admission/check.sh --question
```

This asks whether a scenario can start before an earlier scenario that the gate refused. It can, by design, so the command exits 1 and prints the shortest path. Scenario 1 takes a shared use of a token with capacity 1. Scenario 2 wants the same token and is refused. Scenario 3 wants another token and starts ahead of scenario 2.

What this means for the open decision on writer preference: `EveryScenarioRuns` holds without it. A refused scenario can be overtaken, but it cannot wait forever, because the pending list is finite and the loop tries every pending scenario again after each finish. Writer preference would change which scenario goes first. It would not fix a hang, because there is none to fix within these bounds.

## Real bug or modeling error?

When a rule breaks, walk the printed path against the code in the table.

- **Real bug.** Each action on the path is something the code can do in that order. `Acquire` and `Release` each run under the gate's `_lock`, and the loop is a single async flow, so each action is one step in the code. Report it in the code's words. Do not weaken a rule or the model so that it passes, and do not change product code unless the user asks.
- **Modeling error.** Some action on the path does something the code cannot do. For example, it admits a scenario that the code would have refused, or it releases a scenario that the loop has not seen finish. Fix the model so that it matches the code. Then show that the fixed model still breaks on the broken variants under "Able to fail".

## When you change the covered code on purpose

Change the model in the same change. Each action keeps a comment that names the code it stands for. Keep that comment true. Run `check.sh`. Then move the sync commit, and update the expected result above.

## Able to fail

Each rule was seen to break on a scratch copy of the model:

- `ExclusiveRunsAlone` breaks when `Admits` lets an exclusive use in while shared users hold the token. Make the exclusive branch `TRUE`.
- `CapacityHolds` breaks when a pool admits one shared user too many. Use `<=` for `<` in `Admits`.
- `GateMatchesRunning` breaks when the loop does not call `gate.Release`. Leave `held` unchanged in `Released`.
- `ParallelismHolds` breaks when `Launched` ignores `running.Count < MaxParallelScenarios`.
- `EndsOnlyWhenAllRan` breaks when the outer loop does not start again at the first pending scenario. Keep `i` in `Released` in place of `i' = 1`.
- `EveryScenarioRuns` breaks when a refusal does not move on with `i++`. Make `Refused` keep `i`. TLC finds the loop trying the same refused scenario forever.

After a change to the model, repeat one of these breaks in a scratch copy, so that you know the rule can still fail.

## What it does not cover

- Cancellation and the stop signal, which break out of the inner loop, and a mis-declared token, which faults one scenario and removes it from the pending list.
- Faulted or cancelled scenario tasks. The model has every admitted scenario finish normally, and the liveness rule depends on that.
- More than three scenarios or two token types. A larger bound may find a path that these bounds miss.
- The steps inside a scenario, and `maxParallelSteps`.
