# Contributing

> [Back to README](README.md)

## Prerequisites

- .NET 10 SDK (`dotnet --version` should show 10.x)
- Node.js 18+ (for the VS Code extension)
- Python 3 (for the workflow tests; `python` on Windows, `python3` elsewhere)
- Bash (for the workflow tests; Git for Windows supplies the Windows executable)

## Repository Structure

The compiler lives in `src/` with these projects:

| Project | Target | Description |
|---------|--------|-------------|
| `Trulic.Runtime` | netstandard2.0 | `Option`, `Result`, `TrulicList`, `TrulicMap` — used by generated code |
| `Trulic.Compiler` | netstandard2.0 | Lexer, Parser (recursive descent), AST, Analysis, Code Gen, Test Gen |
| `Trulic.SourceGenerator` | netstandard2.0 | `IIncrementalGenerator` wrapper — the primary integration point |
| `Trulic.Cli` | net10.0 | Spectre.Console CLI (`compile verify/check/emit/docs/format/fix/proof`, `init`, `lsp`) |
| `Trulic.Lsp` | net10.0 | Language server (definition, hover, completion, document symbols, diagnostics) |
| `Trulic.Verification.Execution` | net10.0 | Solver-free `verify` execution core: ManifestLoader, VerificationExecutor, the four-state model (ADR-0023) |
| `Trulic.Verification` | net10.0 | proof execution on top of it: IncrementalDriver, ProofCache, SMT discharge, purity gate |
| `Trulic.Compiler.Tests` | net10.0 | Fast unit tests (no file I/O) |
| `Trulic.Compiler.Tests.E2E` | net10.0 | Full pipeline tests on real `.trulic` files |
| `Trulic.Lsp.Tests` | net10.0 | LSP handler tests against an in-memory workspace |
| `Trulic.Verification.Tests` | net10.0 | Verification engine tests |
| `Trulic.Cli.Tests` | net10.0 | CLI command-surface tests |
| `Trulic.Benchmarks` | net10.0 | BenchmarkDotNet with `[MemoryDiagnoser]` |

`Trulic.Runtime`, `Trulic.Compiler`, and `Trulic.SourceGenerator` target netstandard2.0 for source generator compatibility; other projects target net10.0 via `Directory.Build.props`.

## Building

```bash
dotnet build src/Trulic.sln
```

The first build in a clean tree fetches `Microsoft.Z3` from the upstream GitHub
release into `artifacts/z3-feed/`, because nuget.org carries no build of it past
4.12.2 ([ADR-0031](docs/adr/0031-solver-package-from-the-upstream-release.md)).
It needs `github.com`, it downloads tens of MiB once, and it checks the file
against a pinned SHA-256. Later builds reuse the file. To move the pin, change the version
in `src/Directory.Packages.props` and the checksum in `src/Z3Acquisition.targets`
together; a stale checksum stops the next restore.

## Running Tests

By default, run one project at a time:

```bash
dotnet test src/Trulic.Analyzers.Tests/Trulic.Analyzers.Tests.csproj
dotnet test src/Trulic.Cli.Tests/Trulic.Cli.Tests.csproj
dotnet test src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj
dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj
dotnet test src/Trulic.Lsp.Tests/Trulic.Lsp.Tests.csproj
dotnet test src/Trulic.Testing.Tests/Trulic.Testing.Tests.csproj
dotnet test src/Trulic.Verification.Tests/Trulic.Verification.Tests.csproj
```

Four notes go with that: what a solution-wide run costs, what holds the
verification suite's memory, why you cannot believe the summary line, and how
to reuse the Roslyn work of the E2E suite.

### Running the whole solution at once is heavy

`dotnet test src/Trulic.sln` works. It is also the expensive way to do this:
`dotnet test` on a solution runs the sibling test hosts **in parallel**, and in
a container they all share one memory cgroup. Per-project runs hand the memory
back between projects.

That means a long solution-wide run can be killed partway through, and it does
not fail where the problem is: the host dies and the summary still reads like a
pass (see below). A run that appears to stall is usually the same thing seen
from outside — a process pinned at the memory ceiling, not a slow SMT query.

So use it sparingly. Run the per-project commands above while you work, and
reach for the solution when you genuinely want everything in one go and can
afford to re-run it.

### The verification suite carries its own memory settings

