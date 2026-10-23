# Compiler implementation guide

Read this before changing compiler semantics, language constructs, dogfooded modules, or build and analyzer configuration. General rules remain in [AGENTS.md](../../AGENTS.md). Paths in code spans are relative to the repository root.

## Compiler

- The compiler lives in `src/` with these projects:
  - `Trulic.Runtime` — Option, Result, TrulicList, TrulicMap (used by generated code)
  - `Trulic.Compiler` — Lexer, Parser (recursive descent), AST, Analysis, Code Gen, Test Gen
  - `Trulic.SourceGenerator` — IIncrementalGenerator wrapper (must target netstandard2.0)
  - `Trulic.Cli` — Spectre.Console CLI (`compile`, `compile fix`, `init`, `lsp`)
  - `Trulic.Lsp` — Language server (definition, hover, completion, document symbols, diagnostics)
  - `Trulic.Compiler.Tests` — Fast unit tests (no file I/O)
  - `Trulic.Compiler.Tests.E2E` — Full pipeline tests on real .trulic files
  - `Trulic.Lsp.Tests` — LSP handler tests against an in-memory workspace
  - `Trulic.Verification.Execution` — the solver-free `verify` execution core: ManifestLoader, VerificationExecutor, the four-state model, `VerificationPolicy.trulic` (ADR-0023). Carries no Z3 and no Roslyn; `VerificationExecutionOutputTests` holds that line
  - `Trulic.Verification` — proof execution on top of it: IncrementalDriver, ProofCache, SMT discharge, purity gate
  - `Trulic.Verification.Tests` — verification engine tests
  - `Trulic.Benchmarks` — BenchmarkDotNet with [MemoryDiagnoser]
- `Trulic.Compiler`, `Trulic.Runtime`, and `Trulic.SourceGenerator` target netstandard2.0 (for source generator compatibility); all other projects target net10.0 via `Directory.Build.props`

## Expression binder (single owner of scope/typing/traversal)

- Expression-level semantics live in `src/Trulic.Compiler/Analysis/` and are consumed — never re-derived — by downstream code (verification generators, future LSP features):
  - `ModuleAnalysis` — name/type resolution over the import closure (field types, alias chains + inherited checks, union/error variant payload indices, poison-on-conflict for ambiguous names)
  - `Binding/CodeRootEnumerator` — every executable code root a declaration lowers, with the entry preconditions the EMITTED code enforces (sequenced for function/alias checks and transition arrows, independent for shape/entity `Validate`)
  - `Binding/ExpressionRootEnumerator` — every expression a module carries: the code roots above PLUS the `verify` rows, `example` assignment values, and `@Tag(…)` arguments. `EmittedRoots` is the same set without the `verify … forall` rows, which no emitter lowers
  - `Binding/BoundSites` — the scope/guard-threading walk (let-shadowing, lambda params, match-arm payload bindings, if/match/table-row path narrowing); consumers select node kinds via a predicate, or ask `BindersUnder` for the names the walk binds
  - `Binding/ExpressionTypes` — declared-type resolution for expressions (member paths, arithmetic widening, literals, `.Value` peeling, arm bindings)
  - `Binding/ResultFlow` — the result-flow walk: the leaves a value's result is one of (each branch of an `if`, arm body of a `match`, row result of a `table`, a block's trailing expression), so a consumer that types a value by the slot it fills types each result by that slot; `Binding/WholeNumberConstants` — the whole-number constants (a literal, its negation, `+`/`-`/`*` over two), folded exactly for the slot owner's range rule and rendered leaf by leaf for the emitter's width spelling; `Binding/ListBuilders` — the values that build a list and take their slot's list type (the `[...]` literal, `List.Repeat`, and an `add` onto a value whose results build one), and the builder leaves a value's result is one of, so the analyzer checks the elements a builder holds against the element the emitter writes
  - `Binding/FreeIdentifiers` — the one referenced-names walk (rides on `AstWalk.Children`); `Binding/BoundNames` — the one bound-names walk (which names a module BINDS, over-approximate); `Binding/SelfFieldNormalizer` — the `self.<field>` rewrite; `Binding/MatchBindingShadowRenamer` — the emit-only rename of arm/row bindings that collide with an enclosing C# local (#596)
  - `Binding/SubjectMemberBindings` — the shared `is { ... }` predicate decision: a subject field outranks a same-named type or enclosing declaration parameter, while a predicate-local binder outranks the field. Manifest rooting and LSP references consume its sites.
