# Contributing

> [Back to README](README.md)

## Prerequisites

- .NET 11 SDK (`dotnet --version` should show 11.x)
- Node.js 18+ (for the VS Code extension)
- Bash (for the workflow tests; Git for Windows supplies the Windows executable)

## Repository Structure

The compiler lives in `src/` with these projects:

| Project | Target | Description |
|---------|--------|-------------|
| `Trulic.Runtime` | netstandard2.0 | `Option`, `Result`, `TrulicList`, `TrulicMap` — used by generated code |
| `Trulic.Compiler` | netstandard2.0 | Lexer, Parser (recursive descent), lossless CST, Typed IR, Core IR, Analysis, Code Gen, Docs, Formatting |
| `Trulic.SourceGenerator` | netstandard2.0 | `IIncrementalGenerator` wrapper — the primary integration point |
| `Trulic.Analyzers` | netstandard2.0 | Roslyn analyzers for host code that calls generated code; ships inside the `Trulic.SourceGenerator` package |
| `Trulic.AspNetCore` | net11.0 | Binds ASP.NET Core requests to generated types (ADR-0114) |
| `Trulic.HostTesting` | net11.0 | Compares a host with its rules in a C# test (ADR-0116) |
| `Trulic.Cli` | net11.0 | Spectre.Console CLI (`compile`, `compile fix`, `init`, `lsp`) |
| `Trulic.Lsp` | net11.0 | Language server (definition, hover, completion, document symbols, diagnostics) |
| `Trulic.Verification.Execution` | net11.0 | Solver-free `verify` execution core: ManifestLoader, VerificationExecutor, the four-state model (ADR-0023) |
| `Trulic.Verification` | net11.0 | proof execution on top of it: IncrementalDriver, ProofCache, SMT discharge, purity gate |
| `Trulic.Compiler.Tests` | net11.0 | Fast unit tests (no file I/O) |
| `Trulic.Compiler.Tests.E2E` | net11.0 | Full pipeline tests on real `.trulic` files |
| `Trulic.Lsp.Tests` | net11.0 | LSP handler tests against an in-memory workspace |
| `Trulic.Verification.Tests` | net11.0 | Verification engine tests |
| `Trulic.Cli.Tests` | net11.0 | CLI command-surface tests |
| `Trulic.Analyzers.Tests` | net11.0 | Analyzer tests |
| `Trulic.AspNetCore.Tests` | net11.0 | Requests to one shop through Minimal APIs and MVC |
| `Trulic.HostTesting.Tests` | net11.0 | Hosts of one store, each with one defect |
| `Trulic.Testing` | net11.0 | Microsoft.Testing.Platform test framework for Trulic verify rows (ADR-0025) |
| `Trulic.Testing.Tests` | net11.0 | Testing-harness tests |
| `Trulic.Testing.Probe` | net11.0 | No-solver probe of ADR-0023: references only the packed `Trulic.Testing` |
| `Trulic.Benchmarks` | net11.0 | BenchmarkDotNet with `[MemoryDiagnoser]` |

