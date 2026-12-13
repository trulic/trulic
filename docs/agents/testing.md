# Testing guide

Read the relevant sections before adding tests, diagnostics, output surfaces, probes, or benchmarks. General test and investigation policies remain in [AGENTS.md](../../AGENTS.md#testing-guidelines). Paths in code spans are relative to the repository root.

## Output validation

- Output-producing code must be pinned by the **whole output**, never only non-emptiness or a substring. Use an exact golden (`GoldenFile.AssertMatches` / `CodegenSnapshotTests`), a structural dump (`TokenStreamGoldenTests` / `AstDumpGoldenTests`), emit-compile-execute assertions (`EmittedCodeExecutionTests`), or schema validation plus semantic assertions for JSON (`DocArtifactSchemaTests`).
- **State the property. Keep a golden only where the property cannot be stated.** Prefer assertions for width, indentation, whitespace, final newlines, idempotence, and round-trip equality. Before retaining a golden over about 500 lines, render at its pinned width and identify in the PR which characters only that golden checks. Review regenerated output; `UPDATE_GOLDENS=1` accepts current behavior.

## Verification fixtures

- New verification-engine tests **assert their fixture is analysis-clean** before invoking the component, as production does in `VerifyRunner.cs`. `AnalysisResult.Modules` retains the original ASTs; `ModuleVcGenerator` binds the IR over each written module itself through `EngineModules.Bind`, with no rewrite, so a direct encoder test binds its fixture the same way and hands the encoder that `BoundModule` (`Hir`). A test that hands a bound-node component a written node it built binds it through that module first (`BoundModule.Bind`, `BindPattern`), as `EngineModulesTests` does for `Smt/WrittenCases`. A typed IR form of an analysis that still has a written form is held to it over every workspace module, as `TypedOwnerParityTests` holds the owner and site analyses the outcome rules read. On a case-insensitive file system the `coverage/` entry of `.gitignore` also matches `src/**/Coverage/`, so a new file there needs `git add -f`. Each claim family also needs a pipeline-level fixture, as in `MatchExhaustivenessPipelineTests`.
- A **verification-outcome flip is owner-level**, and needs a differential test. `Verified` on a newly-typed obligation may mean "typed", not "proved" — pair it with the same fixture narrowed to leave a real hole and assert it reports `Failed`. Changes to the typing pass (`HirTyping`) or `CodeRootEnumerator` move VCs and fingerprints for every consumer (`DecisionTableGenerator.ResolveColumn` classifies a column from the declared type; `CodeRootEnumerator` drives VC enumeration), so treat those as owner-level too.

## Test matrices

- **A derived grid may carry its baseline as RULES rather than an enumeration, under three conditions.** First, the fallthrough follows the owner: when the language checks a restriction, default to clean and list refusals; when only the host checks it, list accepted combinations and default to broken. Switch to the refusal form when the language gains the check, and explain each table's form in the PR. Second, store issue numbers as data and assert that every non-clean cell resolves to an issue. Third, assert exact per-family counts so population changes cannot pass silently. See `OperandTypeGridTests`. Explain that retirement edits rules and counts, unlike deleting entries from `ConstructMatrix/matrix-baseline.txt`.
- **The largest grids are sampled on a pull request** (`GridSample`). CI sets `TRULIC_GRIDS=sampled` on a pull-request run and `full` on main, so every cell still runs on each merge; a local run is full unless you set it. A sampled grid declares its axes: the core (the columns the rule is a function of, such as a kind and member or an operand pair) stays crossed in full, and each other column is a context that meets every core value and every other context value at least once. `GridSampleTests` pins each sample's size and checks it keeps every pair. Sample only grids whose rows compile or run code: analysis-only grids are cheap, and pairwise sampling of their operand feeds lost a real interaction (`IntegerRangeAnalyzer` mirroring a literal on the left).
- **The construct matrix** (`ConstructMatrixTests`, #615) enumerates variant-construct combinations with intent classifications; known disagreements live in `ConstructMatrix/matrix-baseline.txt`, each linked to an issue, asserted in both directions. A new language construct or diagnostic gets matrix cells covering its axes (its legal cells double as the silence coverage under **Probes and diagnostics**); a bug fix retires its baseline entries. Never delete a mismatching cell to get green — file the issue and baseline it.

## Probes and diagnostics

- Error-path tests must verify:
  - The correct diagnostic code is produced (e.g., `TRULIC1001`, `TRULIC2001`)
  - Error messages mention the offending name (type, field, module) so users can locate the issue
  - Error locations (line/column) are populated and accurate
  - All errors are reported, not just the first one
- A **new diagnostic needs explicit fire and silence coverage**. Existing tests count when they demonstrably exercise the rule; a clean corpus run alone does not establish coverage. Add cases for uncovered behavior. Silence cases must assert zero diagnostics and a clean emit-compile; prefer emit → Roslyn → execute over analyzer-only assertions.
- **Capture review probes.** Commit probes that expose a defect or settle an over-fire question under `src/Trulic.Compiler.Tests.E2E/probes/`, with `expected.txt`, in the PR that files or fixes the issue. See `ProbeCorpusTests` and `probes/README.md`.
- For permanent coverage, use `examples/` or matrix cells for legal programs, `samples/bad/` with expected diagnostics for must-fail programs, and `src/Trulic.Compiler.Tests.E2E/probes/` with `expected.txt` for edge cases. Keep reusable performance harnesses in `Trulic.Benchmarks`, covered by the smoke gate, and record measurements in the consuming ADR or PR. Do not commit raw harness code that neither compiles nor runs under a gate.

## Pipeline tests

- For parser changes: add negative tests in `NegativeParserTests.cs` for invalid syntax the parser should reject (missing semicolons, unclosed braces, malformed declarations)
- For analysis/semantic changes: add tests in the relevant analyzer test class verifying the diagnostic code and message content
- For codegen changes: add tests verifying both the generated output and that invalid inputs are handled
- E2E tests (`Trulic.Compiler.Tests.E2E`) exercise the full pipeline on real `.trulic` files from `examples/` and `stdlib/`:
  - `EndToEndTests` — runs source through Lexer → Parser → SemanticAnalyzer → CSharpEmitter and verifies no errors and non-empty output; also tests cross-module imports and verify/test generation
  - `CodeGenCompilationTests` — feeds emitted C# into Roslyn and asserts it compiles without diagnostics
  - Add E2E tests when: introducing a new language feature end-to-end, adding or modifying an example `.trulic` file, or changing codegen in ways that could produce invalid C#
  - Unit tests cover individual components in isolation; E2E tests catch integration issues across the pipeline (e.g., parser produces AST that the emitter mishandles)

## Running tests and benchmarks

Follow the [test execution rules](../../AGENTS.md#running-tests-and-benchmarks) for SDK requirements, run selection, and result checks.

- `Trulic.Verification.Tests` applies its own `.runsettings`; `AllocatorSettingsTests` checks that they reach the test host. See `CONTRIBUTING.md` § "The verification suite carries its own memory settings". Add a managed-heap cap only per command when local measurements justify it, never in `Directory.Build.props` or runtime configuration.
- Unit tests: `dotnet test src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj`
- LSP tests: `dotnet test src/Trulic.Lsp.Tests/Trulic.Lsp.Tests.csproj`
- Verification tests: `dotnet test src/Trulic.Verification.Tests/Trulic.Verification.Tests.csproj`
- E2E tests: `dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj`
- Analyzer tests: `dotnet test src/Trulic.Analyzers.Tests/Trulic.Analyzers.Tests.csproj`
- CLI tests: `dotnet test src/Trulic.Cli.Tests/Trulic.Cli.Tests.csproj`
- Testing-harness tests: `dotnet test src/Trulic.Testing.Tests/Trulic.Testing.Tests.csproj`
- Those seven are every test project in `src/Trulic.sln`. Verify with `ls -d src/*Tests*` rather than trusting this list — a list that has gone stale is worse than no list, because a subset of the projects still produces a green run and the reader believes it covered everything
- Benchmarks: `dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj -c Release -- --filter '*'`
- BenchmarkDotNet requires `dotnet` on PATH; if installed in a non-standard location, prepend: `PATH="/root/.dotnet:$PATH"`
- Filter specific benchmarks: `--filter '*ParserBenchmarks*'`
- Benchmark smoke gate: `dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj -c Release -- --smoke` — discovers every `[Benchmark]` class, runs each method once, fails on any throw; new benchmark classes are gated automatically
