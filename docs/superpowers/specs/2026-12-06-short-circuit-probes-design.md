# Direct short-circuit evidence

> **Withdrawn 2026-12-07.** See [why](2026-12-07-withdraw-trace-coverage-design.md).

The [branch probe rewriter](2026-12-06-branch-probe-rewriter-design.md) spec owns the implementation. These probes need `RaunBranchProbes=true`.

In trace builds, measure the decision made after the left operand of a built-in boolean `&&` or `||` returns. Record the enter-right or bypass-right edge before evaluating the right operand. If the left operand throws, neither edge is taken. Do not infer this decision from the final boolean result.

Use the existing checksum-verified `.raun-edges` symbol document, with the two columns of the operator denoting enter and bypass respectively. Keep the original lazy operator and its right operand. On the left, emit a conditional that calls the site probe and yields the original boolean literal on each path. The probe always succeeds; using a throw expression for its unreachable alternative lets the compiler retain definite-assignment and null-state information from the original condition. A boolean identity method would erase that information. Neither operand is captured in a delegate.

Leave expression trees, constant contexts and user-defined or dynamically bound operators unchanged. Continue to accept older reports without direct probes.