`Trulic.Runtime`, `Trulic.Compiler`, `Trulic.SourceGenerator`, and `Trulic.Analyzers` target netstandard2.0 for source generator compatibility; other projects target net11.0 via `Directory.Build.props`.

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
dotnet test src/Trulic.AspNetCore.Tests/Trulic.AspNetCore.Tests.csproj
dotnet test src/Trulic.HostTesting.Tests/Trulic.HostTesting.Tests.csproj
dotnet test src/Trulic.Cli.Tests/Trulic.Cli.Tests.csproj
dotnet test src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj
dotnet test src/Trulic.Compiler.Tests.E2E/Trulic.Compiler.Tests.E2E.csproj
dotnet test src/Trulic.Lsp.Tests/Trulic.Lsp.Tests.csproj
dotnet test src/Trulic.Testing.Tests/Trulic.Testing.Tests.csproj
dotnet test src/Trulic.Verification.Tests/Trulic.Verification.Tests.csproj
```

Three notes go with that: what a solution-wide run costs, what holds the
verification suite's memory, and why you cannot believe the summary line.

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
GC heap fault of a .NET runtime defect
([#524](https://github.com/trulic/trulic/issues/524),
[ADR-0043](docs/adr/0043-thread-pool-threads-outlive-generated-code.md)). Both failures reach you
the same way: a summary line claiming success and a non-zero exit code. Only one
of the two is worth reading.

So write scripts and CI steps against the exit code:

```bash
dotnet test src/Trulic.Verification.Tests/Trulic.Verification.Tests.csproj
status=$?
echo "exit: $status"
exit "$status"    # 0, and only 0, means the run finished and passed
```

Capture it first. Without `set -e`, whatever runs last supplies the script's
own exit code, so an `echo` after the run reports success for a run that
failed.

Beware pipelines: `dotnet test ... | tail -5` reports `tail`'s exit code, not
the test host's. Redirect to a file, or read `${PIPESTATUS[0]}`.

Pull requests and main pushes select checks through [select-changes.py](.github/ci/select-changes.py).
Markdown edits run documentation checks. Extension edits run extension and audit checks.
The extension checks also consume all `.trulic` files, compiler tables, and the
root README. Its configuration schema also selects the .NET checks.
The root third-party notices file selects both build lanes; CLI tests use it to locate the repository.
Compiler, Trulic, build, and CI inputs select the .NET gates together, including
coverage. Markdown fixtures under `src/` and generated docs select those gates too.
Other skill metadata skips these lanes. Unknown paths select both build lanes.
Manual runs select every lane. Jobs still report a result when
their work is unnecessary; the `test` job checks dependency results on every run.
Push runs keep their own concurrency groups, so a later main push does not
cancel earlier validation.

CI enforces **97% line coverage** and **90.5% branch coverage** on the .NET lane. The `test`
job merges every suite's Cobertura report with a pinned ReportGenerator, takes
the merge twice, and fails when the two answers differ. Both thresholds are
derived from that merge, and the workflow records the measurement and the
headroom beside each value.

The branch threshold dropped from 92.5% at #925, and the code did not get
worse. The previous merge tool discarded conflicting per-line condition
records; ReportGenerator keeps them, so both populations are larger and both
rates are lower for the same code. No coverage figure from before #925
compares with one after it. [`docs/coverage.md`](docs/coverage.md) says why,
and the workflow carries the measurement beside each threshold.

### SMT solver modes

The verification runtime tries its pure-C# internal SMT solver first for eligible ground linear, boolean, exact-`Decimal`, and bounded UF queries, and falls back to Z3 child-process workers for everything else ([ADR-0047](docs/adr/0047-internal-smt-solver-and-z3-cross-check.md)). Set `TRULIC_SMT_SOLVER` to control routing during local runs or debugging:

- `auto` / `default` / `internal` (or unset): internal solver first with Z3 fallback.
- `z3`: bypass the internal solver and send every query to Z3.
- `cross-check` (or `crosscheck`): run Z3 alongside every query the internal solver answers and fail immediately on any `SAT`/`UNSAT` disagreement.

`InternalSmtSolverTests` and `GeneratedClaimTests` run differential cross-checks on every PR and local run, on fixed and on [random claims](docs/testing/verification-work.md#random-claims). CI runs both `Verification Tests` and `Trulic dogfood gate` with `TRULIC_SMT_SOLVER=cross-check` on every `main` push and manual run.

## Mutation Testing

Coverage proves a line *ran*; it can't prove a test would *notice* if that line
produced the wrong value. [Stryker.NET](https://stryker-mutator.io/docs/stryker-net/introduction/)
closes that gap. It changes source (for example, `>` to `>=`) and measures
which changes the tests distinguish. A surviving mutant identifies a test gap.

Stryker is a local diagnostic. No CI job runs it, and no score gates a change.
Use it on the area you are working in, and read the surviving mutants rather
than the percentage.

Stryker is pinned as a local `dotnet tool`; restore it once, then run from the
repo root. [`stryker-config.json`](stryker-config.json) covers `Trulic.Compiler`.
[`stryker-runtime-config.json`](stryker-runtime-config.json) covers `Trulic.Runtime`.
Both configurations use the fast unit suite in a Release build. In a Debug
build the deep-expression tests overflow the stack of the instrumented code:

```bash
dotnet tool restore

