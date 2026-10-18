# Resource code-fix validation and integration ledger

Status: the Roslyn authoring implementation is integrated with the core CRUD/link model and uses normal project references. Native IDE host validation remains unperformed. No package has been published.

## Implemented behavior

- Separate netstandard2.0 `Raun.CodeFixes` assembly exports three C# providers. Compiler/runtime dependencies exclude Workspaces and the editor assembly.
- Unresolved return attributes offer explicit Create/Read/Update/Delete choices and valid accessible domain-action bases, including referenced domain assemblies. Generated action names are suffix-free. No effect is inferred from English names.
- Unresolved nested roles use core canonical identity for values, mapped DTO/rows, typed keys and supported collections. Target actions are explicit choices. Source partial classes use the first editable declaration by path/span. Proposed declarations are checked for compiler-error changes and valid core metadata.
- RAUN036 offers a batch for unique compatible parameters and named choices for ambiguous candidates. Shared candidates across roles do not receive an automatic tie-break. Existing packaged and raw bindings are preserved; an existing explicit action receives a raw link instead of a competing action marker.
- Zero candidates offer a typed parameter with the declared representation and role marker, or a string plus ResourceKey metadata for identity-only resources. Names avoid collisions. Required parameters precede optional parameters, params arrays and a trailing cancellation token.
- Signature actions surface reference counts. Existing positional arguments become named arguments while retaining expressions and comments; expanded params values remain in an explicit array. The fix never supplies the new argument. Missing arguments remain ordinary compiler errors for the user to resolve.
- Signature changes refuse generated references, unsupported method-group references, overload redirection, virtual/override/abstract/partial methods and interface implementations. Harmless nameof references are retained.
- Saved actions recompute current semantic state; changed originating text refuses stale application. Cross-document mapping changes are covered. Fix All is disabled for all providers.

## Shared core contract

Core commit `3537a48f48bc4db06d95f2aaac9c376cc564a329` was cherry-picked here as `bc87e17`. No temporary DLL references or binaries are committed. The editor consumes `Raun.Generator.ResourceCodeModel`:

- `TryGetParameter(Compilation, IParameterSymbol, out ResourceParameterInfo?)` and `TryGetReturn(Compilation, IMethodSymbol, out ResourceParameterInfo?)`.
- `TryGetAction(Compilation, INamedTypeSymbol, out ResourceActionInfo?)`.
- `GetParameterAction(Compilation, IParameterSymbol, out ResourceActionInfo?)`, returning None, Valid or Invalid, preserves existing normalized effects.
- Parameter fields: ValueType, CanonicalType, IsKey, IsCollection, IsIdentityOnly.
- Action fields: AttributeType, Effect and Roles. Role fields: OwnerType, MarkerType, Name, ResourceType, CanonicalType, ActionType and IsIdentityOnly.
- RAUN036 properties: Raun.OwnerId, Raun.RoleName, Raun.ExpectedResourceId, Raun.MarkerId and Raun.Source. IDs are DocumentationCommentId strings; source is a parameter name or `$return`.

Core normalization owns identity, mappings, action validity and missing bindings. The editor runs the real analyzer when recomputing missing roles; it does not maintain a second semantic resolver.

## Packaging proof

The package test performs a real pack, composes the packaged editor exports through MEF, checks package asset paths and PE/nuspec references, restores a consumer into a fresh isolated package cache, and builds with shared compilation disabled. A valid nested-role consumer compiles; removing its binding produces RAUN036 from the packaged analyzer without CS8032 load failures. Workspaces and composition DLLs are not shipped and do not appear in runtime dependency output.

This proves Roslyn composition and compiler isolation for the tested host. It does not establish Visual Studio or ReSharper lightbulb discovery, preview or application.

## Verification evidence

- Baseline f493024: solution build 0 warnings/errors; 1753 tests, 1746 passed, 7 skipped.
- Foundation commits: `c23f3e6` and `b568c90`. Foundation solution check: 1783 total, 1776 passed, 7 skipped; focused suite after its review corrections: 35 passed.
- Core-backed focused suite: 68 passed before the additional metadata-owner binding assertion. Includes compiler/analyzer assertions and real NuGet packaging/consumer checks.
- Integrated `dotnet build Raun.slnx`: 0 warnings, 0 errors.
- Integrated `dotnet test Raun.slnx --no-build`: 1821 total, 1814 passed, 7 expected skips, 0 failed (92 seconds), including Appointment and Aspire samples.
- Test-first regressions cover earlier caller edits moving the target method, cross-document mappings making a saved choice unique, unsupported marker constructors/accessibility, method-group overload fallback, interface implementation signatures and trailing cancellation-token placement. Each failed before correction.
- Independent review examined the foundation and combined providers. Material findings received behavioral regression tests and fixes; final follow-up verdict: sound with the documented refusal boundaries; no remaining blocking findings.

## Explicit boundaries

- Native Visual Studio and ReSharper host validation has not been performed. No VSIX or separate editor package was introduced.
- A missing role on a metadata-only/generated owner is refused: raw Link cannot add an absent schema role. The core owner approved this safety boundary instead of implicitly deriving and retargeting an action. A user-owned derived action can be authored explicitly. Existing declared metadata-owner roles are supported.
- Unknown runtime-fluent mappings and opaque strings are not guessed. Plain string returns lack typed-key metadata and are unsupported.
- Existing correct role bindings exclude that parameter from automatic reuse for another missing role. Additional zero-candidate roles receive separate parameter proposals.
- Unsafe signature shapes are refused rather than fabricated. Caller arguments, domain setup and external API changes remain the user's responsibility.
- `RaunRoslynVersion=5.3` package-folder/floor comments differ from centrally pinned Roslyn 5.9 dependencies. The integration owner owns the coherent floor correction; editor and generator deliberately remain together in the existing selected directory.
- No migration fixes, release, tag, push or publication. Primitive syntax tests retain isolated fixture definitions; provider tests use the real runtime, facade and analyzer.