- **A dotted name is a member path exactly when its head is a value.** For import-qualifier stripping, ask `Binding/BoundNames` and leave the path unchanged on a collision. Do not infer binding from segment shape or `BoundSite.Scope`: the typed scope omits lambda parameters and arm bindings whose payload type cannot resolve.
- **"Decline on a collision" is only safe when the declining branch is conservative.** `BoundNames` over-approximates bindings and suits qualifier stripping. Call-edge inference needs the precise, scope-threaded `BoundSites`. Check what the decline branch actually returns before choosing a binding source.
- **VC roots are not emitted roots.** Use `ExpressionRootEnumerator` for emit-time consumers, including specification rows, example values, and tag arguments. Use `CodeRootEnumerator` for verification obligations.
- **An emit-time DIAGNOSTIC follows the same boundary.** A rule that replaces a Roslyn error or a run-time throw over lowered text takes `ExpressionRootEnumerator.EmittedRoots`, not the VC roots: its scope is whatever an emitter lowers, so a `verify` row, an `example` value and a `@Tag(…)` argument are in scope and a `verify … forall` row is not (#600). The match rules (TRULIC2049, 2077, 2086, 2087, 2097, 2101, 2102) and the undefined-reference rule (TRULIC2002) read it; `EmissionBoundaryMatchGridTests` crosses the rules against the lowered positions, and `LoweredRootReferenceSilenceTests` holds the scope those positions have. Widening `CodeRootEnumerator` instead would move VC enumeration and therefore proof and trace fingerprints.
- **A pattern is a binder, not a call site.** `AstWalk.Children` includes pattern positions, whose syntax can resemble calls. Consumers of evaluated code use `AstWalk.EvaluatedChildren`. When replacing a traversal, test both newly included and excluded positions.
- **Skipping a pattern is conservative for an EDGE consumer and unsound for a SLOT consumer.** Type-slot consumers use `AstWalk.EvaluatedChildren` for evaluated edges and `Binding/PatternSlots` for patterns. Resolve pattern slots from the subject type, not the pattern head name.
- **A call head is a spelling, not a call ([ADR-0030](../adr/0030-a-call-head-is-a-spelling-not-a-call.md)).** Resolve the declaration in the consuming module and for the specific syntax form. `ImportBindings.QualifiersOf`, selective imports, and `VariantDomains.TypeDeclaringModule` own resolution; `ImportBindingsAgreementTests` checks agreement. Do not use `VariantConstructionAnalyzer.VariantCallResolver` as a general resolver: its emit-time suppression predicate omits qualified-name shadowing and import checks. Use `ModuleAnalysis.CallParameterSlots` for calls and `Binding/PatternSlots` for patterns. Decline only when no declaration answers. Each decline needs a `probes/` entry recording whether analysis-clean input emits compilable C#.
- Adding an AST node kind requires cases in `AstWalk.Children`, `BoundSites.Visit`, `SelfFieldNormalizer.Normalize`, and `MatchBindingShadowRenamer.Rewrite`; a new declaration kind carrying a specification block also needs a case in `ExpressionRootEnumerator.SpecificationRoots`. `BindingWalkConvergenceTests` (compiler tests) fails until each has one or an allow-list reason — it also pins that `BoundNames` and `IntentInferrer` type-test no expression node kinds of their own, and that every derived pattern edge is excluded from the evaluated walk — and the corpus sweep in `TableSiteCoverageConvergenceTests` (verification tests) asserts every corpus `table` still yields a VC. Do not add construct-specific traversal, scoping, or typing logic inside a consumer — extend the binder so every consumer inherits the fix.
- **A convergence gate must DERIVE its axis, not enumerate it.** Derive lowered expression positions from emitter reachability and compare them with live binder traversal. See `BindingWalkConvergenceTests.EveryAstEdgeAnEmitterLowers_IsReachableFromTheBinderRoots`; a helper counts only while reachable.
- **A decline must return nothing.** Returning a declared type or other fallback answer still makes a positive claim.
- **Before widening a syntactic classifier, enumerate what else has that shape.** Test constructs that share the syntax but require different semantics.
- **Changing an owner's contract expires every exception granted under it.** Re-read allow-list reasons when the contract changes. When deleting a fallback, audit the upstream gaps it masked.
- **Determine positively, or decline.** An analyzer that cannot type its subject must not guess. Skip the check, document the gap, and assert it with a test.

## Parser

- Hand-written recursive-descent parser in `src/Trulic.Compiler/Syntax/Parsing/`: `Parser.cs` (core: cursor, errors, recovery, speculation) plus `Parser.Expressions.cs`, `Parser.Statements.cs`, `Parser.Declarations.cs` partials and `Suggestions.cs` (keyword typo suggestions); operates on `Token` streams produced by the Lexer (not raw chars)
- `TrulicParser` is the public facade: `Parse`/`TryParse`/`ParseModule`, plus single-construct entry points used by tests and tooling (`ParseExpression`, `ParseBlock`, `ParseTypeRef`, `ParseFieldDecl`, ...)
- Error handling: `Expect(...)` records a construct-aware diagnostic (message names the construct and the offending token; `Label`/`Help`/`Expected`/`Found` enrichment) and throws the shared `ParseFailureException`, which unwinds to the nearest recovery loop — declaration, shape-member, or statement level — where the parser synchronizes and continues, so one parse reports every independent error
- Speculation (`Speculate(...)`: position save/restore with diagnostics suppressed) is used only where the grammar is genuinely ambiguous: generic args vs less-than, constructor braces vs block braces, if-statement vs if-expression
- Rendered parser messages are snapshot-locked (`src/Trulic.Compiler.Tests/Diagnostics/MessageSnapshots/` and `samples/bad/expected/`); intentional message changes are accepted by re-running tests with `UPDATE_GOLDENS=1`
- Profile before optimizing the parser.

## Dogfooding

- Dogfooding: use Trulic in the toolchain's own implementation wherever it's possible and makes sense. Pure decision logic — enum-to-enum mappings, decision tables, precedence folds, classification rules — belongs in a `.trulic` module compiled in via the source generator, with thin C# adapters translating vocabulary at the seam; see `src/Trulic.Verification.Execution/VerificationPolicy.trulic` + `VerificationStatePolicy.cs` for the pattern. Bootstrap: downstream projects (`Trulic.Verification`, `Trulic.Verification.Execution`, `Trulic.Lsp`, `Trulic.Cli`) compile modules in via the source generator, and each imports `src/Trulic.SourceGenerator/build/Trulic.SourceGenerator.props`, which adds the root `trulic.json` and every `.trulic` file in the project folder (#922); `Trulic.Compiler`/`Trulic.Runtime`/`Trulic.SourceGenerator` cannot, so their modules ship as a checked-in stage-0 snapshot under `src/Trulic.Compiler/Generated/`, gated by `BootstrapSnapshotTests` and regenerated with `UPDATE_GOLDENS=1` (ADR-0018; see `src/Trulic.Compiler/Config/ConfigSeverityPolicy.trulic`); compiler-internal modules must avoid `Date`/`Time` fields (netstandard2.0). The repository root `trulic.json` makes the whole repository one system: a new `.trulic` file anywhere joins it (CLI, generator, LSP and every CI gate) unless an `exclude` glob there drops it, so add a glob for a test fixture or a deliberately broken sample, and remove a glob that no longer matches a file (TRULIC4010). Every dogfooded module's verify blocks must run in CI at 100% source coverage (see `VerificationPolicyCorpusTests`) and its files stay under the formatting and Trulic-coverage gates, and its rendered docs are committed under `docs/generated/` with the rest of the system (the drift step of the `trulic` CI job). Dogfooded modules are also mutation-gated in CI: the `trulic` job in `dotnet-tests.yml` runs `trulic compile --update-baseline`, whose mutation step mutates every declaration whose Logic Hash or rows hash changed against the root `mutation-baseline.json` or that the file does not name, and fails on a survivor (TRULIC3017). A survivor Z3 disproved names the row to add; add it (check its expected side against the rule). A survivor the equivalence check refused may be accepted: run `trulic compile --update-baseline`, write each recorded acceptance's `Reason`, and commit the file. Run `--update-baseline` after any logic or row change, too, and commit the file: the job diffs `mutation-baseline.json` after its build and fails when the committed file is stale. Hot-path vocabulary like the lexer keyword table stays C# — dogfood decisions, not scanning loops.

## Build configuration & analyzers

- `EnableNETAnalyzers` + `AnalysisLevel=latest-recommended` is the baseline; the **Security** and **Reliability** categories are escalated to `latest-all` in `src/Directory.Build.props`. `TreatWarningsAsErrors` is on, so a new analyzer finding fails the build (NuGet audit codes NU1901–NU1904 are the deliberate exception — auditing runs but stays a warning).
- NuGet versions are centrally managed in `src/Directory.Packages.props` (`ManagePackageVersionsCentrally`); reference packages without a `Version` attribute. The SDK is pinned in `global.json`.
- Published packages emit Source Link metadata + a `.snupkg` symbol package (configured once in `Directory.Build.props`).

### Diagnostic codes

- Allocate diagnostic codes **after the final rebase** and check `src/Trulic.Compiler/Diagnostics/DiagnosticCodes.cs` for duplicates. Codes marked spare stay spare.
- `DiagnosticCodes.Snapshot.txt` and `docs/diagnostic-codes.md` are **generated** — regenerate with `UPDATE_GOLDENS=1`; hand-editing (including hand-resolving a rebase conflict) fails `ReferenceDoc_MatchesCommittedList`. The table is `| Code | Name |` and carries no prose: explain a forbidden operation in `docs/language-reference.md`, naming the code inline — §3.3.1 does this for TRULIC2093/2094, §3.7.5 for TRULIC2079.
- Allocate ADR numbers **after the final rebase**. Take the next free number; do not renumber merged ADRs. `AdrNumberingTests` allows gaps and protects references.
- Band membership is by numeric **range** in `ConfigSeverityPolicy.trulic` (only the deliberately-overridable band-2 codes are named; the rest fall through), so a renumber usually needs no policy change and no bootstrap regeneration — pin it with a test through the dogfooded policy function anyway, since a renumber is exactly the edit that moves a code out of its band unnoticed.

### Analyzer suppressions

- Project-scoped suppressions live in `.editorconfig`, scoped by path, not in per-project `<NoWarn>`:
  - Runtime: CA1716, CA1715 — `Option` and `Result<T, E>` are intentional domain names matching Trulic language constructs
  - Compiler + LSP: CA1305, CA1310, CA1720 — code gen emits C# source text, not locale-sensitive user-facing strings
  - Test/Benchmark projects: CA1707, CA1852, CA1861, CA1822, CA2000 — test naming, inline data, xUnit instance methods, and short-lived fixture disposables
  - Benchmarks only, on top of those: CA1859 — the harness measures through interfaces deliberately, which is exactly what that rule objects to
  - Repo-wide: CA2007 (no synchronization context in the CLI/LSP/compiler)
- Single-site exceptions are `[SuppressMessage]` attributes with a `Justification` at the code, so the rationale travels with it (e.g. CA5394 in the sampler, CA2000/CA2025 in the LSP scheduler/pool lifecycle code).
