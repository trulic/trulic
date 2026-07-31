
Trulic (from Truth + Logic) is a domain‑focused specification language for expressing business rules and invariants as executable, verifiable logic.
Trulic is not a general‑purpose programming language. It is designed to implement the domain core / kernel of an application: the part that defines what is valid, what transitions are allowed, and how business decisions are derived from inputs.
Trulic is a Domain-Specific Language (DSL) for modeling domain complexity. Verification blocks are executable assertions that prevent business‑logic drift.
Trulic generates always up to date documentation from the source.

- The repository includes a VS Code syntax-highlighting extension in `vscode-extension/`; keep it up to date with language and grammar changes
- When you add or extend a language construct that's user-visible (a new AST field, declaration kind, or modifier — e.g. `module.IsExtern`), also surface it in (a) the doc emitters in `src/Trulic.Compiler/CodeGen/` (`DocumentationMarkdownEmitter`, `DocumentationJsonEmitter`) and (b) the JSON artifact schema at `docs/spec/doc-artifact.schema.json`. Otherwise the construct ships invisible to anyone reading the generated docs.
- Keep descriptions concise, avoid verbosity
- Do not create examples for everything, prefer fewer examples with better descriptions
- Do not mention older versions or iterations
- Do not mention alternatives that were considered
- Do not create inconsistencies
- Do not review examples for absolute correctness, they are primarily used to show the syntax, capabilities and how to verify.
- Favor a larger PR with some scope expansion over a half-implemented feature plus/or follow-ups. If finishing the job cleanly means pulling in adjacent work (a small refactor, the missing test surface, a related diagnostic), do it in the same PR rather than leaving a trail of "TODO" / "follow-up issue" stubs.
- Dogfooding: use Trulic in the toolchain's own implementation wherever it's possible and makes sense. Pure decision logic — enum-to-enum mappings, decision tables, precedence folds, classification rules — belongs in a `.trulic` module compiled in via the source generator, with thin C# adapters translating vocabulary at the seam; see `src/Trulic.Verification/VerificationPolicy.trulic` + `VerificationStatePolicy.cs` for the pattern. Bootstrap: downstream projects (`Trulic.Verification`, `Trulic.Lsp`, `Trulic.Cli`) compile modules in via the source generator; `Trulic.Compiler`/`Trulic.Runtime`/`Trulic.SourceGenerator` cannot, so their modules ship as a checked-in stage-0 snapshot under `src/Trulic.Compiler/Generated/`, gated by `BootstrapSnapshotTests` and regenerated with `UPDATE_GOLDENS=1` or `trulic compile emit` (ADR-0018; see `src/Trulic.Compiler/Config/ConfigSeverityPolicy.trulic`); compiler-internal modules must avoid `Date`/`Time` fields (netstandard2.0). Every dogfooded module's verify blocks must run in CI at 100% source coverage (see `VerificationPolicyCorpusTests`) and its files stay under the formatting and Trulic-coverage gates, and its rendered docs are committed under `docs/generated/toolchain/` (docs-drift gate). Hot-path vocabulary like the lexer keyword table stays C# — dogfood decisions, not scanning loops.

## Compiler

- The compiler lives in `src/` with these projects:
  - `Trulic.Runtime` — Option, Result, TrulicList, TrulicMap (used by generated code)
  - `Trulic.Compiler` — Lexer, Parser (recursive descent), AST, Analysis, Code Gen, Test Gen
  - `Trulic.SourceGenerator` — IIncrementalGenerator wrapper (must target netstandard2.0)
  - `Trulic.Cli` — Spectre.Console CLI (`compile verify/check/docs`, `lsp`)
  - `Trulic.Lsp` — Language server (definition, hover, completion, document symbols, diagnostics)
  - `Trulic.Compiler.Tests` — Fast unit tests (no file I/O)
  - `Trulic.Compiler.Tests.E2E` — Full pipeline tests on real .trulic files
  - `Trulic.Lsp.Tests` — LSP handler tests against an in-memory workspace
  - `Trulic.Verification` — verify/proof execution: IncrementalDriver, ProofCache, SMT discharge, purity gate
  - `Trulic.Verification.Tests` — verification engine tests
  - `Trulic.Benchmarks` — BenchmarkDotNet with [MemoryDiagnoser]