`Trulic.Verification.Tests` holds its peak memory in **glibc malloc arenas** —
not in the managed heap, and not in the solver, which disposes each context it
opens. glibc gives a thread its own arena, and a non-main arena returns memory
to the system only by trimming its topmost heap, so fragmentation holds each
arena at its high-water mark for the rest of the run. A busier machine gives
the host more threads, more threads give it more arenas, and the same tests
then peak higher. That is why one commit passed on an idle box and was killed
on a busy one ([#926](https://github.com/trulic/trulic/issues/926)).

[`Trulic.Verification.Tests.runsettings`](src/Trulic.Verification.Tests/Trulic.Verification.Tests.runsettings)
bounds the arenas, and the project applies that file to every `dotnet test` on
it, on your machine and in CI. You set nothing yourself.
`AllocatorSettingsTests` turns red when the settings stop reaching the test
host.

Those are glibc settings. A host on another allocator — macOS, Windows, a musl
Linux — runs the suite as before and does not get the smaller peak. This is
about where the settings apply, not about where CI runs: every job in this
repository runs on `ubuntu-latest`.

A cap on the managed heap is not the remedy for this growth.
`DOTNET_GCHeapHardLimit` bounds the managed heap, the arenas sit outside it,
and a cap therefore moves the point at which a run dies without moving the
peak. Set one only when you have measured that your own machine needs it, per
command, and never repo-wide: a cap is a property of one container, and one set
too low turns a clean run into a crashed test host.

### Gate on the exit code, never on the "Passed!" line

An aborted run prints a summary that looks like success:

```
The active test run was aborted. Reason: Test host process crashed

Passed!  - Failed:     0, Passed:   612, Skipped:     2, Total:   614, Duration: 3 m 36 s
Test Run Aborted.
```

That is a real run of `Trulic.Verification.Tests`. It stopped well short of the
end, the host crashed, and the summary line still says `Passed!` with
`Failed: 0`. The TRX for such a run records `outcome="Failed"`. Anything that
greps the summary is fooled; anything that reads `$?` is not. The exit code was
1.

That particular crash is not the memory kill above — it is the intermittent
native fault in the Z3-loading suites
([#524](https://github.com/trulic/trulic/issues/524)). Both failures reach you
the same way: a summary line claiming success and a non-zero exit code. Only one
of the two is worth reading.

So write scripts and CI steps against the exit code:

```bash
dotnet test src/Trulic.Verification.Tests/Trulic.Verification.Tests.csproj
status=$?
echo "exit: $status"
exit "$status"    # 0, and only 0, means the run finished and passed
```

### The E2E suite can reuse its Roslyn work

Set `TRULIC_CELL_CACHE` to a directory, and the E2E tests store each Roslyn
`Emit` and `GetDiagnostics` result there. A later run with the same emitted C#,
references and options reads the result instead of compiling again:

```bash
TRULIC_CELL_CACHE=~/.cache/trulic-roslyn dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj
```

The key covers the text and path of each syntax tree, the parse and compilation
options, the references and the Roslyn build. It leaves out the assembly name.
`CompilationCacheTests` holds each of these. CI keeps the directory between
runs. Without the variable, every test compiles.

Capture it first. Without `set -e`, whatever runs last supplies the script's
own exit code, so an `echo` after the run reports success for a run that
failed.

Beware pipelines: `dotnet test ... | tail -5` reports `tail`'s exit code, not
the test host's. Redirect to a file, or read `${PIPESTATUS[0]}`.

CI enforces **97% line coverage** and **90.5% branch coverage**. The `test`
job merges every suite's Cobertura report with a pinned ReportGenerator, takes
the merge twice, and fails when the two answers differ. Both thresholds are
derived from that merge, and the workflow records the measurement and the
headroom beside each value. `WorkflowCoverageMergeTests` holds the two numbers
above equal to the two the workflow declares.

The branch threshold dropped from 92.5% at #925, and the code did not get
worse. The previous merge tool discarded conflicting per-line condition
records; ReportGenerator keeps them, so both populations are larger and both
rates are lower for the same code. No coverage figure from before #925
compares with one after it. [`docs/coverage.md`](docs/coverage.md) says why,
and the workflow carries the measurement beside each threshold.

## Mutation Testing

Coverage proves a line *ran*; it can't prove a test would *notice* if that line
produced the wrong value. [Stryker.NET](https://stryker-mutator.io/docs/stryker-net/introduction/)
closes that gap. It changes source (for example, `>` to `>=`) and measures
which changes the tests distinguish. A surviving mutant identifies a test gap.
The compiler's complete unit-suite run fails below its configured floor.

Stryker is pinned as a local `dotnet tool`; restore it once, then run from the
repo root. [`stryker-config.json`](stryker-config.json) covers `Trulic.Compiler`.
[`stryker-runtime-config.json`](stryker-runtime-config.json) covers `Trulic.Runtime`.
Both configurations use the fast unit suite:

```bash
dotnet tool restore

# Mutate only files changed vs main — minutes; a subset has no project score:
dotnet stryker --since:origin/main --break-at 0

# Full project against the unit suite — applies the configured score floor:
dotnet stryker

# Iterate on one area while writing assertions; do not gate its subset score:
dotnet stryker --mutate "**/Syntax/Parsing/**/*.cs" --break-at 0

# Measure the complete Runtime project against its current judging suite:
dotnet stryker --config-file stryker-runtime-config.json

# Deep sweep: full project against every suite that exercises the compiler, so a
# mutant must survive all of them. Exceeds CI's 6h runner limit, so run it here —
# overnight, ideally on a many-core machine:
dotnet stryker \
  --break-at 0 \
  --test-project src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj \
  --test-project src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj \
  --test-project src/Trulic.Verification.Tests/Trulic.Verification.Tests.csproj \
  --test-project src/Trulic.Lsp.Tests/Trulic.Lsp.Tests.csproj
```

> **Local `--since`/diff gotcha (Claude Code users):** the diff-based modes
> (`--since`, `--with-baseline`) use LibGit2Sharp, which throws
> `requested file is a directory` if `.claude/skills/*` are symlinks (Claude Code
> installs them so, while git tracks the real files). Plain `dotnet stryker` is
> unaffected (no git diff). To run the diff modes locally, use a fresh clone the
> agent hasn't touched, or restore the real files first (`git checkout -- .claude`).
> CI is immune — fresh checkouts have no such symlinks.

The HTML report lands in `StrykerOutput/**/reports/mutation-report.html` —
open it to see each surviving mutant and the line it changed. A **survivor**
means some test ran that line but no assertion distinguished the mutated value;
fix it by adding the missing assertion (the goal) or, for a genuinely
can't-happen defensive guard, by annotating the site with a justified
`// Stryker disable once <mutator> : <reason>` comment so the score reflects
real gaps rather than unreachable branches.

Run full mutation sweeps locally by default. On a machine with capacity, start
with at least four workers and tune `--concurrency` for that host. In an
interactive terminal, use Stryker's progress output to monitor the run. The
manual hosted fallback is [`mutation.yml`](.github/workflows/mutation.yml). Its
trigger set is derived into the
[mutation blind-spot map](docs/testing/mutation-blind-spot-map.md). This
fallback is not known to complete: in run `35087624753`, the analysis and
codegen-core jobs reached their four-hour limits and only three of six reports
were scored.

The [mutation blind-spot map](docs/testing/mutation-blind-spot-map.md) owns the
measurements, their publication surfaces, and their failure rules.
Use it to interpret the reports produced by these commands.

In that table, per-shard **targets are aspirational**. The 65% break gate applies
to the combined compiler score, not to a targeted run or one hosted shard. The
targets mark where each subtree should land, with the semantic core held to a
higher bar than output-shape emitters. 🟢 means a shard is at or
above its target, 🔴 below.

The **deep, all-suites sweep** (every suite exercising `Trulic.Compiler`, so a
mutant must survive all of them) is **not in CI** — it exceeds the 6h runner
limit. Run it locally/overnight (the all-suites command above), ideally on a
many-core machine.

The compiler configuration sets `thresholds.break` to `65`.
[The unfalsifiable-surface taxonomy](docs/testing/unfalsifiable-surface-taxonomy.md)
records the policy and holds it against this repository's Stryker command
surfaces. The map owns the meaning and publication rules for the README badge.

This file holds none of it. The only things a gate reads out of this file are
tokens it can resolve: cited `*Tests` type names, `probes/` paths, numbered `§`
references, and a `TRULICNNNN` code beside a severity word. No claim stated in
prose here is read at all, so a sentence that was never true is exactly as
invisible as one that went stale — which is why the paragraphs above cite the
badge and the derived blocks instead of restating them.
No gate holds the rest: #829 asked for a verbatim-duplication detector and was
declined, because a threshold and a list of exclusions would both be arbitrary.

## Doc-Emitter Golden Tests

`src/Trulic.Compiler.Tests/CodeGen/DocArtifactGoldenTests.cs` pins the full JSON and Markdown output of `DocumentationJsonEmitter` and `DocumentationMarkdownEmitter` against committed fixtures so any structural or spacing change in the pipeline surfaces as a reviewable diff:

| Fixture | Purpose |
|---------|---------|
| `Fixtures/full-coverage.trulic` | Exercises every documented construct |
| `Fixtures/degenerate.trulic` | Edge cases — minimal valid constructs, no doc comments, single-variant union |

Both fixtures have committed `.doc.json` and `.doc.md` goldens; the tests do byte-for-byte comparison and fail on emission drift.

**Regenerating goldens after an intentional emitter change**:

```bash
UPDATE_GOLDENS=1 dotnet test src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj --filter "FullyQualifiedName~DocArtifactGolden"
```

This overwrites the fixtures in `src/Trulic.Compiler.Tests/CodeGen/Fixtures/`. Review the diff, commit if intentional, revert if not. Running the tests **without** `UPDATE_GOLDENS` is the normal verification path — the test fails with the precise file that drifted.

When adding a new fixture, also register it in `Trulic.Compiler.Tests.csproj` as a `Content` item with `CopyToOutputDirectory="PreserveNewest"`.

## Regenerating Generated Docs

`docs/generated/` is committed to the repo and must stay in sync with the `examples/` and `stdlib/` source. CI runs a drift check (`docs-drift.yml`) that fails the PR when the committed output differs from a fresh regeneration. To resolve:

```bash
dotnet run --project src/Trulic.Cli -c Release -- \
  compile docs --input examples --output docs/generated/examples --deterministic
dotnet run --project src/Trulic.Cli -c Release -- \
  compile docs --input stdlib --output docs/generated/stdlib --deterministic
```

Then commit the resulting changes. The `--deterministic` flag omits `generatedAt` from the JSON output so regeneration produces identical bytes.

## Running Benchmarks

```bash
dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj -c Release -- --filter '*'

# Filter specific benchmarks
dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj -c Release -- --filter '*ParserBenchmarks*'
```

## Testing Guidelines

Every feature or change needs both happy-path and error-path tests.

**Error-path tests must verify:**
- The correct diagnostic code (e.g., `TRULIC1001`, `TRULIC2001`)
- Error messages mention the offending name so users can locate the issue
- Error locations (line/column) are populated and accurate
- All errors are reported, not just the first one

**By area:**
- **Parser changes** — add negative tests in `NegativeParserTests.cs` for invalid syntax
- **Analysis/semantic changes** — add tests in the relevant analyzer test class verifying diagnostic code and message
- **Codegen changes** — verify both the generated output and that invalid inputs are handled

**E2E tests** exercise the full pipeline (Lexer → Parser → SemanticAnalyzer → CSharpEmitter):
- `EndToEndTests` — verifies no errors and non-empty output; tests cross-module imports and verify/test generation
- `CodeGenCompilationTests` — feeds emitted C# into Roslyn and asserts it compiles without diagnostics
- Add E2E tests when introducing a new language feature end-to-end, modifying an example `.trulic` file, or changing codegen

## Diagnostic Codes

Diagnostic codes (`TRULICnnnn`) are grouped into category ranges — `1xxx` syntax, `2xxx` semantic, `3xxx` contract, `4xxx` config. See [`docs/diagnostics.md`](docs/diagnostics.md) for the full range contract.

When adding a diagnostic, pick the next available number **within the appropriate range** in `src/Trulic.Compiler/Diagnostics/DiagnosticCodes.cs`. **Never reuse or renumber an existing code** — users pin codes in `trulic.json` and CI filters. After an intentional change, refresh the snapshot with `UPDATE_GOLDENS=1 dotnet test src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj` and review the diff.

## Spec-vs-Implementation Alignment

`docs/language-reference.md` is user-facing spec and MUST stay in lockstep with the compiler. When you change language, codegen, or documentation-artifact behavior:

- [ ] Update `docs/language-reference.md` (and any referenced section like §2.2 Documentation) so every claim describes a currently-implemented behavior.
- [ ] Mark aspirational behavior clearly — e.g., "planned", "not yet implemented" — and link to the tracking issue rather than describing it as live.
- [ ] If you add a new construct surfaced by the doc emitters, update the golden fixture at `src/Trulic.Compiler.Tests/CodeGen/Fixtures/full-coverage.trulic` and regenerate the goldens with `UPDATE_GOLDENS=1 dotnet test …`.
- [ ] If you change the doc-artifact JSON shape, bump the version in `DocumentationJsonEmitter`, update `docs/spec/doc-artifact.schema.json`, and add a `docs/spec/doc-artifact.CHANGELOG.md` entry.

Reviewers: reject PRs whose language-reference changes are not backed by tests (examples compiled, emitter output asserted, or golden files updated), and PRs that modify the doc-artifact shape without an accompanying schema + changelog bump.

## Parser Notes

- Hand-written recursive-descent parser in `src/Trulic.Compiler/Syntax/Parsing/` (core + expression/statement/declaration partials); `TrulicParser` is the public facade
- Error productions name the construct and carry `Label`/`Help`/`Expected`/`Found` enrichment; recovery points at declaration, shape-member, and statement level give multi-error reporting
- Rendered messages are snapshot-locked under `src/Trulic.Compiler.Tests/Diagnostics/MessageSnapshots/` and `samples/bad/expected/`; regenerate intentional changes with `UPDATE_GOLDENS=1`
- Parsing is no longer the pipeline bottleneck (~17% of end-to-end compile time); profile before optimizing — analysis and codegen now dominate

## VS Code Extension

The extension lives in `vscode-extension/`. See [`vscode-extension/README.md`](vscode-extension/README.md) for development setup, hot-reload workflows, and debugging.

Quick start:

```bash
cd vscode-extension
npm ci
# Press F5 in VS Code to launch the Extension Development Host
```

## Releasing

Releasing is a two-stage pipeline — build/draft, then publish:

1. [`.github/workflows/release.yml`](.github/workflows/release.yml) — triggered
   by pushing a `v*` tag. Builds, tests, packs the NuGet packages
   (`Trulic.Cli`, `Trulic.Runtime`, `Trulic.SourceGenerator`,
   `Trulic.Verification.Execution`) and the VS Code
   extension `.vsix`, and drafts a GitHub Release with them attached. Nothing
   is published externally.
2. [`.github/workflows/publish.yml`](.github/workflows/publish.yml) — triggered
   by **publishing** that draft Release (a human action, after review). Pushes
   the attached `.nupkg`s to NuGet.org and the `.vsix` to the VS Code
   Marketplace. Nothing is rebuilt — what was reviewed is exactly what ships.

**The git tag is the single source of truth for every built version number.**
[MinVer](https://github.com/adamralph/minver) stamps the .NET assemblies and
packages from the latest reachable `v*` tag at build time, and the release
workflow stamps `vscode-extension/package.json` (committed as a `0.0.0`
placeholder) from the same tag before packaging. No file that feeds a build
carries a version to bump; concrete versions appearing in docs are
illustrative examples only.

To publish a release (substituting the version being released for `X.Y.Z`):

1. Update [`CHANGELOG.md`](CHANGELOG.md) — move `Unreleased` entries into a new
   versioned section.
2. Tag and push: `git tag vX.Y.Z && git push origin vX.Y.Z`.
3. Review the draft GitHub Release the workflow creates, then publish it —
   that triggers the external publishing.

Untagged builds (CI on `main`, local dev) version as the next patch with an
`-alpha.0.<height>` pre-release suffix, e.g. `0.2.1-alpha.0.5`.

### Publishing secrets

Each publishing target needs a repository secret under **Settings → Secrets and
variables → Actions**. If a secret is absent, that target is skipped with a
notice — the rest of the pipeline is unaffected, and `publish.yml` can be re-run
manually for the same tag after the secret is added.

| Secret | Target | How to create |
|--------|--------|---------------|
| `NUGET_API_KEY` | NuGet.org | Key at <https://www.nuget.org/account/apikeys> scoped to the `Trulic.*` package glob |
| `VSCE_PAT` | VS Code Marketplace | Azure DevOps personal access token with the **Marketplace → Manage** scope (see [vsce docs](https://code.visualstudio.com/api/working-with-extensions/publishing-extension#get-a-personal-access-token)) |

## Analyzer Suppressions

| Scope | Codes | Reason |
|-------|-------|--------|
| Runtime | CA1716, CA1715 | `Option` and `Result<T, E>` are intentional domain names |
| Compiler | CA1305, CA1310, CA1720 | Code gen emits C# source text, not locale-sensitive strings |
| Test/Benchmark | CA1707, CA1861, CA1822 | Test naming conventions, inline test data, xUnit instance methods |
