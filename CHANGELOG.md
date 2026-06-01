# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Added

- **Configurable emit namespaces: `namespace` clause + `namespace_prefix`** (#306, ADR-0006).
  - New optional file-level `namespace Acme.Billing.Domain` clause after the
    `module` header, and a project-wide `namespace_prefix` field in
    `trulic.json` — both supply a *prefix* prepended to the module name to
    form the C# emit namespace (`module Refunds` → `Acme.Billing.Domain.Refunds`).
    The prefix never replaces the module name; file-level wins over json and
    they never stack. Imports, `fulfills`, doc-artifact identity, and
    verification grouping keep using the Trulic module name.
  - Extern modules ignore the json prefix — their bundled `impl "…"` C#
    pins the namespace; only their own file-level clause moves them.
  - New diagnostics: `TRULIC4008` (malformed `namespace_prefix`) and
    `TRULIC2045` (cross-module type-name collision within a shared resolved
    emit namespace, reported at every colliding declaration).
  - The source generator now reads `trulic.json` passed as an `AdditionalFile`,
    and the LSP feeds the discovered `trulic.json` into workspace analysis so
    prefix-induced collisions squiggle in the editor, not just in CI.
  - Doc artifact schema `0.7` → `0.8`: optional `module.emitNamespace`,
    present iff the resolved namespace differs from the module name.
  - VS Code: `namespace` keyword highlighting + `namespace_prefix` in the
    `trulic.json` schema.

- **LSP refactoring suite: References, Rename, Move, Extract** (#267).
  - Workspace-wide symbol graph: every definition and reference with usage
    kinds (type position, value position, in pattern, in with-expression, in
    verify, import, tag application, fulfills). The LSP loads all `.trulic`
    files under the workspace root, so refactors see unopened files.
  - `textDocument/references` plus a custom `trulic/references` request that
    returns usage kinds; the VS Code extension ships a "Trulic References"
    tree view grouped by kind. `fulfills` spec IDs are findable (grouped per
    spec) but never renameable.
  - `textDocument/rename` / `prepareRename` across all modules with conflict
    detection and a refusal vocabulary in the new `TRULIC5xxx` range
    (built-ins, outside-workspace-root definitions, fulfills IDs, conflicts,
    invalid names). Module renames also rename the `.trulic` file
    (capability-gated). Applied renames append to `.trulic/renames.json`
    (schema: `docs/spec/rename-manifest.schema.json`); `trulic init` now
    gitignores `.trulic/`.
  - `trulic.move` executeCommand: moves a top-level declaration (with docs,
    tags, nested examples/verifies) to another or a new module, adjusting
    imports across the workspace; refuses extern targets and import cycles.
  - Extract Type (function check clause -> named type alias with module-wide
    structural matching) and Extract Function (selection -> pure/contextual
    function inferred from capability footprint) via code actions.
  - Snapshot fixture corpus at `samples/refactors/`; 200-module refactoring
    benchmark; usage-guide section "Authoring & Refactoring".

- **Externs are host-implemented, not host-callable — and verified pure** (#307, ADR-0005).
  - `extern module` gains an `impl "…"` clause binding it to its host C#
    implementation file(s), relative to the declaring `.trulic`. The compiler
    emits the wrapper as a `public static partial class` with a partial-method
    declaration per extern; the library author supplies the matching partial
    body, and the C# compiler enforces the binding. A clause on a non-extern
    module is `TRULIC2041`; a clause naming a missing file is `TRULIC3012`.
  - Per-function visibility: a bare `extern` is library-`internal`,
    `public extern` is host-callable.
  - **Purity gate (`TRULIC3011`)** — the verify pipeline ingests the bound C#
    implementations and rejects impure constructs: a curated, embedded
    BannedApiAnalyzers-format denylist (filesystem, network, console, ambient
    clock/locale, randomness, sync-over-async, reflection, interop — matched at
    symbol level for the mixed `System.Security.Cryptography` and `System.IO`
    namespaces) plus a non-symbol complement (`unsafe`/pointer/`stackalloc`/
    `fixed`, mutable static fields). The closed reference set keeps third-party
    calls from resolving. `TRULIC3011` is a fixed-`error` soundness floor — not
    overridable via `trulic.json`.
  - Stdlib `Security`/`Encoding` migrated to the model with pure-BCL companion
    impls; third-party-backed externs (`Argon2id`, `BCrypt`, `MurmurHash3` and
    cousins) trimmed pending the stdlib NuGet-dependency-policy follow-up.
  - Doc artifact schema `0.6` → `0.7`: `module.implPaths` and per-extern
    `function.visibility`.

- **Live verification: instant inner-loop feedback via in-process runner and LSP decorations** (#276).
  - `Trulic.Verification.IncrementalDriver` — warm-state in-process session API
    the LSP scheduler drives. Owns a Roslyn `CSharpCompilation` swapped tree-by-tree
    on edits; consumes pre-parsed `ModuleDecl` deltas from the LSP workspace
    (no double-parsing); publishes one `EntryDescriptor` per verify / proof /
    conjecture carrying tier metadata and the entry's transitive Logic Hash.
  - `Trulic.Lsp.Verification.VerificationScheduler` — tier-aware LSP policy
    seat. Runs Instant-tier entries synchronously, dispatches Fast / Background
    to a bounded worker pool (default `min(8, ProcessorCount - 1)`, configurable
    via `trulic.json`'s `verify.maxParallelSmt`), and cancels in-flight
    discharges whose target's transitive Logic Hash changed on the next edit
    (cancel-by-Logic-Hash-diff). Affected-verify targeting is keyed on #207's
    transitive Logic Hash — the issue body's #42 framing is corrected in the
    resolution comment.
  - `trulic/liveDecorations` custom LSP notification (the single protocol
    extension ADR-0004 introduces) — per-document `(line, column, state)` rows
    carrying the four-state model + Running / Unknown for the pre-result gap.
  - VSCode extension surfaces: inline coloured dots per assertion line
    (green / red / blue / amber by state), CodeLens above each function with
    short state-word form (`verified`, `1 failed`, `running…`,
    `verified · 1 refused`), failure-diagnostic squigglies, and a
    `trulic-verify://` virtual-document side-by-side diff editor for
    failed-assertion `actual` vs `expected` payloads of any size.
  - `Trulic.Verification.WitnessPrettyPrinter` — single rendering of
    `WitnessModel` + `Actual` / `Expected` payloads. Two consumers: the IDE
    diff editor surface and #204 `trulic why`'s terminal output. Resolves
    ADR-0003's deferred pretty-printer question.
  - `trulic.json` gains a `verify.maxParallelSmt` knob; the JSON schema in
    `vscode-extension/schemas/` is updated so editors validate the field
    inline.
  - `Trulic.Benchmarks/LspLiveVerificationBenchmarks` — edit-to-decoration
    round-trip benchmarks against `examples/` + `stdlib/` with canonical edit
    shapes mapping 1:1 to acceptance bullets (affected-targeting,
    cache-hit-only, proof-triggered cold SMT) and per-phase diagnostic
    methods. Reports P50 / P95 percentile columns.
  - See [ADR-0004](docs/adr/0004-live-verification-lsp-integration.md).
- **Proof runner: discharge caching, status & committable sidecar** (#207).
  `compile verify` now caches `proof` / `conjecture` discharge results under
  `.trulic/proof-cache/` (gitignored), keyed by `{logicHash, trulicVersion}`
  (ADR-0002): a cache hit skips re-discharge, so editing one function does not
  re-verify the others. `--no-cache` forces a fresh discharge.
  - **Logic Hash** is now populated on every `VerifyEntry` (was `0UL`): a
    transitive xxHash64 over the normalized AST (locations / comments / spec
    blocks stripped), folded across the name-reference closure and the
    capability-defaults fingerprint, via the new `LogicHasher`.
  - **`compile proof status`** lists cached verification state per claim;
    `--stale` shows entries whose logic has drifted from the cache.
  - **`compile proof export-cache`** writes the committable
    `verify/proof-status.json` sidecar (claim → `{target, claimHash, status}`)
    so the verification claim is diff-reviewable; gate CI with
    `git diff --exit-code`.
  - **`compile verify --fail-on failed,unverified,refused`** chooses which
    states fail the build (default `failed,unverified`).
  - Module-VC caching is deferred until the encoder publishes
    `ConsumedSymbols` for safe per-VC keying (ADR-0003); module VCs
    re-discharge each run. The interactive `proof apply` / `@from-proof`
    counter-example workflow is also deferred to a follow-up.
- **Unified verification runtime** (`Trulic.Verification`, net10.0) — in-process
  executor for verify blocks. Parses, semantic-analyzes, emits C#, compiles
  with Roslyn, loads the resulting assembly, walks each module's
  `__TrulicVerificationManifest`, and reports four-state outcomes
  (`Verified` / `Failed` / `Unverified` / `Refused`) per assertion.
  See [ADR-0002](docs/adr/0002-unified-verification-runtime.md).
- **`trulic compile verify`** — canonical command driving the runtime; exits
  non-zero on compile errors, failed verifications, or unverified outcomes.
- **TRX / JUnit XML exporters** on `compile verify` (`--logger trx`,
  `--logger junit`) for CI integration. Output paths default to
  `trulic-results.trx` / `trulic-results.xml`; override with `--logger-file`.
- **Trulic.Runtime.Verification** namespace: `IVerificationRunContext`,
  `VerifyEntry`, `VerificationContext` (AsyncLocal-backed ambient context
  for branch instrumentation per #42).
- **`BranchSites` enumerator** — shared single source of truth between
  `ComplexityAnalyzer` (for distinct-trace counting) and the emitter (for
  branch instrumentation in future commits). Aligns with `ComputeTCC` by
  construction so the analyzer's required count is always satisfiable.

### Changed (breaking)

- **TRULIC3005 semantic shift**: `InsufficientHappyPathVerification` →
  `InsufficientHappyPathDistinctTraces`. The obligation moved from "count
  verify rows" to "count distinct execution-trace fingerprints" (#42). At
  analyze time the diagnostic fires when the verify-row count is below
  `RequiredDistinctTraces(func)`; the runtime fires it post-execution when
  `distinct(traceHashes) < required`. Migration: functions with redundant
  same-path verify rows must add rows that exercise different paths.
- **xUnit emission removed.** `<TrulicEmitXUnit>` is not introduced. The
  source generator emits only the unified-runtime manifest. CI workflows
  that ran `dotnet test` on emitted xUnit code must switch to
  `trulic compile verify` (optionally with `--logger trx` / `--logger junit`).
  See the [2026-05-27 amendment to ADR-0002](docs/adr/0002-unified-verification-runtime.md).
- **`compile run` removed.** The command now prints a friendly redirect
  pointing at `compile verify` and exits with code 2.

### Removed

- `XUnitTestEmitter.cs` (and the test/snapshot/benchmark code that exercised
  it). Replaced by `ManifestEmitter.cs`.
- `GeneratedTestExecutionTests.cs` — redundant with the unified runtime's
  in-process execution coverage.

## [0.1.0] - 2026-05-21

First public preview.

> **Preview status:** the generated C# ABI, the `Trulic.Runtime` ABI, and the
> `trulic.json` schema may change before v0.2 without a migration path.

### Added

- Trulic language: `pure` / `contextual` functions, `type` / `shape` / `union` /
  `error` / `trait` / `entity` declarations, `check ... rejects` constraints,
  `match` expressions, `with { }` immutable updates, and `table` expressions.
- `verify` blocks — executable assertions compiled into host-language tests.
- Documentation comments (`///`) preserved into generated artifacts; `//`
  comments emitted as side-channel trivia from the lexer.
- Compiler pipeline: Lexer → Parser → semantic analysis → C# code generation,
  with locked diagnostic-code ranges (`TRULIC1xxx`–`TRULIC3xxx`).
- `Trulic.SourceGenerator` — an `IIncrementalGenerator` that compiles `.trulic`
  files at build time.
- `Trulic.Cli` — `compile run` / `compile check`, `init`, and `lsp` commands.
- Language server with diagnostics, go-to-definition, hover, completions, and
  document symbols.
- `Trulic.Runtime` — `Option`, `Result`, `TrulicList`, and `TrulicMap` with a
  pinned public ABI.
- VS Code extension: syntax highlighting and language-server integration.
- Generated, always-current documentation emitted from source.

[Unreleased]: https://github.com/trulic/trulic/compare/v0.1.0...HEAD
[0.1.0]: https://github.com/trulic/trulic/releases/tag/v0.1.0
