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

- [ ] **H1 · Deadline enforcement.** A body returning after its step or scenario
  deadline cannot pass just because the watchdog hasn't polled yet. Reproduce
  the 1 ms budget / 3 ms body failure with a controlled clock, including completion
  before the next watchdog pass. Test on-time returns, host cancellation, competing
  deadlines and ties. Add `NoLatePass` to the cancellation model: record whether
  the deadline had elapsed **at body return**, then forbid a pass in that case.
  Show the counterexample before the fix and rerun both scheduler models afterward.
- [ ] **H2 · Mutable struct locals.** In `PlainCSharpParityTests`, two calls to
  `Counter.Next()` on the same step-output local must yield `1, 2` as in C#.
  If a mutation cannot be supported safely, reject it with a targeted diagnostic
  and document the limitation. Never silently produce `1, 1`.
- [ ] **M1 · Empty arrays.** `ScenarioParser.ParseLinqArray` preserves the
  projected element type for an empty range. Verify `int[]` at runtime and
  correct overload selection for empty and nonempty groups.
- [ ] **H3 · Coverage across processes.** Collect same-build Microsoft XML
  observations for `&&`, `||`, `?.` and `?:`. Compare processes exercising
  identical and opposite paths. If both observations are partial and cannot
  identify the paths, report unknown. Preserve stronger direct evidence.
  Verify the classification and the user-visible report.

## P1 — Retain ownership and make checks independent

- [ ] **H4 · Process preflight.** Cancel the initiating session and hold its
  delegate past the five-second unwind budget. Prove its scoped services remain
  alive until it stops, late faults are observed, and a waiting session cannot
  start a duplicate. Retain bounded supervision for unresponsive work.
- [ ] **H5 · Aspire retry.** After failed startup, interrupt the wait for
  `DisposePreviousAsync` by both timeout and cancellation. A third start and
  final shutdown must observe the original disposal task. No replacement starts
  before successful disposal. Check late disposal failure as well as success.
- [ ] **M2 · Coverage inventory.** In `CoverageShapeTests`, derive the complete
  expected inventory from fixture markers independently of the analyzer. Check
  exact counts per file and line before comparing outcomes for every run. Show
  that missing, extra and empty inventories fail.
- [ ] **M3 · Mutation gate.** In `test/Stryker/check-report.cjs`, check each
  discovery mode against independently specified scenario identities and step
  counts. Reject two reports that both omit the same scenario or step.
- [ ] **M4 · Pooled admission.** Replace the 250 ms overlap assumption in
  `RunLoopTests` with controlled scheduling. Demonstrate that two holders can
  enter, a third cannot enter until release, and all four finish. Verify the
  test detects both a bypassed gate and accidental serialization.

## P2 — Preserve meaning and remove avoidable scaling costs

- [ ] **M5 · Coverage source rendering.** Eliminate repeated whole-file evidence
  scans in `CoverageSourceBuilder`. Compare work and elapsed time on increasing
  fixture sizes. Preserve source ranges, missed lines and Coverlet adjustments.
- [ ] **M6 · Scenario admission.** Remove repeated front-of-list shifts in
  `RunLoop.LaunchAsync`. Measure uncontended and contended runs at increasing
  sizes. Preserve registration order among eligible scenarios, wait attribution
  and capacity limits. Rerun the admission model and runtime tests.
- [ ] **M7 · Teardown identity.** Carry the teardown fact through the HTML model
  and TypeScript types. Rename its display label in a fixture and verify that
  graph predecessors and prerequisite explanations remain correct.
- [ ] **M8 · Resource declarations.** Share declaration recognition between the
  generator and code fix. Verify agreement for genuine declarations and lookalikes
  with the wrong assembly or generic arity.
- [ ] **M9 · Build identity diagnostics.** Distinguish missing symbols, unreadable
  inputs and invalid metadata from a verified build mismatch. Include the affected
  path and actionable cause. Test each diagnostic independently.
- [ ] **M10 · Secondary failures.** When a step and teardown both fail, scenario-mode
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
