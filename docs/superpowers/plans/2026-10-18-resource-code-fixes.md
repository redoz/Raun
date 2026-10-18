# Resource authoring code fixes Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [x]`) syntax for tracking.

**Goal:** Provide previewable usage-first resource authoring actions without guessing effects, identities, bindings, or caller values.

**Architecture:** A separate netstandard2.0 MEF-exported editor assembly references Roslyn Workspaces. Core owns semantic normalization through compiler-only ResourceCodeModel; editor providers consume that contract and apply solution edits. Compiler diagnostics drive declaration scaffolding; RAUN036 drives missing-role binding.

**Tech Stack:** C#, Roslyn 5.9, xUnit v3, Microsoft.Testing.Platform, NuGet.

**Spec:** docs/superpowers/specs/2026-10-18-resource-code-fixes-project.md and 2026-10-18-resource-effects-and-links-design.md.

## Global Constraints

- CRUD choices are explicit. Never infer effect from English names.
- Canonical identity includes mapped values, typed keys and supported collections; no parameter-name tie-break.
- Zero candidates must offer signature addition; do not fabricate caller arguments or defaults.
- Preserve correct bindings and raw compositions. No migration fixes.
- Workspaces dependencies remain outside compiler/runtime loads.
- No release, tag, push, new published package, or VSIX.
- Future-contract fixtures are interim evidence; real analyzer and native host validation remain separate gates.

## Review Focus

- Unrelated missing attributes must not acquire Raun actions.
- Generated/metadata declarations and namespace/type collisions must never be overwritten.
- Stale action choices must be recomputed, including parameter and declaration identities.
- Optional/params arguments and caller values must survive signature insertion.
- Multi-role binding must avoid duplicate parameters and competing action declarations.

### Task 1: Editor foundation and explicit action scaffolding

**Files:** Create src/Raun.CodeFixes/{Raun.CodeFixes.csproj,CreateResourceActionCodeFixProvider.cs}; test/Raun.CodeFixes.Test/{Raun.CodeFixes.Test.csproj,CodeFixTestHost.cs,CreateResourceActionTests.cs}; modify Raun.slnx.

**Interfaces:** Consumes compiler CS0246/CS0234 diagnostics in supported return-attribute contexts and built-in Raun action symbols. Produces exported CodeFixProvider with explicit Create/Read/Update/Delete alternatives, no Fix All, suffix-free action declarations in the usage namespace.

- [x] Write tests for each effect, namespace/qualification, unrelated contexts, collisions, generated source and idempotence. Assert applied changes compile and preserve unrelated source.
- [x] Run test project, observe expected missing-provider/action failure.
- [x] Implement minimal provider and semantic edit validation using current document.
- [x] Run test project: all pass with zero warnings.
- [x] Commit foundation with conventional subject and explanatory body.

### Task 2: Nested role scaffolding and canonical identity

**Files:** Create src/Raun.CodeFixes/{CreateResourceRoleCodeFixProvider.cs,ResourceDeclarationEdits.cs}; test/Raun.CodeFixes.Test/CreateResourceRoleTests.cs.

**Interfaces:** Consumes core ResourceCodeModel.TryGetParameter(Compilation,IParameterSymbol,out ResourceParameterInfo?) and TryGetAction(Compilation,INamedTypeSymbol,out ResourceActionInfo?). Produces editable nested marker : ResourceLinkAttribute<TResource,TAction>, chosen by an explicit target-action alternative.

- [x] Write failing tests for self/mapped/key/collection identity, unknown string refusal, target-action choices, deterministic partial insertion, generated/metadata owner refusal and stale/collision safety.
- [x] Observe red tests, implement provider against agreed facade, rerun green.
- [x] Verify generated declarations with real analyzer when core arrives; fixture success alone leaves integration pending.
- [x] Commit green work.

### Task 3: Missing-role binding and signature edits

**Files:** Create src/Raun.CodeFixes/BindResourceRolesCodeFixProvider.cs; test/Raun.CodeFixes.Test/BindResourceRolesTests.cs.

**Interfaces:** Consumes RAUN036, properties Raun.OwnerId, Raun.RoleName, Raun.ExpectedResourceId, Raun.MarkerId, Raun.Source; facade schema and parameter identities. Produces previewable unique batch bindings, incremental named ambiguity choices, and zero-candidate signature additions. No unsafe Fix All.

- [x] Write failing tests for unique mapped/key/collection bindings, explicit multiple choices, preserved existing/raw bindings, no-match parameter/typed-key additions, collision-free names and optional/params/cancellation placement.
- [x] Verify untouched callers retain values and only expected missing-argument diagnostics after signature addition.
- [x] Observe red, implement current-document recomputation and minimal edits, rerun green.
- [x] Run real analyzer assertions and commit.

### Task 4: Packaging and verification

**Files:** Modify src/Raun/Raun.csproj packaging/build-order only; add test/Raun.CodeFixes.Test/EditorPackagingTests.cs and docs/superpowers/plans/2026-10-18-resource-code-fixes-validation.md.

**Interfaces:** Consumes exported provider DLL. Produces Raun NuGet editor asset with private build-order dependency, plus evidence of MEF export, package layout and compiler/runtime dependency isolation.

- [x] Test packaging layout, MEF discovery, absence of runtime Workspaces reference and compiler loading of packaged analyzers.
- [x] Run dotnet pack and isolated packaged-consumer build, inspect results. Do not infer native IDE support from Roslyn unit tests.
- [x] Run dotnet build Raun.slnx (zero warnings) and dotnet test Raun.slnx; record any environment-only sample limitation.
- [x] Request one final independent review, fix material findings with regression tests, record unsupported native IDE checks.
- [x] Commit verified work; report any actual outstanding core dependency rather than marking project complete.

Execution evidence and explicit host/safety limits are recorded in `2026-10-18-resource-code-fixes-validation.md`. Native IDE verification is unavailable; no universal host-support claim is made.
