# Path evidence from Microsoft's collector

- **Date:** 2026-12-07
- **Status:** Implemented.
- **Changes:** the [unified outcomes](2026-10-25-unified-coverage-outcomes-design.md) non-goal of not trusting `covered="yes"`.

## What the numbers mean

The collector measures blocks of IL, not jumps. A source range is `yes` when all its blocks ran, `partial` when some did.
Its Cobertura output gives a percentage per conditional jump: how many of the two blocks after it ran. Both are one
measurement, so for a range with one jump they say the same.

A block can be reached in more than one way, so full marks prove nothing by themselves. After **one** call these already
say `yes`, or 100%: an `if` without `else`, a `??` that used its fallback, a loop, an `||` in an optimized condition, an
arm that awaits, and an optimized `b ? 1 : 0`, which has no jump at all.

## Decision

Keep reading the XML. A branch that is an expression gets an outcome from its range when the range holds no other
construct that can compile to a jump:

- **partial** is partly covered: a block of this expression did not run.
- **yes** is covered only if the compiled method proves it. The range has exactly one conditional jump, each side of it
  starts a block inside the range, and nothing else leads there. Async methods and iterators are left out.

`ModuleIdentity` has already tied the assembly on disk to the measured one, so its IL can be read. Everything else stays
"can't tell". A list of the constructs that can jump decides what "no other" means, and it errs on the side of too many.

`CoverageShapeTests` runs the real collector on a fixture that takes one path, the other, or both, unoptimized and
optimized, and compares the outcomes. An outcome of "covered" after one path fails the test whatever the table says.

When the collector reports one assembly from two processes separately, each can have taken another path. A partial
`?:` is then "can't tell".

## Rejected

- **Cobertura instead of XML.** It separates several decisions in one statement: four more branches of the sample API
  would be partly covered. But it has no columns, no source checksums and no build identity, so Raun would no longer
  notice that it compares with another build, and statements that share a line could not be told apart.
- **Both formats.** The collector writes one per run. Converting a `.coverage` file to Cobertura afterwards gives no
  jumps at all, and the package that reads such files, Microsoft.CodeCoverage.IO, stopped at 17.7.
- **Trusting 100% by shape** (`?:` yes, `if` without `else` no). The same source compiles differently with optimization.
- **Working out several decisions from the XML's block counts.** Possible, but it depends on how the collector cuts
  blocks, which is not documented.
