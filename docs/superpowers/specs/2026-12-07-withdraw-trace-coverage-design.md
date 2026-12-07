# Withdrawing trace coverage and branch probes

- **Date:** 2026-12-07
- **Status:** Implemented. Shipped in 0.3.0-beta.39 only.

Trace coverage showed which test hit a statement. Branch probes rewrote source to tell the paths of a branch apart.
Both are gone, with `Raun.Coverage.Runtime` and `Raun.Coverage.Instrumentation`. Classified branch coverage from
Microsoft's collector and Coverlet stays.

## Why

- **It did not answer its question for ordinary services.** The compiler attributes the statements of a lambda to the
  method that created it. An inline request handler is created at startup, so its hits belonged to startup and never
  to a request. The sample API had to be written with named handlers to show anything.
- **The rewriter broke valid C#.** It compiled a changed copy of the program under test. Each fix narrowed what it
  touched, and it still needed a second compilation of every file to prove that it had done no harm.
- **Every measured service needed a package or a build injection**, a build configuration of its own, a shared
  directory, and for a container an image built for it. A collector needs none of that.

## What stays

The outcomes, the file-oriented review and the explanation of a one-sided `if` need no probes. An expression such as
`?:`, `??` or `&&` has no source range per path in an ordinary build, so its paths are "can't tell" again unless a
collector reports them.

## Withdrawn

[Trace-correlated statement coverage](2026-12-05-trace-correlated-statement-coverage-design.md),
[capture protocol](2026-12-06-statement-capture-protocol-design.md),
[branch probe rewriter](2026-12-06-branch-probe-rewriter-design.md),
[implicit branches](2026-12-06-implicit-branch-evidence-design.md),
[null guards](2026-12-06-null-guard-probes-design.md),
[short-circuit operators](2026-12-06-short-circuit-probes-design.md),
[switch arms](2026-12-06-traced-switch-arms-design.md) and
[ternary arms](2026-12-06-traced-ternary-arms-design.md).