- `Trulic.Compiler`, `Trulic.Runtime`, and `Trulic.SourceGenerator` target netstandard2.0 (for source generator compatibility); all other projects target net10.0 via `Directory.Build.props`
- Tests blocked on an unimplemented feature are marked `[Fact(Skip = "Requires #NNN: <short reason>")]` with the tracking issue number

## Expression binder (single owner of scope/typing/traversal)

- Expression-level semantics live in `src/Trulic.Compiler/Analysis/` and are consumed — never re-derived — by downstream code (verification generators, future LSP features):
  - `ModuleAnalysis` — name/type resolution over the import closure (field types, alias chains + inherited checks, union/error variant payload indices, poison-on-conflict for ambiguous names)
  - `Binding/CodeRootEnumerator` — every executable code root a declaration lowers, with the entry preconditions the EMITTED code enforces (sequenced for function/alias checks and transition arrows, independent for shape/entity `Validate`)
  - `Binding/ExpressionRootEnumerator` — every expression a module carries: the code roots above PLUS the `verify` / `proof` / `conjecture` rows, `example` assignment values, and `@Tag(…)` arguments
  - `Binding/BoundSites` — the scope/guard-threading walk (let-shadowing, lambda params, match-arm payload bindings, if/match/table-row path narrowing); consumers select node kinds via a predicate, or ask `BindersUnder` for the names the walk binds
  - `Binding/ExpressionTypes` — declared-type resolution for expressions (member paths, arithmetic widening, literals, `.Value` peeling, arm bindings)
  - `Binding/FreeIdentifiers` — the one referenced-names walk (rides on `AstWalk.Children`); `Binding/BoundNames` — the one bound-names walk (which names a module BINDS, over-approximate); `Binding/SelfFieldNormalizer` — the `self.<field>` rewrite; `Binding/MatchBindingShadowRenamer` — the emit-only rename of arm/row bindings that collide with an enclosing C# local (#596)
