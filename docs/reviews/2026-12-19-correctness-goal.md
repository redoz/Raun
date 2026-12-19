# Goal: make Raun’s test results trustworthy

Resolve all 15 findings from the review of `18e9f71d` (five high, ten medium).
Start with false passes. A passing result must respect the configured deadlines
and the semantics of supported C#. A coverage claim must follow from the evidence
collected. Cancellation must leave every running operation with an owner.

Work through the priorities below in order. Each checkbox describes an observable
result. Close it with a commit and a repeatable check that would catch the original
defect. For findings based on inspection, reproduce the risk first. If a finding
doesn't hold, record the counterevidence and have it reviewed before closing it.

## P0 — Prevent false passes and unsupported coverage claims

- [x] **H1 · Deadline enforcement.** A body returning after its step or scenario
  deadline cannot pass just because the watchdog hasn't polled yet. Reproduce
  the 1 ms budget / 3 ms body failure with a controlled clock, including completion
  before the next watchdog pass. Test on-time returns, host cancellation, competing
  deadlines and ties. Add `NoLatePass` to the cancellation model: record whether
  the deadline had elapsed **at body return**, then forbid a pass in that case.
  Show the counterexample before the fix and rerun both scheduler models afterward.
- [x] **H2 · Mutable struct locals.** In `PlainCSharpParityTests`, two calls to
  `Counter.Next()` on the same step-output local must yield `1, 2` as in C#.
  If a mutation cannot be supported safely, reject it with a targeted diagnostic
  and document the limitation. Never silently produce `1, 1`.
- [x] **M1 · Empty arrays.** `ScenarioParser.ParseLinqArray` preserves the
  projected element type for an empty range. Verify `int[]` at runtime and
  correct overload selection for empty and nonempty groups.
- [x] **H3 · Coverage across processes.** Collect same-build Microsoft XML
  observations for `&&`, `||`, `?.` and `?:`. Compare processes exercising
  identical and opposite paths. If both observations are partial and cannot
  identify the paths, report unknown. Preserve stronger direct evidence.
  Verify the classification and the user-visible report.

## P1 — Retain ownership and make checks independent

- [x] **H4 · Process preflight.** Cancel the initiating session and hold its
  delegate past the five-second unwind budget. Prove its scoped services remain
  alive until it stops, late faults are observed, and a waiting session cannot
  start a duplicate. Retain bounded supervision for unresponsive work.
- [x] **H5 · Aspire retry.** After failed startup, interrupt the wait for
  `DisposePreviousAsync` by both timeout and cancellation. A third start and
  final shutdown must observe the original disposal task. No replacement starts
  before successful disposal. Check late disposal failure as well as success.
- [x] **M2 · Coverage inventory.** In `CoverageShapeTests`, derive the complete
  expected inventory from fixture markers independently of the analyzer. Check
  exact counts per file and line before comparing outcomes for every run. Show
  that missing, extra and empty inventories fail.
- [x] **M3 · Mutation gate.** In `test/Stryker/check-report.cjs`, check each
  discovery mode against independently specified scenario identities and step
  counts. Reject two reports that both omit the same scenario or step.
- [x] **M4 · Pooled admission.** Replace the 250 ms overlap assumption in
  `RunLoopTests` with controlled scheduling. Demonstrate that two holders can
  enter, a third cannot enter until release, and all four finish. Verify the
  test detects both a bypassed gate and accidental serialization.

## P2 — Preserve meaning and remove avoidable scaling costs

- [x] **M5 · Coverage source rendering.** Eliminate repeated whole-file evidence
  scans in `CoverageSourceBuilder`. Compare work and elapsed time on increasing
  fixture sizes. Preserve source ranges, missed lines and Coverlet adjustments.
- [x] **M6 · Scenario admission.** Remove repeated front-of-list shifts in
  `RunLoop.LaunchAsync`. Measure uncontended and contended runs at increasing
  sizes. Preserve registration order among eligible scenarios, wait attribution
  and capacity limits. Rerun the admission model and runtime tests.
- [x] **M7 · Teardown identity.** Carry the teardown fact through the HTML model
  and TypeScript types. Rename its display label in a fixture and verify that
  graph predecessors and prerequisite explanations remain correct.
- [x] **M8 · Resource declarations.** Share declaration recognition between the
  generator and code fix. Verify agreement for genuine declarations and lookalikes
  with the wrong assembly or generic arity.
- [x] **M9 · Build identity diagnostics.** Distinguish missing symbols, unreadable
  inputs and invalid metadata from a verified build mismatch. Include the affected
  path and actionable cause. Test each diagnostic independently.
- [x] **M10 · Secondary failures.** When a step and teardown both fail, scenario-mode
  MTP output identifies both exceptions and their steps without requiring HTML.
  Preserve the decisive status and verify agreement with HTML and the exit code.

