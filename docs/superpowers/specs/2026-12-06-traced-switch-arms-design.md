# Switch expression arm coverage

> **Withdrawn 2026-12-07.** See [why](2026-12-07-withdraw-trace-coverage-design.md).

The [branch probe rewriter](2026-12-06-branch-probe-rewriter-design.md) spec owns the implementation. These probes need `RaunBranchProbes=true`.

For switch expressions returned by methods, lower eligible returns to a switch statement in the trace build's intermediate source. Map each selected return (or throw) to the original arm expression. Pattern matching and guards must still execute in source order, on one evaluation of the governing expression. A guard hit is not evidence that the arm was taken.

Start with switches ending in an unguarded discard. Leave non-exhaustive switches alone rather than synthesizing a different unmatched-value exception. Use the existing return conversion checks; avoid changing the governing type via a switch statement's legacy implicit user conversion. Only aggregate exact evidence for distinct arms. A whole-expression sequence point, or a missing arm measurement, cannot stand in for all the arms.