# One area while writing assertions:
dotnet stryker --mutate "**/Syntax/Parsing/**/*.cs"

# Only files changed vs main:
dotnet stryker --since:origin/main

# The complete Runtime project — about ten minutes on an 18-core machine:
dotnet stryker --config-file stryker-runtime-config.json
```

A plain `dotnet stryker` mutates all of `Trulic.Compiler`: about 76,000
mutants, which did not finish in 40 minutes on an 18-core machine. Stryker
writes its reports only when a run ends, so limit the run with `--mutate`.

`Initial test run could not be completed` can mean that a theory has two equal
rows. xUnit runs one of them, and Stryker waits for both. Run with `--diag` and
search the log for `duplicate ID`.

The unit suite does not reach every line. Code that only the end-to-end or
verification suites exercise reports as `NoCoverage`. To judge such an area,
add those suites with `--test-project`; the run takes longer for each one.

> **Local `--since`/diff gotcha (Claude Code users):** the diff-based modes
> (`--since`, `--with-baseline`) use LibGit2Sharp, which throws
> `requested file is a directory` if `.claude/skills/*` are symlinks (Claude Code
> installs them so, while git tracks the real files). Plain `dotnet stryker` is
> unaffected (no git diff). To run the diff modes locally, use a fresh clone the
> agent hasn't touched, or restore the real files first (`git checkout -- .claude`).

The HTML report lands in `StrykerOutput/**/reports/mutation-report.html` —
open it to see each surviving mutant and the line it changed. A **survivor**
means some test ran that line but no assertion distinguished the mutated value;
fix it by adding the missing assertion.

## Update the compiler snapshot

After a change to a compiler policy or its emitted C#, run this command from the repository root.

```bash
eng/update-bootstrap.sh
```

The first build needs the checked-in [stage-0 snapshot](docs/adr/0018-bootstrap-via-checked-in-snapshot.md) of the `.trulic` modules under `src/Trulic.Compiler/`.
This includes the [library rules](src/Trulic.Compiler/Analysis/LibraryPolicy.trulic) that the source generator and verifier share.
Keep the Roslyn syntax walk in C# so both tools can pass the same facts to those rules.
If a new C# call needs a new policy, add the call after you regenerate the snapshot.
The script regenerates the snapshot with the old policies and again with the new ones.
It checks that the rebuilt compiler emits the same files.
It then runs both [workspace builds](#regenerating-generated-docs) below to check the `verify` rows and run mutation analysis.

The script stops at the first failure.
If the new snapshot fails to compile, restore the last working `src/Trulic.Compiler/Generated/` from Git.
Remove any untracked `.g.cs` files that the failed run added there.
Fix the failure and run the command again.
Review the changes in `src/Trulic.Compiler/Generated/`, `docs/generated/` and each `mutation-baseline.json`.
Commit them with the source.

## Regenerating Generated Docs

`docs/generated/` is committed to the repo and must stay in sync with its sources. The root `trulic.json` is a workspace ([ADR-0050](docs/adr/0050-projects-references-and-workspaces.md)): its `projects` are the public `examples/`, `stdlib/` and `patterns/`, and the dogfooded projects under `src/`, each with a `trulic.json` of its own. A `src/` project's `references` match its `.csproj`'s `<ProjectReference>` items to other Trulic projects (`TRULIC4020`). Test fixtures and the samples are left out by the `exclude` globs in the root file. The `trulic` job in `dotnet-tests.yml` builds the workspace cold with `--update-baseline` and fails the PR when the committed docs or a member's `mutation-baseline.json` differ from what that build wrote. To regenerate the guide, update the baselines first. Then run the ordinary build.
[Exploration](docs/language-reference.md#6101-explore-extra-inputs) gives changed rules extra inputs. The second build uses the same baselines as CI.

```bash
dotnet run --project src/Trulic.Cli -c Release -- compile --update-baseline
dotnet run --project src/Trulic.Cli -c Release --no-build -- compile
```

Then commit the resulting changes. The build writes no timestamp, so regenerating unchanged sources produces identical bytes. A new `.trulic` file in a member's folder is part of that member, so CI and `docs/generated/README.md` pick it up without a config change. A `.trulic` file under the root and in no member is an error (`TRULIC4019`): add its folder to `projects` as a project of its own, or add an `exclude` glob.

Run the [workspace exploration gate](docs/testing/verification-work.md#workspace-exploration) from the root after you commit your changes.
It checks `HEAD` with the Release CLI. The smaller control project has stricter coverage requirements.

```bash
export TRULIC_CLI="$PWD/src/Trulic.Cli/bin/Release/net11.0/trulic"
bash .github/ci/explore-workspace.sh 1000 42
bash .github/ci/explore.sh 10000 42
```

## Running Benchmarks

```bash
dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj -c Release -- --filter '*'