## Definition of done

1. Link each finding to its change and evidence. Follow `AGENTS.md`: behavioural
   tests first, design specs for architectural decisions, and TypeScript for report
   tests. Demonstrate that new browser checks fail against a broken template.
2. Keep the regression cases in CI. Compare generated scenarios with ordinary C#,
   check collector results against independent fixtures, and demonstrate that
   deliberate faults in deadline, admission and discovery logic are detected.
3. Run all three TLA+ models. Record bounds, assumptions, state counts and the
   corresponding runtime tests. Distinguish properties checked in a finite model
   from behaviour verified in the shipping implementation.
4. Pass locked restore, the Release solution build with zero warnings, the full
   solution tests, browser lint, unit and Playwright suites, Aspire integration,
   mutation checks and package-consumption tests. Account for skips and run
   environment-dependent checks in CI. A passing retry alone doesn't close a flake.
5. Repeat the product review against the final revision. Publish the evidence
   for all 15 dispositions, remaining limitations and CI results. Require a passing
   quality gate and no unresolved high or critical findings before declaring success.

## Evidence by finding

The test names below are in the solution unless otherwise noted. The negative
checks used temporary changes or the original broken implementation; those
changes are not part of the fixes.

| Finding | Commit | Repeatable check and observed failure |
|---|---|---|
| H1 | `cc65b245` | `TimeoutOwnershipTests.Completion_checks_deadlines_before_the_next_poll`: six late completions passed before the fix. All seven cases now produce the expected result, including the on-time control. |
| H2 | `dde4a674`, `3574ad07` | `PlainCSharpParityTests`: reject non-readonly struct calls, getters, indexers and nested field mutation with RAUN007. Reading through an interface now preserves the original box, recording `1, 2` instead of `1, 1` and preserving reference identity. |
| H3 | `4a7ecfff` | `CoverageShapeTests`: real XML from four executions of each build. Previously three of four ambiguous previews reported partial. Repeated and opposite partial observations now report unknown; a complete observation still proves coverage. |
| H4 | `1730649d`, `6f871c38` | `ProcessPreflightTests`: the old owner disposed a scoped stream before a held delegate exited; a joiner blocked on synchronous startup. Both regressions now pass, including the late failure and retry. |
| H5 | `148603fd` | `AspireApplicationHostTests`: a timed-out disposal formerly allowed a third start; cancellation lost a late disposal fault. The tests now verify exactly one disposal, retry after success and failure at shutdown. |
| M1 | `dde4a674` | `PlainCSharpParityTests`: an empty projection produced `Object[]` instead of `Int32[]`. Compare both array type and overload choice with ordinary C#. |
| M2 | `4a7ecfff`, `ccbe27da` | `CoverageShapeTests`: replacing the inventory with zero entries or doubling every entry failed at `PathShapes.cs:7` (expected 1, got 0 or 2). Unmarked lines must have zero entries. |
| M3 | `8974ed8a` | `node --test test/Stryker/check-report.test.cjs`: all three new omission/duplication cases failed before the fix; all 18 pass. The independent fixture expects three scenarios and 5, 7 and 5 authored steps. |
| M4 | `5b02a5e1` | `RunLoopTests.Pooled_capacity_caps_concurrent_holders_below_the_degree`: replacing shared claims with no claims admitted `m2` before the marker. Exclusive claims admitted the marker before `m1`. Both mutations failed. |
| M5 | `30c8c9cb` | `CoverageEvidenceTests.Large_file_previews_keep_each_methods_own_evidence`: verifies counts, missed line and path reason on each method. See measurements below. |
| M6 | `5b02a5e1` | `RunLoopTests` (42 cases), admission model and timings below. The cursor preserves first refusal and registration order. |
| M7 | `1a90e2df` | `HtmlReportModelBuilderTests` and `scenario-flow.spec.ts`: using the old `flow.js` via `RAUN_REPORT_TEMPLATE` produced “No prerequisites” for “Release the world”. The fixed panel names the last prerequisite. |
| M8 | `927f1ba1` | `DeclareResourceAccessTests`: three foreign attribute lookalikes, including a generic of the wrong arity, allow the missing return fix. Compiling and reanalyzing the edited document checks agreement. |
| M9 | `0827e276`, `ccbe27da` | `HostedProjectFixtureTests`: missing assembly, locked file, malformed assembly, absent or invalid PDB, another build, absent ID and mixed builds have distinct outcomes. Mixed-build warnings identify excluded evidence. |
| M10 | `dd535af3` | `ScenarioMtpReportSinkTests` previously omitted the cleanup exception. `OutcomeAgreementTests` runs both MTP granularities and checks both HTML errors, failed status and exit code 2. |

### Formal checks and limits

