---
status: accepted
date: 2026-05-27
amended: 2026-12-18
---

# Unified verification runtime

> **Amendment 2026-12-18.** [ADR-0065](0065-evidence-for-each-sampled-assertion.md) defines the verdict when a completed sample misses an assertion.
> The cache also tracks the example inputs and their dependencies.

> **Amendment 2026-12-08 (#1635, #1636, #1638).** The parent process builds
> managed SMT IR (`Trulic.Verification.Smt.Ir`) instead of native
> `Microsoft.Z3.Context` ASTs. `BoundedSolver` attempts an in-process pure-C#
> internal SMT solver (`InternalSmtSolver` + `LinearSimplex`) first for
> supported ground linear, boolean, exact-`Decimal`, and bounded UF fragments,
> and falls back to the reusable Z3 child-process workers for everything else.
> Every internal SAT model is self-validated, `TRULIC_SMT_SOLVER=cross-check`
> verifies internal solver answers directly against Z3, and CI runs that
> cross-check across the verification suite and dogfood gate on `main`. See
> [ADR-0047](0047-internal-smt-solver-and-z3-cross-check.md).

> **Amendment 2026-11-03 (#1247).** Private declarations use the evidence
> obligations in language-reference §6.6.1. A private helper has no own-row
> requirement. Valid caller records can demonstrate its qualified rejection
> kinds.

> **Amendment 2026-11-02 (#302, #1273).** The runtime judges the outcome
> obligation after the rows ran, under the
> [owner and entry-domain rule](../language-reference.md#outcome-owners-and-entry-domains).
> `TRULIC3005` names each untaken outcome at its line
> (`OutcomeObligationTests.OneRowOfATwelveArmMatch_NamesTheElevenArmsNoRowTakes`).
> A `Failed` row is credited by the report and not by the obligation
> (`OutcomeObligationTests.AFailedRow_IsCreditedByTheReport_AndNotByTheObligation`),
> and a row counts in every function it runs.
> The step it replaces, `1 + floor((TCC − 1) / 4)` distinct traces per
> function, is retired: rows that all took one path could meet it, and a
> function whose paths two rows take was asked for three
> (`OutcomeObligationTests.EightIfsAndTwoRowsTakingEverySide_MeetTheObligation`). Cyclomatic
> complexity stays a measure and sets no count (language-reference §6.6.2).
> Each `TRULIC3005` names the row Z3's inputs make, with `___` as its
> expected value, and `trulic compile fix` adds it; the expected value is
> never read from the code.

> **Amendment 2026-10-22 (#922).** CI gates on the build as one required job,
> `trulic`: `trulic compile fix --check`, a cold `trulic compile
> --update-baseline` (no proof cache), then `git diff --exit-code docs/generated
> mutation-baseline.json`, so a stale mutation baseline fails as stale docs do. It replaces the separate
> docs-drift workflow and the CLI steps inside the test jobs. A release runs
> the same job first and attaches the rendered single-page docs. `trulic init`
> writes no CI workflow, since the build is the gate wherever a project runs
> it.

> **Amendment 2026-10-21 (#922).** `trulic compile` is the build: one command
> that analyzes the system, runs every claim, renders the docs and runs the
> mutation step. `compile check`, `compile verify`, `compile docs` and
> `compile emit` are removed, and so are `--fail-on` and `--fail-on-only`: the
> failing set is `verify.failOn` in `trulic.json`. The exporters move from
> `--logger` to `--report trx=<file>` and `--report junit=<file>`. The
> analyze-only fast path this ADR kept in `compile check` lives in the editor
> and the source generator, and the proof cache the language server shares keeps
> the build's verification incremental. The **CLI surface** and **TRX / JUnit
> exporters** sections below are rewritten; the rejected alternatives stay as
> they were decided.

> **Amendment 2026-10-21 (#922).** The `proof` and `conjecture` keywords are
> removed. A universal claim has one spelling, `verify "label" forall (…) [where
> …] { … }`, allowed only on a function's `verify` block. Z3 answers it first.
> Only when Z3 refuses does the sampler answer it, and the refusal still warns
> (`TRULIC3006`). The claim carries `proven`, `sampled(N)`,
> `failed`, `unverified` or `refused`; the language reference §6.9.3 defines
> the states. Below, read "`proof`" as the Z3 tier of a `verify …
> forall` claim and "`conjecture`" as the sampler tier that answers after a Z3
> refusal. The verification kinds are now three: `verify`, `verify … forall`,
> and whole-module VCs. In the state table, `refused` for a claim means Z3
> refused and the sampler could not answer either (for example a raw `String`
> binding); a Z3 refusal the sampler answers is `verified` with the `sampled(N)`
> badge, or `failed`.

> **Amendment 2026-05-27 (post-grilling).** The original ADR committed to keeping
> xUnit emission as an opt-in export format (`<TrulicEmitXUnit>true</TrulicEmitXUnit>`)
> with an equivalence harness as permanent CI gate. A subsequent grilling
> (issue #264) established that under any honest mapping of the four-state model
> to xUnit's binary pass/fail, the export reduces to either a thin shell around
> the runtime (offering no durable value beyond IDE Test Explorer integration)
> or a duplicated implementation that compounds maintenance tax — and either way
> cannot express `proof` / `conjecture` once #200 lands. The amendment **drops
> xUnit emission from the runtime cutover entirely** and replaces its CI-consumer
> role with TRX and JUnit XML exporters on `compile verify`. Test Explorer
> integration is deferred to its own `area: tooling` follow-up. The affected
> sections below (**xUnit export — opt-in via csproj**, **Equivalence harness —
> permanent CI gate**) are superseded by the **xUnit emission — dropped** and
> **TRX / JUnit exporters on `trulic compile`** sections added under Decisions,
> and the related Consequences bullet is rewritten. Bundled #264+#42 PR
> implements the amended decision.

> **Amendment 2026-09-20 (#786).** The cache key's version axis gains the
> toolchain build: `{logicHash, toolchainVersion}`, where `toolchainVersion`
> is the release version plus a fingerprint of the assemblies that decide a
> claim. The original section rejected a per-axis `encoderVersion` because a
> hand-bumped constant invites silent re-trust; the fingerprint is derived
> from assembly MVIDs and cannot be forgotten. The **Cache** section below is
> rewritten.

> **Amendment 2026-09-21 (#716).** The runtime remains the single coordinator,
> but native SMT checks move to reusable child processes. An external watchdog
> can terminate a check that does not reach Z3's internal limit checkpoints.
> The **Project layout**, **CLI surface**, and **SMT discharge bound** sections
> below replace their in-process-only and rlimit-only claims.

> **Amendment 2026-12-15 (#1772, [ADR-0054](0054-net11-csharp15-closed-hierarchies.md)).** The verification runtime, CLI, LSP, testing framework, and consuming .NET projects moved from `net10.0` to `net11.0` (C# 15); `Trulic.Compiler`, `Trulic.Runtime`, `Trulic.SourceGenerator`, and `Trulic.Analyzers` remain `netstandard2.0` for Roslyn host compatibility.

The four verification kinds (`verify`, `proof`, `conjecture`, whole-module VCs) share one **verification runtime** in `Trulic.Verification` (originally `net10.0`, moved to `net11.0` in [ADR-0054](0054-net11-csharp15-closed-hierarchies.md)). It coordinates execution in-process and runs native SMT checks in reusable child processes. It compiles emitted domain code with Roslyn, loads the resulting assembly, executes assertions, dispatches `proof` / module-VC discharge through a `Trulic-AST→Z3` encoder, and reports results as `TRULIC3xxx` diagnostics under a single four-state model (`verified` / `failed` / `unverified` / `refused`). `trulic compile` is the canonical command (#922); `compile run` was removed in the same release as the runtime. TRX and JUnit XML reports of `trulic compile` cover CI-consumer integrations that previously relied on `dotnet test`. This ADR records the substrate; the specific whole-module VC claim catalog (#201) and language-surface details of `proof`/`conjecture` (#200) remain owned by their issues.

## Scope

This ADR covers the v0.2 verification-cluster substrate:

- **#264** — the runtime itself, command-line surface, build integration, exporter policy.
- **#200** — the four-state failure model, narrow SMT tier (linear integer arithmetic, booleans, datatypes, equality on strings), typed Decimal/Rational Real encoding with evidence rules from ADR-0044, Z3-always-bundled packaging, the cache key (see **Cache**, amended 2026-09-20), the recursion ban (no induction), refusal of `conjecture` on raw `String`.
- **#201** — encoder reuse and severity defaults only. The specific catalog of synthesized module-level VCs (rejection completeness, invariant preservation, forbidden-state unreachability per the issue's stated examples) is decided separately on #201 before implementation.

## Decisions

### Branch C — replace xUnit immediately (and, per amendment, drop xUnit emission)

xUnit ceases to be part of the Trulic toolchain. The original Branch C kept xUnit as an opt-in export format; the 2026-05-27 amendment dropped this in favor of TRX/JUnit XML exporters on `trulic compile`. There is no parallel-runtime release-cycle window; the in-process runtime is *the* runtime from the day the cut-over PR lands. Branch B (parallel runtimes during a transition cycle) was rejected as ongoing maintenance tax. Branch A (keep xUnit indefinitely) was rejected as locking in an asymmetry that gets worse with every new verification feature. v0.x's explicit "breaking changes permitted" posture makes Branch C affordable; the user base is small enough that a clean cut-over costs less than dual maintenance.

### Project layout — `Trulic.Verification` (`net11.0`, originally `net10.0`)

A new project hosts the runtime: Roslyn host, the four-state `VerificationResult` record, the Z3 encoder, the cache, and the SMT worker entry point. Referenced by `Trulic.Cli` (for `trulic compile`) and `Trulic.Lsp` (for #276 live verification decorations). A peer test project `Trulic.Verification.Tests` houses the runtime's test suite, including the examples-corpus regression gate (`trulic compile` over `examples/` must stay green). The runtime cannot live in `Trulic.Compiler` or `Trulic.SourceGenerator` — both target netstandard2.0 and must remain native-dep-free, but the runtime needs Z3 native bindings and a modern .NET target (`net11.0` per [ADR-0054](0054-net11-csharp15-closed-hierarchies.md)) to execute emitted user code. The runtime is distinct from `Trulic.Runtime` in purpose: `Trulic.Runtime` is the **ABI** generated code references at the adopter's host; `Trulic.Verification` is **tooling** that compiles, loads, invokes, and discharges that code at build / edit time.

### CLI surface

- `trulic compile` — the build (amended 2026-10-21, #922): analyze, execute every claim through the verification runtime, render the docs, run the mutation step; exits non-zero on `failed` or `unverified`; `refused` is warning-level by default; `trulic.json` overrides the diagnostics, and its `verify.failOn` replaces the failing set (`CONTEXT.md`, `trulic compile`). Locked errors and skipped measurements due to failed or unverified examples still stop the build ([ADR-0009](0009-defects-throw-verified-means-defect-free.md), [ADR-0067](0067-one-verification-standard.md)).
- `compile run` — **removed in the same release.** No alias.
- `compile check`, `compile verify`, `compile docs` and `compile emit` — removed by #922; `trulic compile` is the one build.

`lsp` remains a top-level command. Verification does not become a top-level verb — it is part of the build.

### Build integration — manual

`dotnet build` of an adopter's host project emits domain `.g.cs` (via the source generator) and that is the entire build-time work. Verifications are not executed during `dotnet build`. Editor-time signal comes from the LSP (#276); CI runs `trulic compile` as an explicit step. The MSBuild-target alternative (build-time gating via `<TrulicVerifyOnBuild>`) is deferred to its own ADR — see #294.

### xUnit emission — dropped (amended 2026-05-27)

The source generator does not emit xUnit `[Fact]` files. `Trulic.Compiler/TestGen/XUnitTestEmitter.cs` is deleted alongside the cutover PR. The `<TrulicEmitXUnit>` csproj property is not introduced. Rationale: under the in-process runtime, an xUnit export is either a thin shell delegating to the manifest (offering no durable value past Test Explorer integration, and pulling Z3 native binaries into the adopter's `dotnet test` runtime), or a duplicated implementation that compounds the maintenance tax Branch C set out to eliminate. Either path is foreclosed once #200 lands because `proof` and `conjecture` cannot be expressed as xUnit `[Fact]`s at all. The simpler stance is to commit fully to the runtime and serve the CI-consumer use case directly via exporters.

### TRX / JUnit XML exporters on `trulic compile` (amended 2026-12-18)

A CI publisher can derive success from individual results alone (#1885).
It could show two successful fee examples even when neither caught a change at 20 kg.
We assume that a publisher counts failures and errors, and can ignore a summary or a log.

Both reports include all verification kinds and the checks that determine the [build verdict](../getting-started.md#ci-reports).
A diagnostic that explains a mandatory claim shares its result.
An independent failure gets its own result, even if every example passes.
A separate error identifies a failure of the infrastructure.
Changing an example's result would misstate the evidence. A summary alone could leave the publisher green.

The reports can therefore have more entries than the verification run.
Report entries never supply evidence to the compiler, the guide or the [test surface](0025-test-surface-on-microsoft-testing-platform.md).
No command can guarantee that a publisher sees a new file after an output failure. CI must check the exit code.

### IDE Test Explorer — deferred to follow-up

Adopters who relied on IDE Test Explorer green/red icons must use LSP decorations (#276) until a dedicated Trulic Test Explorer adapter ships under `area: tooling`. The v0.2 changelog flags this gap explicitly.

### Four-state model

Locked by #200's grilling (2026-05-26):

| State | Meaning | Default severity (`verify` / author-`proof` / module-VC) |
|---|---|---|
| `verified` | Runner executed and assertion held | — / — / — |
| `failed` | Runner executed and assertion did not hold | error / error / error |
| `unverified` | Runner timeout, runtime defect inside an assertion body, undischargeable `proof`, or a claim the source declares and the run never answers | error / error / warning |
| `refused` | Encoder or runner deliberately declined (e.g. unsupported quantified Real evidence or an unsampled raw String domain) | warning / warning / warning |

All severities overridable per #194.

A declared claim without a result row contributes `unverified` to the module rollup; `failed` still outranks it (`DocClaimStatusMapTests`). The generated index renders `_[no result]_` when no declared claim has a result row. It renders `_[no claims]_` for a module without claims (`DocumentationMarkdownEmitterTests`).

### Cache — `{logicHash, toolchainVersion}`, shared with #207 (amended 2026-09-20)

The version axis is `<trulicVersion>+<toolchainFingerprint>` (`TrulicVersion.ProofCacheKey`). `trulicVersion` is the release MinVer stamps from the git tag. The fingerprint is a 64-bit XxHash64 over the module version ids of `Trulic.Verification` and its reference closure restricted to `Trulic.*` and `Microsoft.Z3`: the binder and Logic Hash, the runtime the conjecture sampler executes against, the verification policy module, the encoder, and the solver binding (whose native library the package pins by version and hash). The loaded Decimal and BigInteger implementation assemblies also enter the fingerprint, so a runtime numeric implementation change invalidates evidence without rebuilding Trulic. Roslyn stays outside the fingerprint; a Roslyn package bump rebuilds `Trulic.Verification` and moves its MVID. See `ProofCacheTests.ToolchainAssemblies_IncludeTheLoadedNumericImplementation` and the [numeric upgrade gate](../testing/numeric-runtime-upgrade.md). A deterministic compilation keeps its MVID, so a rebuild of the same source in the same configuration and directory keeps the cache warm; a different configuration, checkout directory, or CI path normalization produces a conservative miss, never a false hit. Any code change to the prover drops every entry. The 64-bit width accepts the same collision rate as the claim key.

The original decision (2026-05-27) keyed on `trulicVersion` alone and rejected a separate `z3Version` or `encoderVersion`, because a hand-bumped constant invites silent re-trust: forget the bump and a corrected encoder keeps replaying the old verdict. That reasoning stands; the fingerprint honours it by being derived, not maintained. What changed is the evidence (#786): between releases the version axis is constant and the Logic Hash covers only Trulic source, so `trulic compile` replayed a refusal produced by an encoder build that no longer existed, and a claim cached `Verified` under an encoder later found unsound would have stayed `Verified`. The cost is one re-discharge per toolchain build that changes prover bytes; for an adopter on a released package that is the same one-per-release the original decision accepted. Rejected alternative: MinVer's `+<sha>` build metadata in non-release keys — a dirty tree does not move the sha, and encoder development is exactly the dirty-tree case. Cache directory layout shared with #207's proof cache.

### Z3 always bundled

Single `trulic` package; Z3 native binaries present unconditionally. No `trulic.proof` split, no graceful-degradation mode. This is what makes "the SMT tier is always available" a credible guarantee instead of an aspiration.

### Recursion banned

User-defined recursion in Trulic functions is rejected by semantic analysis. Termination is by-construction for every Trulic function. Cascading consequences: removes structural induction from the discharge table, removes #201's termination-heuristic requirement, removes any need for `decreases` syntax.

### Result format — C# record only for v0.2

`VerificationResult` is a C# record in `Trulic.Verification` with `System.Text.Json` serialization for non-TTY output. No JSON schema file in `docs/spec/` for v0.2. External consumers parse at their own risk through v0.x. Pre-1.0 follow-up #293 pins the schema with the same discipline as `docs/spec/doc-artifact.schema.json` before v1.0 ships.

### Capability defaults — centralized

Default values for `Moment`, `CauseId`, `Seed`, and `Collation` during verification come from a single source in `Trulic.Verification` (`CapabilityDefaults`), enforced by tests in `Trulic.Verification.Tests`. Specific values are documented in `language-reference.md`, not here.

### Source mapping — emitter responsibility

The C# emitter includes source-span metadata in generated code so that runtime failures point at `.trulic` source (file, line, column, function name, block name), never at `.g.cs`. The specific mechanism (attributes on emitted members vs. a sidecar mapping file) is decided in implementation.

## Considered options

### Execution-model branches

| Branch | Description | Why rejected / chosen |
|---|---|---|
| A | Keep xUnit indefinitely; live with the asymmetry | Two formats, two caches, two debugging stories forever — tax that compounds with every verification feature. |
| B | In-process runtime alongside xUnit, default flip after a release cycle of equivalence-harness green | Lower up-front churn but maintains the dual-runtime tax for a release cycle and requires a second cut-over PR. v0.x's breaking-change posture makes the gentler path unnecessary. |
| C ✓ | Replace xUnit immediately; emit-xunit as opt-in from day one | Selected. |

### Project-layout options

Folding the runtime into `Trulic.Cli` (with `Trulic.Lsp` depending on `Trulic.Cli`) was rejected for inverting today's natural dependency direction — Cli and Lsp are peers and should stay peers. Splitting into `Trulic.Verification.Core` + `Trulic.Verification.Smt` was rejected for optimizing a flexibility that #200's grilling already foreclosed (Z3 always bundled, single package).

### CLI-surface options

- A top-level `trulic verify` (as the issue framed it) was rejected for breaking the `compile X` build-output convention (`lsp` is a *project lifecycle* command, not a build output).
- Folding verification into `compile check` was rejected for making `compile check` slow and Z3-dependent — bad for editor-on-save and pre-commit flows where `compile check` is the natural gate.
- Keeping a single `compile run` was rejected for preserving a misleading verb post-Branch-C; `verify` is the honest description.

### Build-integration options

A2 (MSBuild target, default-on) and A3 (MSBuild target, opt-in) were deferred — see #294. Both add Z3 native deps to every adopter's `dotnet build`, raise the build-time SDK floor to net10.0, and require substantial MSBuild authoring; these costs deserve their own design moment, not a side effect of this ADR.

### Result-schema options

A formal JSON schema in `docs/spec/` from day one (mirroring `doc-artifact.schema.json`'s discipline) was rejected for v0.2 — field churn is expected during the four-state model's first deployment, and version-bump-per-change overhead is not worth paying during v0.x. A code-first generated schema was rejected as premature optimization. Pure C# record for v0.2 + pinned schema by v1.0 (#293) is the honest path.

## Consequences

- Adopters' v0.1 `dotnet test`-based CI breaks. Migration path is `trulic compile` (with optional `--report trx=<file>` / `--report junit=<file>` for existing aggregator integrations). The v0.2 changelog calls out the migration prominently; the v0.x preview banner stays.
- IDE Test Explorer integration is unavailable until a dedicated Trulic Test Explorer adapter ships. Adopters bridge the gap with LSP decorations (#276).
- `Trulic.Cli` and `Trulic.Lsp` both gain a transitive dependency on Z3. The installed `trulic` tool grows by Z3's native binary size, one library per runtime identifier over six of them at Microsoft.Z3 5.1.0 ([ADR-0031](0031-solver-package-from-the-upstream-release.md)).
- The analyze-only signal stays cheap and Z3-free in the editor and the source generator; since #922 there is no separate `compile check` command.
- The runtime becomes the convergence point for the v0.2 verification cluster: typed numeric evidence admission (ADR-0044), #42's trace fingerprinting (now bundled into the same PR per the 2026-05-27 grilling), #207's proof discharge + caching, and #276's live LSP feedback all consume or extend the same runtime surface.
- The pre-1.0 schema-pinning debt (#293) is taken on knowingly.
- The MSBuild-integration question (#294) is deferred, not foreclosed.
- `XUnitTestEmitter.cs` and `GeneratedTestExecutionTests.cs` are deleted in the cutover PR. The `Trulic.Compiler/TestGen/` directory shrinks to support code for any future exporters; no test-generation logic remains in `Trulic.Compiler`.

## Open questions deferred to implementation

- **Parallelism model** — recommended approach is parallel execution with results stably sorted by source location (file, line, column) before rendering, for diagnostic stability. Decided in implementation.
- **Debugger attach point** — `trulic compile --debug` is the entry point when specified; specifics deferred until the runtime stabilizes.
- **Conjecture sampling parameters** — seed is fixed per build, derived from the claim and its logic dependencies, independent of example edits; default case count and distribution decided in implementation.
- **SMT discharge bound** — a query that exceeds its bound produces `unverified`. Z3's `rlimit` remains the deterministic work bound, and its timeout remains a 300-second internal backstop. An external 300-second watchdog terminates a child that does not reach either Z3 checkpoint (#716). A watchdog expiry is `TimeoutInDischarge` and stays out of the proof cache. `Trulic.Verification.Smt.SolverBounds` owns all three bounds for every query in the discharge cluster.
- **Source-mapping mechanism** — attributes on emitted members vs. sidecar mapping file. Decided in implementation.
- **Whole-module VC claim catalog (#201)** — what claims the compiler synthesizes (rejection completeness, invariant preservation, forbidden-state unreachability per the issue's stated examples). Decided on #201 before implementation begins.

## Related

- **#264** — primary issue this ADR resolves.
- **#200** — property-based verification surface; the 2026-05-26 grilling locked the four-state model, cache axes, Z3 packaging, recursion ban, narrow SMT tier, Decimal encoding, and string-generator boundary. ADR-0002 inherits these without restating their derivations.
- **#201** — whole-module formal verification; ADR-0002 commits to encoder substrate and severity defaults; #201 owns claim catalog.
- **#207** — proof runner; shares cache directory layout established here.
- **#42** — trace fingerprinting; feeds incremental targeting under the runtime.
- **#268** — the historical Decimal refusal policy, superseded by ADR-0044's typed Decimal/Rational encoding and evidence rules; unsupported cases consume the runtime's `refused` state.
- **#276** — live LSP verification; consumes runtime results directly through the `Trulic.Verification` API.
- **#293** — pre-1.0 follow-up: pin `VerificationResult` schema in `docs/spec/`.
- **#294** — follow-up: revisit MSBuild build-time gating (A2).
- **ADR-0001** — `extern module` discipline; orthogonal v0.2-scoped architectural decision.