# Filter specific benchmarks
dotnet run --project src/Trulic.Benchmarks/Trulic.Benchmarks.csproj -c Release -- --filter '*ParserBenchmarks*'
```

See [Measure verification work](docs/testing/verification-work.md) for call counts, solver queries and cache hits across builds.

## Testing Guidelines

The test policy lives in [AGENTS.md](AGENTS.md#testing-guidelines). The
[testing guide](docs/agents/testing.md) holds the checklists this section used
to repeat: what an error-path test must verify under
[Probes and diagnostics](docs/agents/testing.md#probes-and-diagnostics), and
which tests a parser, analysis, codegen, or end-to-end change needs under
[Pipeline tests](docs/agents/testing.md#pipeline-tests).

## Diagnostic Codes

Diagnostic codes (`TRULICnnnn`) are grouped into category ranges — `1xxx` syntax, `2xxx` semantic, `3xxx` contract, `4xxx` config. See [`docs/diagnostics.md`](docs/diagnostics.md) for the full range contract.

When adding a diagnostic, pick the next available number **within the appropriate range** in `src/Trulic.Compiler/Diagnostics/DiagnosticCodes.cs`. **Never reuse or renumber an existing code** — users pin codes in `trulic.json` and CI filters. After an intentional change, refresh the snapshot with `UPDATE_GOLDENS=1 dotnet test src/Trulic.Compiler.Tests/Trulic.Compiler.Tests.csproj` and review the diff.

## Spec-vs-Implementation Alignment

`docs/language-reference.md` is user-facing spec and MUST stay in lockstep with the compiler. When you change language, codegen, or documentation-artifact behavior:

- [ ] Describe only behavior that the toolchain supports in `docs/language-reference.md`. Keep proposals in the [issue tracker](https://github.com/trulic/trulic/issues).
- [ ] Correct each affected [usage guide](docs/guide/README.md). Only `docs/guide/language/` ships in `trulic guide`. Aim for 5 KiB per topic. CI allows up to 10 KiB of UTF-8 output, including the footer ([ADR-0115](docs/adr/0115-the-language-guide-ships-in-the-cli.md)). A new statement about the language needs Trulic source in the tests of the guide.
- [ ] If you change the doc-artifact JSON shape, change the `DocSystem` records, bump `DocSystem.ArtifactVersion`, regenerate `docs/spec/doc-artifact.schema.json` (run `DocSchemaTests` with `UPDATE_GOLDENS=1`), and add a `## <version> —` entry to `docs/spec/doc-artifact.CHANGELOG.md`.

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

