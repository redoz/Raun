# Resource code-fix foundation validation and integration ledger

Status: independent editor foundation implemented; whole authoring project is **not complete**. No package has been published. The core redesign is being implemented separately.

## Verified independent scope

- Separate netstandard2.0 Raun.CodeFixes assembly; compiler/runtime do not reference Workspaces or the editor assembly.
- Exported C# action provider offers explicit Create/Read/Update/Delete choices for unresolved return attributes in step classes. No English-name inference, generated source edits, unsafe Fix All or declaration overwrite.
- Declaration edits compile against a realistic future-contract fixture. Nested roles use the explicitly supplied resource identity and target action; they do not resolve identities themselves.
- Signature-edit primitive adds a selected value or typed-key representation with a role marker, avoids name collisions and inserts before optional/params parameters. Caller expressions retain their values and bindings through named arguments; expanded params values stay in an explicit array. It never supplies the new argument. Ordinary callers retain the expected missing-argument compiler errors.
- Recursive/nested invocation edits, argument comments, other source documents and generated caller refusal have regression tests.
- Actual NuGet package test composes the packaged editor DLL through MEF, checks runtime/generator PE references and nuspec dependencies, restores a consumer with a fresh isolated package cache and source mapping, and builds that consumer with shared compilation disabled. Workspaces/composition DLLs are not shipped; the IDE provides them.

## Evidence

- Baseline f493024: `dotnet build Raun.slnx`: 0 warnings, 0 errors.
- Baseline `dotnet test Raun.slnx --no-build`: 1753 total; 1746 passed; 7 skipped.
- Current `dotnet test --project test/Raun.CodeFixes.Test/Raun.CodeFixes.Test.csproj`: 35 passed, 0 failed, 0 skipped. Includes real pack/consumer/packaged-MEF checks.
- Test-first evidence: no-provider failures before CRUD scaffolding; missing nested marker compilation errors before role edits; signature tests failed before parameter edits; package test failed before editor DLL inclusion. Nested-call/comment and generated-caller regressions also ran red before correction.
- Solution check before review corrections: build 0 warnings/errors; full test 1783 total, 1776 passed, 7 skipped. Independent review found generated-caller rebinding, overload fallback and inconsistent generated-target guards; all reproduced with six red cases and corrected. Focused suite after corrections: 35 passed.

## Core contract agreed with integration owner

`Raun.Generator.ResourceCodeModel` is compiler-only. Its implementation must reuse core normalization rather than copy semantic logic into the editor:

- `TryGetParameter(Compilation, IParameterSymbol, out ResourceParameterInfo?)`.
- `TryGetReturn(Compilation, IMethodSymbol, out ResourceParameterInfo?)`, unwrapping supported Task/ValueTask returns. Existing ResourceKey annotations are parameter-only; plain string returns remain unsupported.
- `TryGetAction(Compilation, INamedTypeSymbol, out ResourceActionInfo?)`.
- Parameter info: ValueType, CanonicalType, IsKey, IsCollection, IsIdentityOnly.
- Action info: AttributeType, Effect (Create/Read/Update/Delete), Roles.
- Role info: OwnerType, MarkerType, Name, ResourceType, CanonicalType, ActionType, IsIdentityOnly.
- `RAUN036`, one diagnostic per missing role on the owner application, with properties `Raun.OwnerId`, `Raun.RoleName`, `Raun.ExpectedResourceId`, `Raun.MarkerId`, `Raun.Source`. Symbol IDs are DocumentationCommentId strings; source is a parameter name or `$return`.

## Required work before claiming project completion

1. Reference the real compiler-only facade. Gate action creation on supported canonical return identity and valid action definitions; offer selected existing domain-action bases. Replace fixture-only assertions with real runtime/analyzer assertions.
2. Implement nested-role provider with explicit target-action choices, canonical DTO/row/key/collection matching, deterministic editable partial insertion and noneditable-owner alternatives. The syntax primitive is already available.
3. Implement RAUN036 binding provider: batch unique matches, explicit parameter choices for ambiguity, preserve existing packaged/raw bindings, zero-candidate signature choices (including identity-only typed keys), and current-document recomputation. Never attach a marker beside a conflicting explicit action.
4. Integrate signature primitive into a previewable action which surfaces affected references. Validate overload/override/partial-method and delegate-reference safety before exposing signature changes broadly. Batch role additions must avoid duplicate or unintended shared parameters.
5. Run real analyzer and generator assertions, full solution checks after core integration, and native IDE host checks where available. This foundation's fixture tests cannot substitute for these gates.

## Explicit limitations and ownership decisions

- Native Visual Studio lightbulb discovery/preview and ReSharper integration have **not** been tested. Roslyn MEF composition plus a compiler consumer build are narrower evidence.
- Existing `RaunRoslynVersion=5.3` packaging/floor comments differ from the centrally pinned Roslyn 5.9 dependencies. Parent owns the coherent floor correction; editor stays beside generator in the same selected directory to avoid splitting selection.
- No VSIX or new published package was introduced. No migration fixes, release, tag or push.
- Future-contract fixtures are confined to the test project. There are no competing production definitions of the core redesign.