Run `bash verification/scheduler-cancellation/check.sh` and
`bash verification/scenario-admission/check.sh` with TLC 1.7.4.
Before the fix, `NoLatePass` failed in both scheduler models. The shortest
single-step trace was deadline, return, mark complete, finish callbacks,
classify, apply. Recording lateness at return avoids penalizing a later clock tick.

| Model | Distinct states | Scope and implementation checks |
|---|---:|---|
| SchedulerCancellation | 5,505 | One body, host cancellation, step/scenario deadlines and watchdog interleavings. `TimeoutOwnershipTests` exercises the runtime clock and grace period. |
| ScenarioTeardown | 421,922 | A second independent or dependent step and one optional required cleanup. `TeardownTimeoutTests` and `SchedulerGraphPropertyTests` cover runtime execution. |
| ScenarioAdmission | 2,653,630 | Three scenarios, two tokens, capacities 0 (unbounded), 1 and 2, parallelism 1–3. Progress assumes fair scheduling and eventual completion. `RunLoopTests` checks the real admission loop. |

All configured properties held within these bounds. The models do not prove
arbitrary C# equivalence, OS scheduling guarantees or the absence of all races.

### Local scaling observations

Windows, .NET 10 Release. The preview fixture places two measurements per method
in one file. Before/after elapsed milliseconds for 100, 400 and 1,600 previews:
70/67, 51/38 and 1,521/270. Startup and JIT affect the small samples. The index
avoids scanning each file for each method and each line; overlapping long ranges
can still require visiting many entries.

For admission, compare `18e9f71d` to the linked-list implementation with tiered
compilation disabled, four slots, a synchronous empty `RunScenario` and a no-op
sink. Each number is the median of five runs in milliseconds. In the paired case
the first two of every eight registrations claim the same exclusive token.

| Scenarios | Uncontended before/after | Paired before/after |
|---:|---:|---:|
| 4,000 | 11.5 / 9.2 | 10.9 / 9.7 |
| 16,000 | 79.6 / 67.7 | 74.8 / 79.1 |

At 16,000 uncontended admissions this removes 127,992,000 reference shifts.
Elapsed time did not consistently improve under contention. With every scenario
claiming the same exclusive token, 250/500/1,000 scenarios took 1.52/5.98/21.12 ms
before and 1.50/5.47/20.74 ms after. Reconsidering refused candidates remains
quadratic in that extreme; see the [scaling design](../superpowers/specs/2026-12-19-review-scaling-design.md).

### Independent review

The second review started at `0827e276`. It found two additional high-severity
cases: reboxing an interface local and blocking a joiner during synchronous
startup. Both failed in the parity or runtime harness before `3574ad07` and
`6f871c38`. The rerun passed 112 generator parity/body tests and 11 preflight
tests. Review also tightened the unmarked-line check and the missing/mixed-ID
diagnostics (`ccbe27da`, six fixture cases passed), and documented CI output
confidentiality (`3ba8ddba`).

After cross-checking, all seven dimensions cleared the quality gate. No high
or critical findings remain from the review. The principal engineering review
accepted the remaining contention trade-off. This is a review of the tested
contracts, not a proof of correctness for every supported program.

### Local verification of `3ba8ddba`

- Locked restore and Release solution build succeeded with zero warnings and errors.
- `dotnet test Raun.slnx -c Release --no-build --max-parallel-test-modules 4`:
  5,090 passed, 0 failed, 7 skipped. All seven skips were untaken arms in
  AppointmentTests (six switch arms and one conditional). This bounds concurrent
  test executables, not Raun scenario or step concurrency.
- The unrestricted local run timed out during Aspire's `DcpDependencyCheck`
  before API startup. With four concurrent modules the Aspire sample passed
  all 23 nodes. A separate classified XML collection also passed 23/23, and
  Playwright passed all four Aspire checks against that report. The external
  dependency check remains sensitive to host conditions.
- `test/Browser`: lint, type checking, 95 unit tests and 225 Playwright tests
  passed against the current template and a newly generated AppointmentTests report.

### CI and quality gate

[CI on `3ba8ddba`](https://github.com/redoz/Raun/actions/runs/50488971764)
passed all six verification jobs. Linux ran the full solution without the local
module cap (5,090 passed, seven untaken arms); Windows ran the test modules
(4,873 passed, zero skipped). The report job passed 225 sample and four Aspire
browser checks. Both Stryker runs agreed on mutant outcomes with three scenarios
and 17 steps. All three models passed. The package job verified the hashes from
the pack job and ran the isolated consumers (69 passed, ten conditional skips).
Publishing a preview is restricted to pushes to main and was not part of this run.

The review gate passed for all 15 findings. The subsequent style change
`a69f583a` replaces null-coalescing throws with explicit guards, except in
coverage test inputs that deliberately exercise that language construct.
