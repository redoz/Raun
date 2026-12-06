# Bounded teardown callbacks

Date: 2026-10-14
Status: implemented, reviewed, and released in v0.3.0-beta.21
Scope: staff-review finding 3. Findings 4–6 stay open.

## Approved behavior

Each selected cleanup callback gets an independent 60-second deadline, then its own cancellation token
is requested. The existing cancellation grace defaults to another 60 seconds. If the callback and its
cancellation handlers stop during grace, teardown records a callback-specific TimeoutException and
continues in the existing reverse dependency/registration order. Later callbacks get fresh tokens;
a previously cancelled scenario or callback does not suppress required cleanup. Optional callbacks
still follow Run.Always, Run.OnSuccess, and Run.Never. Throwing cleanups still allow subsequent cleanup.

If cleanup or its cancellation callbacks survive grace, the same independent watchdog forcibly kills
the entire host. Cleanup never advances and scope/resource ownership never releases while a callback
is alive. Arm supervision before invoking the delegate, including synchronous work. Deadlines/grace
use real time, including simulated scenario timing. For N selected registrations that return within
grace, total cleanup is bounded by N times (callback deadline + grace), excluding observer/reporting
and disposal work outside callback execution. A fatal stop may leave cleanup and reports incomplete.

## Amendment, 2026-12-06: scope disposal is bounded too

Disposing the scenario's service scope had no deadline of its own. A scoped service whose disposal
never returned held the run forever: cancelling the run and `--timeout` both wait for running scenarios.
The owner reopened that decision. Disposal now runs under the same deadline as one cleanup and the same
grace, for scenarios, preflight and the scopes of skipped scenarios. Disposal takes no token, so nothing
asks it to stop. Raun still waits for it, and admission is released only after it ends. Disposal that ends
during grace fails the run with a TimeoutException naming the scenario. Disposal that outlasts grace
terminates the host, after reports got their bounded chance to be written.

A disposal fault belongs to its scenario. A preflight scope that cannot be disposed fails the run, and the
scenarios still run: the environment they need is up.

Rejected:

- Abandon the disposal and go on: a later scenario could be admitted to a resource the old scope still uses.
- A separate option for the disposal deadline: one more number to tune for the same kind of work.
- Cut disposal short when the run is cancelled: cancellation does not shorten cleanups either, and a
  disposal interrupted by a kill leaks what it was releasing.

## Amendment, 2026-12-06: cleanups registered by cleanups

A cleanup registered from inside a cleanup was dropped without a word, also a required one. It now runs
as soon as the cleanup that registered it has ended, under the same policy, with a deadline of its own.
A chain of cleanups registering cleanups stops at 16: the next registration throws and fails its cleanup,
so the number of callbacks, and with it the time teardown can take, stays finite. A registration after
teardown ended throws.

Rejected: throwing on every nested registration. By the time a helper registers the cleanup, the thing it
created exists, so refusing the registration is what would leak it.

## Implementation boundary

Reuse CancellationWatchdog with an independent teardown lifetime and no link to the cancelled scenario
token. Keep a separate immutable context view per callback, sharing the teardown node's output,
resource effects, formatting, scenario metadata, clock, and activity. This prevents a captured old
context from observing the next callback's token. Ambient Current is the same context handed to the
callback. Collect all output on the single teardown node, without duplicating resource observers.

Expose cleanupTimeout on ScenarioScheduler and RunLoop, defaulting to 60 seconds. Add the MTP run option
--cleanup-timeout-ms. Require finite positive timeouts within Int32.MaxValue milliseconds; do not allow
an unbounded cleanup override. CLI resolution uses the runtime default as its single authority.
Callback diagnostics identify registration sequence and registering step, including multiple
registrations from one step. Preserve existing successful cleanup logs and rich message snapshots.

## Alternatives

- One overall teardown deadline: rejected for this fix. The existing design requires independent
  bounded callbacks; a single cancelled token would prevent later required cleanup from getting a
  fair attempt. Per-callback budgets bound a finite registration set while preserving that contract.
- Use the already cancelled scenario token: rejected; required cleanup is needed after cancellation.
- Abandon callbacks on timeout: rejected; recreates finding 2's scope and resource ownership race.
- Mutate one context's token between callbacks: rejected; a captured old context would silently start
  pointing at a different callback's token.
- Duplicate teardown nodes/report schema: unnecessary; callback-specific failures fit existing logs
  and the teardown aggregate exception.

## Verification

Tests first: fresh independent tokens; cooperative callback cancellation with subsequent required
cleanup; cancellation-ignoring callback held during grace with no successor cleanup or scenario return;
callback-handler draining; success/throw/order/policy behavior; rich output and ambient-context sharing;
required cleanup after scenario timeout/host cancellation; runtime/CLI defaults, overrides, and invalid
values. Use existing child-host fixture to prove async, synchronous, and cancellation-handler hangs
terminate without running subsequent cleanup, with entry markers and CI-safe startup budgets. Real
scope/admission tests prove ownership during cleanup grace. Final gate: zero-warning solution build,
full tests, report checks, fresh review, green hosted CI, then the next beta and saved-review resolution.

Local verification: 1,406 passed, 5 skipped, 0 failed (1,411 total); zero-warning Release solution
build; 73 report checks; all four packages packed. The 26 added cases cover runtime deadlines,
CLI configuration, and child-process termination. Staff review found no material blockers.

Hosted CI 38615622457 and release 38616221469 passed for implementation commit 71d1dae.
All four beta.21 packages were published; NuGet indexing was pending at the immediate check.
Finding 3 is checked off in the saved staff review. Findings 4–6 remain open.
