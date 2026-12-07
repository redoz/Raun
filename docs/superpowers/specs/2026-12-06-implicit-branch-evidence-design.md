# Evidence for implicit branches

> **Withdrawn 2026-12-07.** See [why](2026-12-07-withdraw-trace-coverage-design.md).

The [branch probe rewriter](2026-12-06-branch-probe-rewriter-design.md) spec owns the implementation. These probes need `RaunBranchProbes=true`.

Measure both entries of an `if` without an `else` in an opt-in trace build. Insert an executable marker inside the taken path and one inside a generated `else`. Keep the original condition, including its variable scope and evaluation order. Map the markers to the two character positions of the `if` keyword in a separate `.raun-edges` symbol document with the original file checksum. This keeps synthetic instructions out of the source coloring. Resolve only exact, verified pairs in the same build. The following statement is not a false-arm probe: either path may reach it.

Also distribute reference-typed ternary and coalescing returns across explicit returns when the conversion is preserved, including `Task<T>` and `ValueTask<T>` methods. For coalescing, capture the left operand once; evaluating it alone is not evidence that it was non-null.