Develop the next release on `main`. Cut each preview from a commit on that branch.
[ADR-0089](docs/adr/0089-release-channels.md) explains the policy. See [installation](docs/guide/getting-started/README.md#previews-and-nightlies) to try a build.

| Channel | Trigger | Distribution |
| --- | --- | --- |
| Nightly | Daily at 02:17 UTC or manual on `main` | GitHub Actions artifact for 30 days |
| Preview | A milestone tag such as `v0.5.0-preview.1` | GitHub prerelease, NuGet.org prerelease and VS Code pre-release |
| Stable | A tag such as `v0.5.0` or `v0.4.1` | GitHub Release, NuGet.org and VS Code Marketplace |

[Nightly](.github/workflows/nightly.yml) selects the newest commit on `main` that passed both push workflows.
If that commit already has a nightly, the summary links to it.
The workflow creates no tag or GitHub Release.

[MinVer](https://github.com/adamralph/minver) uses the exact tag for releases.
After a stable tag, development builds on `main` default to the next minor, such as `0.5.0-alpha.0.4`.
To start a new major, tag its first preview on `main`, for example `v1.0.0-preview.1`.
Development builds and nightlies then follow that major.
Nightlies use the UTC date and run number, such as `0.5.0-nightly.20261221.1`.
The VSIX file name includes the Trulic version. Stable extensions use that version.
For previews and nightlies, use the previous minor for the extension.
At a major change, use the last minor with a tag on `main` in the previous major.
Reserve patches 0–9999 for stable releases.
Add 10000 to the run number for a nightly or 50000 to the preview number for a preview.
For example, Trulic `0.5.0-preview.1` carries extension `0.4.50001`.

### Release performance review

Every preview, stable release and patch requires a performance assessment and an optimization pass before you tag the commit.
Use Gemini Neon (`gemini-4-neon`, `thought_level=high`) for both.

1. Compare the candidate with the previous release on the same line. For a new line, use the last stable release.
   Use the same machine, SDK, inputs and cache conditions for both Release builds.
   For a new command, measure the candidate before and after the improvements.
2. Measure cold CLI startup, full builds, warm checks and checks after an edit.
   Use the [benchmarks](docs/benchmarks/README.md#commands) to investigate slow paths, allocations and changes to editor or guide performance.
3. Have Neon investigate bottlenecks and regressions, then implement safe improvements within the [maintenance policy](#maintenance).
   Repeat the measurements and affected tests. Preserve verdicts, verification scope and disclosure rules.
4. Record the version, commit IDs, model, effort, commands, environment and before-and-after results in the validation record.

Record any repeatable gains in time or memory.
If no safe gain remains, Neon must document the measurements and explain why.

Before you tag, compare the candidate with the commit Neon assessed for this release.
Count the optimizations and any corrections from their review as part of the same pass.
Repeat the pass only for a separate bug fix or feature change since that assessment.
Otherwise, reuse the results, including after documentation edits. Record both commit IDs and the reason for reuse.
Always run the [release checks](#release-checks) on the exact candidate.

### Release checks

[Nightly and Release](.github/actions/build-release/action.yml) require the [.NET suites](.github/ci/release-checks.py) and the extension type check, tests and bundle.
They reuse successful steps from push or manual runs for the exact commit and run each missing check.
A pull request can test a merge commit. The summary links each result to its job.
Both workflows install the packaged CLI and build a starter project from the new packages.
They also build [one application](eng/upgrade/check.py) with the last public packages and with the new ones, and fail when a decision differs or evidence is lost.
The summary shows each decision beside its expectation. The `upgrade-check` artifact holds the generated docs of each build.
They [check the workspace](.github/actions/verify-workspace/action.yml), compare mutation baselines and generated docs, and verify the website examples.

For a candidate on `main`, check the [nightly archive](docs/guide/getting-started/README.md#previews-and-nightlies) before you tag.
Match `commit.txt` to the candidate. A successful Nightly run can link to an earlier build.
Install the packages and extension outside the checkout. Check the milestone's acceptance cases against that installation.
For v0.5, run the [six adoption checks](docs/testing/v0.5-adoption.md).
Record the commit, package versions, results and any checks that could not run.

### Publish a preview or stable release

1. Check the [Neon High results](#release-performance-review) for this release. Tag only the candidate that passed the [release checks](#release-checks).
   With that candidate checked out, use `git tag v0.5.0-preview.1 && git push origin v0.5.0-preview.1` for the first 0.5 preview.
2. Review the [Release](.github/workflows/release.yml) draft. Add migration instructions for changes that affect users.
3. [Check both sign-ins](#trusted-publishing). Keep the prerelease flag on for a preview and off for a stable release.
4. Publish the draft to approve distribution. [Publish](.github/workflows/publish.yml) checks the flag and uploads the reviewed packages and extension.
   Only the latest stable release of a public repository deploys its website. See [Website](#website) for independent updates.
5. After a stable release, set the version and the SHA-256 of the packages on NuGet.org in [baseline.json](eng/upgrade/baseline.json).

### Maintenance

Support the latest stable line until the next stable minor or major ships.
For the first patch to `X.Y`, create `release/X.Y` from `vX.Y.0`.
For a later patch, start from the last patch on that branch. Check that the [upgrade baseline](eng/upgrade/baseline.json) names that patch.
Keep work on the next release on `main`.
Fix the defect on `main` first when practical. Backport the fix and its regression test, then tag the patch on the maintenance branch.
Follow the [security policy](SECURITY.md) for private fixes.

Backport security fixes, incorrect generated logic, false verification success, crashes on valid source and installation failures.
Assess severe performance regressions individually.

A patch can also correct a diagnostic, packaged guide, example or instruction that materially misleads authors about supported behavior.
Include references that the installed tools link to by version. Reproduce the problem with the stable release and check the correction against that release.
Batch related corrections. Verified guides for existing behavior can accompany a patch.
A missing topic, typo or style change alone does not justify a patch.
Keep new features, refactors and routine improvements on `main`. Run the full release checks for every patch.

For example, the first 0.4 fix starts `release/0.4` at `v0.4.0`. Support ends at `v0.5.0`.
Only `v0.4.0` needs an extra step because it predates the push checks for `release/*`.
Copy the .NET and VS Code branch filters from `main` when you create `release/0.4`.

### Website

The [website matches each guide to its build](docs/adr/0134-match-each-guide-to-its-build.md).
The default guide at `/guide/` and the installed CLI use the same stable tag.
Select **Development** to read the guide at `/next/guide/` and download its nightly. The guides on `main` can be newer.

- Check the homepage claims, examples, installation commands and reference links against the stable release. Include page descriptions and social cards in the review.
- Prepare site changes with the feature. Show a new claim or example only when the build supplies the capability it describes.
  Use evidence from that build's generated documentation when possible. Keep the stable content until the release includes the feature.
- Add a card to [What’s next](website/next.json) under the target major and minor version. Give the topic and section of its guide.
  The nightly checks the destination. Omit release dates and promises about future versions.
  A version without cards keeps the [previews and nightlies](docs/guide/getting-started/README.md#previews-and-nightlies) link.

Keep the templates and assets in [website](website/) and the generator and checks in [eng/website](eng/website/).
Edit the [usage guides](docs/guide/README.md) in Markdown. The website renders those files and adds downloads and results.
Use a patch for material corrections to the released guides.
Website layout and navigation can ship independently. Check the stable site with the published CLI.
The build runs each complete module (marked `trulic emit`) in a fresh project. The language topics show results from the generated Markdown.
For each worked example, it changes a copy of the module and checks which row or diagnostic catches the change.
Changes to the guide, site, generator, [website action](.github/actions/verify-website/) or website build workflows trigger two checks.
The [dogfood job](.github/workflows/dotnet-tests.yml) checks the site with the CLI and documentation from the proposed change.
The [stable check](.github/workflows/stable-website.yml) builds the same site with the latest stable CLI and workspace.
Pull requests check both builds without publication. To repeat the checks without deployment, run **.NET Tests** on `main` in GitHub Actions.
Use excerpts from the compiler output for all product previews. Keep the generated HTML, styles and diagram renderer intact.
The walkthrough shows the CLI output, the diagnostic and the Cobertura report from the same example run.
Edit the example modules and regenerate the site to change the results.

To preview from the repository root, use the .NET 11 SDK, Node.js 22 and Git.
If you have a previous preview under `artifacts/site`, move it outside the repository first.
The workspace treats its example downloads as source files.
Skip the first command if you already have a Release build of this checkout.

```sh
dotnet build src/Trulic.Cli -c Release
export TRULIC_CLI="$PWD/src/Trulic.Cli/bin/Release/net11.0/trulic"
"$TRULIC_CLI" compile
npm ci --prefix eng/website --ignore-scripts
node eng/website/generate.mjs
```

Open `bin/site/index.html` from the repository root. Git and the Trulic workspace ignore the generated site.

#### Deploy the website

Select **GitHub Actions** in **Settings → Pages → Build and deployment → Source** for the public repository.
Allow `main` and release tags to deploy to the `github-pages` environment.

When a website change reaches `main`, [GitHub Actions](.github/workflows/dotnet-tests.yml) publishes the stable build after both website checks pass.
Private repositories and forks skip automatic deployment.
The site uses the templates, assets and generator from `main`. Its tutorial, examples, generated documentation and default install commands match the latest stable release.

[Deploy website](.github/workflows/website.yml) also runs after a successful nightly or release publication.
It pairs the guides and download from the same successful Nightly run. A run can reuse an earlier build.
The selector appears only for a newer release line with guide changes on `main` and an available download.
A stable patch can keep the next minor’s guides. After a minor or major release, the site waits for new guide changes.
Only stable pages appear in the sitemap. Development pages tell search engines to skip them.

If another website change reaches `main` first, its run takes over. Unrelated commits do not interrupt automatic deployment.
The [deployment](.github/workflows/deploy-website.yml) stops if the latest release changes. A manual deployment also stops if `main` changes.
To retry or publish manually, run **Deploy website** on `main`. It selects the guides again.

To restore the original site archive, run **Publish** with the latest stable tag and select **pages-only**.
This restores the stable site alone until the next deployment. Website deployments leave packages and the extension unchanged.

### Trusted publishing

Publishing a GitHub release sends the packages and extension to public registries, even while the repository is private.
Keep the release in draft until you approve distribution. A private repository never deploys the website.

Set up both GitHub Actions policies with owner `trulic`, repository `trulic` and workflow filename `publish.yml`.
Leave the environment blank. Each job exchanges its GitHub identity for a short-lived credential.

1. In [NuGet.org trusted publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing), choose the Trulic package owner.
   Allow new packages and new versions for `Trulic.*`.
   Enable the unlist permission for the CLI runtime packages.
   Set the GitHub Actions repository variable `NUGET_USER` to the NuGet.org profile name of the person who creates the policy.
2. In [Marketplace publisher management](https://marketplace.visualstudio.com/manage/publishers/trulic), open **Trusted Publishing** for the `trulic` publisher and add the policy.
3. Run **Actions → Publish → Run workflow** on `main` with **check-trust** and an empty tag.
   This exchanges credentials with both registries without uploading any files.
   For a private repository, [Marketplace requires the first exchange within 48 hours](https://code.visualstudio.com/api/working-with-extensions/publishing-extension#publish-with-github-actions-and-trusted-publishing).
   Check the NuGet policy status before release. If activation is still pending, NuGet allows seven days and lets you restart that window.

A full run requires all seven packages, the CLI runtime packages, their symbols and the extension. A missing asset, failed sign-in or duplicate version fails the run.
Each NuGet package and each symbol package has its own job. Use **Re-run failed jobs** to retry failed uploads without repeating successful ones.
If a retry reports a duplicate version, check NuGet.org. The registry may have accepted the earlier upload before the connection failed.
To start a new full run, select **publish** and supply the tag of a published release.

NuGet.org lists `Trulic.Cli` and the six libraries. [ADR-0129](docs/adr/0129-cli-package-visibility.md) explains why the runtime packages stay available by exact version.
After the NuGet uploads, **Publish** unlists the six platform packages and `Trulic.Cli.any` for that version.
It waits for the registry to report all seven as unlisted, then installs and runs the CLI from NuGet.org.

To repeat only this step, select **unlist-cli-runtimes** and supply the published tag.
Run it once per release. Each listed version can keep a package in search results.
If an install fails because a feed excludes unlisted packages, [relist the affected versions](https://learn.microsoft.com/en-us/nuget/api/package-publish-resource#relist-a-package) on NuGet.org.

## Analyzer Suppressions

Project-scoped suppressions live in `.editorconfig`, scoped by path, each with
its reason in a comment. Single-site exceptions use `[SuppressMessage]` with a
`Justification`; see the
[compiler guide](docs/agents/compiler.md#analyzer-suppressions).
