# Testing guide

Read the relevant sections before adding tests, diagnostics, output surfaces, or benchmarks. General test and investigation policies remain in [AGENTS.md](../../AGENTS.md#testing-guidelines). Paths in code spans are relative to the repository root.

## Output validation

- Pin output with an exact golden (`GoldenFile.AssertMatches`), emit-compile-execute assertions (`EmittedCodeExecutionTests`), or schema validation plus semantic assertions for JSON (`DocArtifactSchemaTests`).
- Prefer assertions for width, indentation, whitespace, final newlines, idempotence, and round-trip equality. Before keeping a golden over about 500 lines, name in the PR which characters only that golden checks. Review regenerated output; `UPDATE_GOLDENS=1` accepts current behavior.

## Verification fixtures

- New verification-engine tests **assert their fixture is analysis-clean** before invoking the component, as production does in `VerifyRunner.cs`. `ModuleVcGenerator` binds the Typed IR over each module through `EngineModules.Bind`, so a direct encoder test binds its fixture the same way and hands the encoder that `BoundModule`. Each claim family also needs a pipeline-level fixture, as in `MatchExhaustivenessPipelineTests`.
- A **verification-outcome flip is owner-level**, and needs a differential test. `Verified` on a newly-typed obligation may mean "typed", not "proved" — pair it with the same fixture narrowed to leave a real hole and assert it reports `Failed`. Changes to the typing pass (`HirTyping`) or `CodeRootEnumerator` move VCs and fingerprints for every consumer, so treat those as owner-level too.

## Probes and diagnostics

- Error-path tests must verify:
  - The correct diagnostic code is produced (e.g., `TRULIC1001`, `TRULIC2001`)
  - Error messages mention the offending name (type, field, module) so users can locate the issue
  - Error locations (line/column) are populated and accurate
  - All errors are reported, not just the first one
- A **new diagnostic needs explicit fire and silence coverage**. Existing tests count when they demonstrably exercise the rule; a clean corpus run alone does not establish coverage. Silence cases assert zero diagnostics and a clean emit-compile; prefer emit → Roslyn → execute over analyzer-only assertions.
- For permanent coverage, use `examples/` for legal programs and `samples/bad/` with expected diagnostics for must-fail programs. Keep reusable performance harnesses in `Trulic.Benchmarks`, covered by the smoke gate, and record measurements in the consuming ADR or PR.
- Keep a probe that has its own `trulic.json` outside the checkout, in the OS temp folder. Under `artifacts/` it makes the root build and each test that loads the root `trulic.json` fail with `TRULIC4013`, and `git status` does not show it.

## Pipeline tests

- For parser changes: add negative tests in `NegativeParserTests.cs` for invalid syntax the parser should reject (a bare expression statement, unclosed braces, malformed declarations)
- For analysis/semantic changes: add tests in the relevant analyzer test class verifying the diagnostic code and message content
- For codegen changes: add tests verifying both the generated output and that invalid inputs are handled
- E2E tests (`Trulic.Compiler.Tests.E2E`) exercise the full pipeline on real `.trulic` files from `examples/` and `stdlib/`; `CodeGenCompilationTests` feeds emitted C# into Roslyn and asserts it compiles. Add E2E tests when introducing a language feature end-to-end, adding or modifying an example `.trulic` file, or changing codegen in ways that could produce invalid C#.

## Running tests and benchmarks

Follow the [test execution rules](../../AGENTS.md#running-tests-and-benchmarks). The per-project commands are under [Running Tests](../../CONTRIBUTING.md#running-tests).

- `Trulic.Verification.Tests` applies its own `.runsettings`. See `CONTRIBUTING.md` § "The verification suite carries its own memory settings". Add a managed-heap cap only per command when local measurements justify it.
- BenchmarkDotNet requires `dotnet` on PATH; if installed in a non-standard location, prepend: `PATH="/root/.dotnet:$PATH"`
- Benchmark smoke gate: `dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj -c Release -- --smoke` — discovers every `[Benchmark]` class, runs each method once, fails on any throw; new benchmark classes are gated automatically
