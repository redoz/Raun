# Explain a branch in terms of its observed paths

Keep the four coverage grades for comparing methods. In the source viewer, explain a one-sided result in the vocabulary of the operation: a condition was true or false, a coalescing expression used its value or its fallback, a guard threw or returned, or a short-circuit expression evaluated or bypassed its right operand. The explanation describes this run, not an invariant of the code.

The analyzer names the two paths when it can match each to independent verified evidence. The viewer renders the corresponding explanation. A partial grade, line color, or positive statement hit alone does not identify a path. Unlabelled collector path counts can remain useful without guessing which count corresponds to which outcome.

Explain ownership separately. A scenario, step, or lifecycle span can establish where a hit occurred; the path outcome describes what the code did. Missing trace context does not establish that work happened outside a scenario. In particular, assigning service startup to preflight just because their times overlap would make concurrent runs misleading.