- **A dotted name is a member path exactly when its head is a value.** The segments alone never say which: `Contact.Email.length` over a field named `Contact` is textually identical to the same path under `import Probe.Contact`. Any consumer resolving a qualified name — the emitter's import-qualifier strip (#593) is the first — must ask `Binding/BoundNames` and decline on a collision. Guessing from segment shape alone re-binds the reference, and the failure is not always loud: a mis-stripped path can land on a static member, compile clean, and silently turn a data-dependent invariant into a constant. Read the BINDER, not the typed scope: `BoundSite.Scope` drops a lambda parameter and any arm binding whose payload type will not resolve — correct for reasoning over declared domains, a wrong "not bound" here.
- **VC roots are not emitted roots.** `CodeRootEnumerator` answers "what does verification generate obligations for" and stops at executable code; the emitters lower far more than that through the same `ExpressionEmitter` as a function body — `verify` rows (`ManifestEmitter`), `example` values (`ShapeEmitter` / `EntityEmitter`), `@Tag(…)` arguments (`CommonEmitter`). An EMIT-TIME consumer that reads VC roots is therefore systematically blind to all of them — which is how a `match` binder inside first a verify input and then an example value became invisible to `BoundNames`, got mistaken for an import qualifier, and flipped a shipped example from `false` to `true` with no diagnostic on either side (#616 review). Ask `ExpressionRootEnumerator` when the question is "what text will be lowered"; ask `CodeRootEnumerator` only when it is "what must be proved".
- Adding an AST node kind requires cases in `AstWalk.Children`, `BoundSites.Visit`, `SelfFieldNormalizer.Normalize`, and `MatchBindingShadowRenamer.Rewrite`; a new declaration kind carrying a specification block also needs a case in `ExpressionRootEnumerator.SpecificationRoots`. `BindingWalkConvergenceTests` (compiler tests) fails until each has one or an allow-list reason — it also pins that `BoundNames` type-tests no expression node kinds of its own — and the corpus sweep in `TableSiteCoverageConvergenceTests` (verification tests) asserts every corpus `table` still yields a VC. Do not add construct-specific traversal, scoping, or typing logic inside a consumer — extend the binder so every consumer inherits the fix.
- **A convergence gate must DERIVE its axis, not enumerate it.** Three successive rounds of the same defect got through gates that asked a question about the AST's shape ("does this node hold a specification block?"), because each new lowered position had to be predicted and hand-added — and the enumeration is exactly what was wrong. `BindingWalkConvergenceTests.EveryAstEdgeAnEmitterLowers_IsReachableFromTheBinderRoots` asks the question of the EMITTERS instead and reads the answer out of their IL: call graph backwards from `ExpressionEmitter`'s lowering entry points, then forwards through the AST-returning helpers those methods delegate to, keeping the property getters that can host an expression, minus everything the binder's traversals live-read. Both sides are reachability, not presence — a private helper the enumerator stopped calling stops counting. When a gate needs manual extension to see a new case, that gate is the next bug.
- **Determine positively, or decline.** An analyzer that cannot type its subject must not guess. Inferring a `match` subject's union from "every visible union whose variants cover the arm names" produced a false positive in one review round and a false negative in the next: two modules differing only in a helper's return type — one total, one not — present identical arm names over identical unions, so no predicate over inferred candidates can separate them, and the rule can only choose which way to be wrong. Skip the check, document the gap, and assert it with a test.

## Parser

- Hand-written recursive-descent parser in `src/Trulic.Compiler/Syntax/Parsing/`: `Parser.cs` (core: cursor, errors, recovery, speculation) plus `Parser.Expressions.cs`, `Parser.Statements.cs`, `Parser.Declarations.cs` partials and `Suggestions.cs` (keyword typo suggestions); operates on `Token` streams produced by the Lexer (not raw chars)
- `TrulicParser` is the public facade: `Parse`/`TryParse`/`ParseModule`, plus single-construct entry points used by tests and tooling (`ParseExpression`, `ParseBlock`, `ParseTypeRef`, `ParseFieldDecl`, ...)
- Error handling: `Expect(...)` records a construct-aware diagnostic (message names the construct and the offending token; `Label`/`Help`/`Expected`/`Found` enrichment) and throws the shared `ParseFailureException`, which unwinds to the nearest recovery loop — declaration, shape-member, or statement level — where the parser synchronizes and continues, so one parse reports every independent error
- Speculation (`Speculate(...)`: position save/restore with diagnostics suppressed) is used only where the grammar is genuinely ambiguous: generic args vs less-than, constructor braces vs block braces, if-statement vs if-expression
- Rendered parser messages are snapshot-locked (`src/Trulic.Compiler.Tests/Diagnostics/MessageSnapshots/` and `samples/bad/expected/`); intentional message changes are accepted by re-running tests with `UPDATE_GOLDENS=1`
- Parsing is no longer the pipeline bottleneck (the recursive-descent parser is 15-35x faster than the previous combinator parser; ~17% of end-to-end compile time on `examples/Shared.trulic`); profile before optimizing — analysis and codegen now dominate

## Testing guidelines

- Every feature or change needs both happy-path and error-path tests
- Error-path tests must verify:
  - The correct diagnostic code is produced (e.g., `TRULIC1001`, `TRULIC2001`)
  - Error messages mention the offending name (type, field, module) so users can locate the issue
  - Error locations (line/column) are populated and accurate
  - All errors are reported, not just the first one
- When code maps an N-state model to an M-state vocabulary (state → outcome, severity → exit code, AST kind → emit form, etc.), assert the full mapping — every input state to its expected output **and** exact counts. Existence assertions like `Assert.Contains("Failed", outcomes)` pass even when an extra state is mis-mapped into the same bucket; prefer `Assert.Equal(N, count_of_X)` or `byOutcome[X] == N`. Also assert cross-element consistency where the format has redundancy (e.g. TRX's per-test `outcome=` must agree with `ResultSummary/Counters`). See `Trx_Summary_Counters_Match_Per_Test_Outcomes` for the pattern.
- Output-producing code (emitters, formatters, the lexer, the parser) must be pinned by the **whole output**, never by non-emptiness or a substring. A test that asserts an emitter "ran" or that its output `Contains` one token leaves every other character free to mutate undetected — this is what drove the ~64% mutation baseline (run #32: String + Statement survivors were ~67% of the total). Pin output by one of: an **exact golden snapshot** (`GoldenFile.AssertMatches` / the `CodegenSnapshotTests` harness — full emitted text, regenerated with `UPDATE_GOLDENS=1`); a **structural dump** (the lexer's token stream and the parser's AST are dumped field-by-field with spans, so a mutation to any kind/value/position fails the golden — see `TokenStreamGoldenTests` and `AstDumpGoldenTests`); a **round-trip** (emit → compile → execute → assert the result, as in `EmittedCodeExecutionTests`); or **schema + targeted semantic assertions** for JSON artifacts (`DocArtifactSchemaTests`). The classification of every output surface and how it is pinned lives in `docs/testing/output-validation-inventory.md`. See that inventory before adding a new output surface.
- New verification-engine tests **assert their fixture is analysis-clean** before feeding it to the component — production aborts on analysis errors before any verify phase runs (`VerifyRunner.cs`), so a parse-only fixture can be a program the pipeline would never verify; note `AnalysisResult.Modules` returns the original ASTs (`ModuleVcGenerator` does its own UFCS rewrite), so the analysis step buys the gate, not a different AST. Each claim family also keeps one pipeline-level fixture (`MatchExhaustivenessPipelineTests` style) — that tier is where #608's two soundness defects surfaced. The class-by-class worklist is `docs/testing/harness-altitude-audit.md`.
- When a component's contract is concurrency or lifecycle (schedulers, pools, cancel/dispose semantics), design a test seam up front: depend on an interface so a gated fake can hold operations mid-flight, then assert cancel-on-edit, dispose-drains, and no-stall deterministically. See `IIncrementalDriver` + `VerificationSchedulerConcurrencyTests`. Without the seam these contracts are untestable and the bugs surface only in review.
- Every shipped surface needs a CI job that builds and runs its tests — including the VS Code extension (`extension.yml`: type-check, unit tests, bundle) and benchmarks (the `--smoke` gate in `dotnet-tests.yml`). A surface CI never exercises is invisible to both tests and reviews.
- **Capture review probes.** When an adversarial review hand-writes a probe module that uncovers a defect (or settles an over-fire question worth pinning), commit it under `probes/` with its `expected.txt` classification in the same PR that files or fixes the issue — `ProbeCorpusTests` sweeps the corpus with turnstile semantics (see `probes/README.md`). Review findings must strengthen the suite, not evaporate with the review.
- **The construct matrix** (`ConstructMatrixTests`, #615) enumerates variant-construct combinations with intent classifications; known disagreements live in `ConstructMatrix/matrix-baseline.txt`, each linked to an issue, asserted in both directions. A new language construct or diagnostic gets matrix cells covering its axes (its legal cells double as the silence corpus below); a bug fix retires its baseline entries. Never delete a mismatching cell to get green — file the issue and baseline it.
- A **new diagnostic also needs a silence corpus**: legal programs it must stay quiet on, committed alongside the fire tests (as matrix legal cells or targeted tests asserting zero diagnostics AND a clean emit-compile). Every over-fire in the TRULIC2097 batch was caught by a reviewer hand-building probe modules; the silence corpus is that check made permanent.
- A **new diagnostic gets no evidence from the corpus** — it holds only code written before the rule, so a byte-identical `compile check`/`compile verify` sweep says nothing about it. TRULIC2097 twice reached the point of merge with a defect behind a clean sweep, because the gated dirs hold 22 `match` sites with zero guarded arms and the rule could not fire on any of them. Targeted tests are the only coverage: write the over-fire cases explicitly (a new non-overridable error that fires on valid code cannot even be suppressed), and prefer emit → Roslyn → execute over an analyzer-level assertion.
- A **verification-outcome flip is owner-level**, and needs a differential test. `Verified` on a newly-typed obligation may mean "typed", not "proved" — pair it with the same fixture narrowed to leave a real hole and assert it reports `Failed`. Changes to `ExpressionTypes` or `CodeRootEnumerator` move VCs and fingerprints for every consumer (`DecisionTableGenerator.ResolveColumn` classifies a column from the declared type; `CodeRootEnumerator` drives VC enumeration), so treat those as owner-level too.
- Doc snippets opt into codegen with an **`emit` fence flag**; the default gate stops at `compile check`, which is how §4.7.6 shipped an example that analysed cleanly and emitted uncompilable C#. Flag any snippet that claims to be a complete module.
- For parser changes: add negative tests in `NegativeParserTests.cs` for invalid syntax the parser should reject (missing semicolons, unclosed braces, malformed declarations)
- For analysis/semantic changes: add tests in the relevant analyzer test class verifying the diagnostic code and message content
- For codegen changes: add tests verifying both the generated output and that invalid inputs are handled
- E2E tests (`Trulic.Compiler.Tests.E2E`) exercise the full pipeline on real `.trulic` files from `examples/` and `stdlib/`:
  - `EndToEndTests` — runs source through Lexer → Parser → SemanticAnalyzer → CSharpEmitter and verifies no errors and non-empty output; also tests cross-module imports and verify/test generation
  - `CodeGenCompilationTests` — feeds emitted C# into Roslyn and asserts it compiles without diagnostics
  - Add E2E tests when: introducing a new language feature end-to-end, adding or modifying an example `.trulic` file, or changing codegen in ways that could produce invalid C#
  - Unit tests cover individual components in isolation; E2E tests catch integration issues across the pipeline (e.g., parser produces AST that the emitter mishandles)

## Running tests and benchmarks

- Requires .NET 10 SDK (`dotnet --version` should show 10.x); if `dotnet` is not on PATH, use the full path (e.g., `/root/.dotnet/dotnet`)
- Unit tests: `dotnet test src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj`
- LSP tests: `dotnet test src/Trulic.Lsp.Tests/Trulic.Lsp.Tests.csproj`
- Verification tests: `dotnet test src/Trulic.Verification.Tests/Trulic.Verification.Tests.csproj`
- E2E tests: `dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj`
- Benchmarks: `dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj -c Release -- --filter '*'`
- BenchmarkDotNet requires `dotnet` on PATH; if installed in a non-standard location, prepend: `PATH="/root/.dotnet:$PATH"`
- Filter specific benchmarks: `--filter '*ParserBenchmarks*'`
- Benchmark smoke gate: `dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj -c Release -- --smoke` — discovers every `[Benchmark]` class, runs each method once, fails on any throw; new benchmark classes are gated automatically

## Build configuration & analyzers

- `EnableNETAnalyzers` + `AnalysisLevel=latest-recommended` is the baseline; the **Security** and **Reliability** categories are escalated to `latest-all` in `src/Directory.Build.props`. `TreatWarningsAsErrors` is on, so a new analyzer finding fails the build (NuGet audit codes NU1901–NU1904 are the deliberate exception — auditing runs but stays a warning).
- NuGet versions are centrally managed in `src/Directory.Packages.props` (`ManagePackageVersionsCentrally`); reference packages without a `Version` attribute. The SDK is pinned in `global.json`.
- Published packages emit Source Link metadata + a `.snupkg` symbol package (configured once in `Directory.Build.props`).

### Diagnostic codes

- Allocate the code **last**, after your final rebase — concurrent PRs collide (twice in one batch). Then confirm `grep -oE '"TRULIC[0-9]+"' src/Trulic.Compiler/Diagnostics/DiagnosticCodes.cs | sort | uniq -d` is empty. Codes the file marks as spare stay spare.
- `DiagnosticCodes.Snapshot.txt` and `docs/diagnostic-codes.md` are **generated** — regenerate with `UPDATE_GOLDENS=1`; hand-editing (including hand-resolving a rebase conflict) fails `ReferenceDoc_MatchesCommittedList`. The table is `| Code | Name |` and carries no prose: explain a forbidden operation in `docs/language-reference.md`, naming the code inline — §3.3.1 does this for TRULIC2093/2094, §3.7.5 for TRULIC2079.
- Band membership is by numeric **range** in `ConfigSeverityPolicy.trulic` (only the deliberately-overridable band-2 codes are named; the rest fall through), so a renumber usually needs no policy change and no bootstrap regeneration — pin it with a test through the dogfooded policy function anyway, since a renumber is exactly the edit that moves a code out of its band unnoticed.

### Analyzer suppressions

- Project-scoped suppressions live in `.editorconfig`, scoped by path, not in per-project `<NoWarn>`:
  - Runtime: CA1716, CA1715 — `Option` and `Result<T, E>` are intentional domain names matching Trulic language constructs
  - Compiler + LSP: CA1305, CA1310, CA1720 — code gen emits C# source text, not locale-sensitive user-facing strings
  - Test/Benchmark projects: CA1707, CA1852, CA1859, CA1861, CA1822, CA2000 — test naming, inline data, xUnit instance methods, and short-lived fixture disposables
  - Repo-wide: CA2007 (no synchronization context in the CLI/LSP/compiler)
- Single-site exceptions are `[SuppressMessage]` attributes with a `Justification` at the code, so the rationale travels with it (e.g. CA5394 in the conjecture sampler, CA2000/CA2025 in the LSP scheduler/pool lifecycle code).
