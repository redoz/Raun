# Traced ternary returns

> **Withdrawn 2026-12-07.** See [why](2026-12-07-withdraw-trace-coverage-design.md).

The [branch probe rewriter](2026-12-06-branch-probe-rewriter-design.md) spec owns the implementation. These probes need `RaunBranchProbes=true`.

In a `TestCoverage` build, lower eligible expression-bodied method returns into `if`/`else` returns in an intermediate source copy. Let Roslyn instrument the condition and each selected return as separate statements; map their locations to the original expressions. This reuses the bounded, activity-specific compiler payload and the existing checkpoint protocol. No instrumentation belongs in application source.

Only lower a conditional when each leaf already has the method's return type: distributing a return conversion across the arms of a target-typed conditional can change semantics. Skip unsupported contexts rather than changing the code or guessing. Evaluate each condition once, in its original scope (including pattern variables), and only evaluate the chosen arm. Ordinary builds continue to compile the original files.

Collector range colors and aggregate branch scores retain their own provenance. Per-arm hits answer which steps took that arm; absence in a partial capture is not proof of a miss. Whole-run path counts cannot answer that question. An IL rewriter would also need to preserve symbols, signatures, exception regions and the compiler's existing method-row map; source lowering avoids a second binary instrumentation pipeline.
