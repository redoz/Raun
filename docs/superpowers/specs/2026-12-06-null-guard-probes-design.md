# Measuring `ArgumentNullException.ThrowIfNull`

In trace builds, redirect a standalone call to the BCL object overload through a generated, site-specific wrapper with the same argument names, caller-argument-expression and null-state annotations. Evaluate the original arguments at the call site. Inside the wrapper call the BCL helper, recording separate checksum-mapped edges on `ArgumentNullException` and normal return. Rethrow the original exception. An exception while evaluating an argument never enters the wrapper and must not count as a helper throw.

Do not replace the check with a test of the argument: that measures input, not completion. Do not treat ordinary statement coverage as evidence for either outcome. Uninstrumented helpers retain the library/unknown result.
