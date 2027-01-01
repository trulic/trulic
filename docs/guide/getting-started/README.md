# Getting Started

[Check your first shipping rule](first-rule.md) or go to the [standalone domain library](#standalone-domain-library-recommended).

[CLI](#standalone-cli) · [Editor](#ide-integration) · [CI](#ci-pattern) · [Project instructions](#project-instructions-for-coding-agents)

Start with the [stable installation](../../../README.md#try-it). To try the development version, [install a nightly](#install-a-nightly) or [build from source](#build-from-source).
For 0.4.0, use the [0.4.0 guide](https://github.com/trulic/trulic/blob/v0.4.0/docs/getting-started.md) or [plan the upgrade to 0.5](../tooling/README.md#upgrade-from-04-to-05).

## What is Trulic?

**Trulic** (from _Truth + Logic_) is a **domain-focused specification language** for expressing business rules and invariants as executable, verifiable logic.

Trulic is **not** a general-purpose programming language. It implements the **domain core / kernel** of an application: what is valid, what transitions are allowed, and how business decisions are derived from inputs. The output is host-language code (e.g., C#), embedded inside a larger application that provides infrastructure, I/O, persistence, and orchestration.

Most business logic is expressed as `pure` functions. When controlled access to system data is required (such as a frozen "now" time, a correlation ID, or a text collation), Trulic provides `contextual` functions with explicitly declared capabilities.

## Quick Example

```trulic emit
module Commerce.Orders

rationale {
    Only a draft order can be submitted. A second submission must fail.
}

type Email: String
    check value.contains("@") rejects InvalidEmail
    verify "valid and invalid addresses" {
        ("test@example.com") == "test@example.com"
        ("invalid") rejects InvalidEmail
    }

union OrderStatus {
    Draft
    Submitted
    Paid
}

error OrderError {
    InvalidStateTransition
}

shape Order {
    Id: Uuid
    Email: Email
    Status: OrderStatus

    example Standard {
        Id: "11111111-1111-1111-1111-111111111111"
        Email: "test@example.com"
        Status: OrderStatus.Draft
    }
}

pure Submit(order: Order): Order
    rejects OrderError
{
    match order.Status {
        Draft => return order with { Status: OrderStatus.Submitted }
        _ => reject OrderError.InvalidStateTransition
    }

    verify "Order Submission" {
        (Order.Standard) == Order.Standard with { Status: OrderStatus.Submitted }
        (Order.Standard with {
            Status: OrderStatus.Submitted
        }) rejects OrderError.InvalidStateTransition
    }
}
```

The examples pass. The separate check for whether any email can meet the constraint reports `Refused`.
The prover cannot interpret `contains` for that check. The default build allows this [refusal](../language/verification.md).

**Key concepts shown:**

- **`type Email`** — a constrained alias that validates at construction
- **`union OrderStatus`** — a closed set of mutually exclusive states
- **`shape Order`** — a domain record with an attached `example` for test data
- **`pure Submit`** — a pure function with an inline `verify` block that checks one success and one rejection
- **`with { Status: OrderStatus.Submitted }`** — immutable update syntax

Each example checks the result for its own inputs. A `verify` block with `forall` asks whether a claim holds for every input in scope. A proof (`proven`) covers that scope under the stated assumptions. A sample (`sampled(N)`) covers only the inputs Trulic tried. See [Beyond `verify`: `verify … forall`](../modeling.md#7a-beyond-verify-verify--forall) in the usage guide.

## Standalone Domain Library (Recommended)

The recommended .NET layout puts your `.trulic` modules in a **standalone domain library** `.csproj` and references that library from every host application (API, worker, persistence adapters, test projects) via `<ProjectReference>` ([ADR-0058](../../adr/0058-standalone-domain-library-boundary.md)).

Run `trulic init` in a new library folder:

```bash
trulic init src/Orders.Domain --name Orders.Domain
cd src/Orders.Domain
dotnet tool restore
dotnet build
dotnet trulic compile
```

`dotnet build` generates C#. `dotnet trulic compile` runs the examples with the CLI version that the project pins.
Read `docs/generated/Orders.Domain.md` for the starter rule. To try the quick example above, replace `domain/Sample.trulic` and repeat both builds.
[Mutation analysis](../language/mutation.md) tries a change to the rule. Would the checks notice it?
[Exploration](../../language-reference.md#6101-explore-extra-inputs) tries extra inputs with the original rule. Run `trulic compile --explore` for details.
Only a [proof](../language/verification.md) covers every input in the claim’s scope.

Then reference `Orders.Domain.csproj` from each host application:

```xml
<ItemGroup>
  <ProjectReference Include="..\Orders.Domain\Orders.Domain.csproj" />
</ItemGroup>
```

An ASP.NET Core application also adds the package `Trulic.AspNetCore`, which [binds requests to the generated types](../integration/README.md#host-integration).

Because `"layout"` in `trulic.json` defaults to `"library"`, the domain library compiles only its `.trulic` modules, required SDK build infrastructure, and handwritten C# files named by an `extern module ... impl "..."` clause. Any undeclared C# file — including linked or explicitly included `<Compile>` files — fails the build with locked error `TRULIC4024`, and unrelated declarations inside a declared `impl` file fail with locked error `TRULIC4025`. Both checks run in Debug and Release builds even when host analyzers are disabled. `trulic compile` checks declared `impl` files too, and leaves `TRULIC4024` to the build when the folder has a `.csproj`. Host applications therefore share one assembly and reach the domain only through its public API, preserving governed construction and C# 15 `closed` hierarchies.

**In-host generation** remains available for incremental adoption or dogfooded projects that keep handwritten C# beside `.trulic` files in one `.csproj`. Pass `--in-host` to `trulic init`, or set `"layout": "in-host"` in `trulic.json`. Public construction and restoration rules (ADR-0053) remain identical.

### Source Generator Setup (Local Project Reference)

When referencing the toolchain directly from a clone of this repository instead of the `Trulic.SourceGenerator` NuGet package:

1. Reference `Trulic.SourceGenerator`, `Trulic.Runtime`, and `Trulic.Compiler` in your `.csproj`. The generator runs inside the C# compiler and needs the other two loaded into the same analyzer context, so each carries `OutputItemType="Analyzer"`. Only `Trulic.Runtime` is also an ordinary reference: the generated code uses it, and your code never calls the compiler.

```xml
<ItemGroup>
  <ProjectReference Include="path/to/Trulic.SourceGenerator.csproj"
                    OutputItemType="Analyzer"
                    ReferenceOutputAssembly="false" />
  <ProjectReference Include="path/to/Trulic.Compiler.csproj"
                    OutputItemType="Analyzer"
                    ReferenceOutputAssembly="false" />
  <ProjectReference Include="path/to/Trulic.Runtime.csproj"
                    OutputItemType="Analyzer" />
</ItemGroup>
```

2. Import the generator's props. A package reference to `Trulic.SourceGenerator` imports them for you; a project reference does not, so add the line yourself:

```xml
<Import Project="path/to/Trulic.SourceGenerator/build/Trulic.SourceGenerator.props" />
```

The props find the root `trulic.json`: the first one in the project folder or a folder above it, up to the folder that holds `.git` (a folder, or the file a worktree or a submodule has). They add that file, every `.trulic` file under the project folder and every `trulic.json` below it as `AdditionalFiles`, and the generator leaves out the files the root's `exclude` globs match, and every file under a folder whose `trulic.json` an exclude glob matches, by the same rule the CLI uses. The source generator cannot read the filesystem, so `trulic.json` reaches it only through these items. With no `trulic.json` in the project folder or above it, the sources build with default settings — except C# input enforcement stays permissive (in-host) so legacy projects without a `trulic.json` do not break silently — and the build warns `TRULIC4011`; run `trulic init` to create a `trulic.json` (default `"layout": "library"`), or add `TRULIC4011` to `<NoWarn>`.

To list the files yourself, set `<EnableDefaultTrulicItems>false</EnableDefaultTrulicItems>` and add them as `AdditionalFiles`. The props still add the root `trulic.json`, and the exclude globs apply to the files you list too: a listed file that one matches is not built, and nothing warns about it.

3. Build your project — the generator parses each `.trulic` file, runs semantic analysis, and emits:
   - **Domain code** — C# classes implementing your types, shapes, and functions
   - **Verification manifest** — the per-module metadata the verification runtime executes for your `verify` blocks, with and without `forall`. A Release build omits it by default (see [Verify rows in a Release build](#verify-rows-in-a-release-build))

`dotnet build` does **not** run your verifications (ADR-0016). Verification reaches you through four verification surfaces: the LSP as you edit (see [IDE Integration](#ide-integration)), `trulic check` for quick CLI feedback on affected examples (see [Standalone CLI](#standalone-cli)), `dotnet test` and Test Explorer (see [Verify rows as tests](#verify-rows-as-tests)), and `trulic compile` in CI (see [Standalone CLI](#standalone-cli)). Only `trulic compile` runs every claim, so only it is the gate.

Compiler errors and warnings from `.trulic` files appear as standard build diagnostics in your IDE and build output.

### Verify rows as tests

`Trulic.Testing` makes a project a Microsoft.Testing.Platform test application (ADR-0025). It reports each `verify` row of the domain projects it references as one test in `dotnet test`, Visual Studio Test Explorer and Rider. It runs rows only: a `verify … forall` claim shows as a skipped test.

These tests run the rules and not your application. To test that your C# saves what the rules decide, [check the host](../integration/README.md#158-check-a-host-against-its-rules) in your xUnit, NUnit or MSTest project.

The project holds no source file. The platform registers one test framework per application, so give the rows a project of their own, such as `YourDomain.Verify.csproj`, beside your xUnit or MSTest project:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Trulic.Testing" Version="<version>" />
    <ProjectReference Include="path/to/YourDomain.csproj" />
  </ItemGroup>
</Project>
```

**A project reference does not bring the package's MSBuild wiring.** NuGet imports the package's `build/Trulic.Testing.props` and `build/Trulic.Testing.targets`; a `ProjectReference` to `Trulic.Testing.csproj`, which a locally built toolchain such as a clone of this repository needs, imports neither. The props make the project an executable and declare the framework's builder hook. Microsoft.Testing.Platform.MSBuild generates the entry point and the registration from that hook, and the targets keep that generation on. Import both and state `OutputType` yourself:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net11.0</TargetFramework>
    <OutputType>Exe</OutputType>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="path/to/Trulic.Testing.csproj" />
    <ProjectReference Include="path/to/YourDomain.csproj" />
  </ItemGroup>
  <Import Project="path/to/Trulic.Testing/build/Trulic.Testing.props" />
  <Import Project="path/to/Trulic.Testing/build/Trulic.Testing.targets" />
</Project>
```

The props set `OutputType` only when they are imported before the SDK sets its `Library` default, as NuGet imports them. An import in the project body comes after that default, so the project states `Exe` itself. Without that line, or without the props, the build still succeeds and the run fails: `dotnet test` refuses a project whose `OutputType` is `Library`, and an `Exe` without the props stops with `The test framework adapter has not been registered`.

**`dotnet test` must run in Microsoft.Testing.Platform mode.** The .NET 11 SDK runs `dotnet test` through VSTest unless `global.json` opts in to the platform. In VSTest mode, the `Trulic.Testing` project fails the run with `Testing with VSTest target is no longer supported by Microsoft.Testing.Platform on .NET 10 SDK and later`, while the VSTest projects beside it still run. Opt in with the `global.json` at the solution root:

```json
{
  "test": { "runner": "Microsoft.Testing.Platform" }
}
```

In this mode every test project in the solution must use the platform: `dotnet test` names each VSTest project and runs nothing. Move each one to the platform runner of its test framework. For MSTest, that is `<EnableMSTestRunner>true</EnableMSTestRunner>` and `<OutputType>Exe</OutputType>`. Until the whole solution moves, keep VSTest mode, keep the rows' project out of the solution that `dotnet test` runs, and run the project as a separate step: `dotnet run --project path/to/YourDomain.Verify.csproj` exits non-zero when a row fails.

#### Verify rows in a Release build

In Release, `TrulicProductionEmit` is `true` by default, and the domain project then emits no verification manifest. A verify project that finds no manifest fails with exit code 10. It cannot tell this cause from a missing `ProjectReference` to the domain project, so its message gives the fix for both. To run the rows, build in Debug, or keep Release and set the property to `false` on the command line:

```sh
dotnet run --project path/to/YourDomain.Verify.csproj -c Debug
dotnet run --project path/to/YourDomain.Verify.csproj -c Release -p:TrulicProductionEmit=false
```

`dotnet test` takes the same `-c` and `-p` options. The property reaches the domain project through its `ProjectReference`. A later `dotnet build -c Release` of your application builds the domain project again without the manifest.

### IDE Integration

The VS Code extension provides language server support for `.trulic` files:

- **Diagnostics** — syntax and semantic errors appear inline as you type
- **Go-to-definition** — jump to shape, type, function, and module declarations
- **Hover documentation** — a declaration's signature and doc comment, and for a function or alias with claims one status line counting its rows and claims by outcome; the module name shows the module's rationale
- **Document symbols** — outline view of shapes, unions, functions, and tags
- **Completions** — suggestions for the unsaved text, with the values that fit the expected type first: in a call or a `verify` row, the parameters and the labels still open; after `rejects`, the declared errors; in a `match`, the cases that no arm covers yet
- **Signature help** — the parameters of the call or `verify` row at the cursor, with the active parameter marked, also after a label in any order
- **Editor actions** — quick fixes and code actions that draft what is missing: `match` cases, a verify block, a row for a declared rejection, boundary rows on the grid a type declares, and argument names. Each draft leaves `___` where you state the result, and the build stays red until you do
- **Semantic tokens** — rich syntax highlighting beyond TextMate grammar
- **Format Document** — the layout of `trulic compile fix`, with the `formatting` settings of `trulic.json`, for the unsaved text of one document. It applies no fix and formats whole documents only. Format on save follows `editor.formatOnSave`; `"[trulic]": { "editor.formatOnSave": true }` turns it on for Trulic alone

1. Install [Trulic from the Visual Studio Marketplace](https://marketplace.visualstudio.com/items?itemName=trulic.trulic), or build it from `vscode-extension/` (press `F5` for a development host, or install the `.vsix`)
2. Ensure `trulic` is on your PATH, or set `trulic.lspPath` in VS Code settings
3. Open any `.trulic` file — the language server starts automatically

For a failed example, [read the trace and compare the values](../tooling/README.md#investigate-a-failed-check-in-vs-code).

## Standalone CLI

Use the standalone CLI to compile `.trulic` files outside a .NET project.
The toolchain and generated code require the .NET 11 SDK and C# 15. The runtime,
source generator and analyzers target `netstandard2.0` for Roslyn host compatibility.

Install the stable CLI from NuGet as a global tool. Make sure the global tools folder is on your PATH.

```bash
dotnet tool install --global Trulic.Cli
trulic --version
```

### Build from source

To try the commands on `main` without a global install, build the CLI and the two packages for a new library.
Run these commands from an empty folder with a POSIX shell.

```bash
git clone https://github.com/trulic/trulic.git
feed="$PWD/packages"
for project in Runtime SourceGenerator Cli; do
  dotnet pack "trulic/src/Trulic.$project" -c Release -o "$feed"
done
version=$(dotnet msbuild trulic/src/Trulic.Cli/Trulic.Cli.csproj -t:MinVer -getProperty:MinVerVersion)
dotnet tool install Trulic.Cli --tool-path ./tools --source "$feed" --version "$version"
export PATH="$PWD/tools:$PATH"
trulic --version
```

Use the [same project steps as for a nightly](#local-feed) with this `feed`.
In this shell, `trulic` now selects the local build even after you change folders. In another shell, use the full path to the executable in `tools`.

### Run the CLI

Use `trulic --help` to see which commands your version supports.

`trulic compile` builds one **system**. It finds the first `trulic.json` at or above the current folder and stops at `.git`.
It reads the `.trulic` files below that root, except for `bin/`, `obj/`, `.git/`, `node_modules/` and [excluded paths](#where-trulicjson-fits).
Without a root, the build exits 1 and asks you to run `trulic init`. The commands `guide`, `explain` and `compare OLD NEW` need no project. [Compare two rules](../tooling/README.md#compare-two-rules) inside a project.

```bash
# Quick feedback during an edit: check source errors and run only the examples
# affected by your edit (or a named rule/module), without modifying docs or baselines
trulic show Commerce.Shipping.ShippingFee --review
trulic map
trulic check
trulic check Commerce.Shipping.ShippingFee
trulic check Commerce.Shipping.FreeShippingFrom --callers
trulic check --errors-only

# Find open business questions and check the reviews
trulic decisions list --open
trulic decisions check

# Build the system: analyze it, run every claim through the unified runtime
# (ADR-0002), render its docs into docs/generated and check mutations
# even when the system has no mutation baseline
trulic compile

# Write reports for CI: TRX or JUnit XML, Cobertura coverage over the .trulic
# sources (see docs/coverage.md), diagnostics with their fixes, checked Z3 proof artifacts
trulic compile --report junit=results.xml
trulic compile --report trx=results.trx --report cobertura=coverage/trulic.xml
trulic compile --report diagnostics=diagnostics.json
trulic compile --report proofs=proof-artifacts

# Record the mutation baseline so later builds can reuse current measurements.
# (see language-reference §6.12)
trulic compile --update-baseline

# Apply the automatic fixes and reprint every source in the canonical format
trulic compile fix
trulic compile fix --check

# Preview the upgrade from 0.4 with the 0.5 CLI
trulic migrate --from 0.4 --to 0.5

# Find an input that distinguishes two rules in this project
trulic compare rules Fees.Original Fees.Revised

# Replay one rule in two project directories
trulic compare revisions ./baseline ./candidate Commerce.Orders.Order.Pay

# Check an independent policy and recheck earlier limits
trulic compare policy ./baseline ./candidate Shop.Discount --policy ./request
trulic compare limits ./baseline ./candidate Examples.MutationStrengthened.ParcelFee

# Find limits on numeric results that no claim states
trulic discover

# Report the evidence that a build lost against an accepted one
trulic compare accepted/docs.json docs/generated/docs.json

# Bind the package of a domain library to the docs of its exact rules
trulic release bin/Release/Orders.Domain.1.2.0.nupkg

# Print what a diagnostic code means, with an example and its corrections
trulic explain TRULIC3020

# Read a short guide to the language of the installed version, offline
trulic guide
trulic guide traps
```

**`compile fix --check` runs no verify row.** It checks the canonical format and the automatic fixes, and fails when either would change a file. A row `trulic compile fix` would add for an untaken outcome is the exception: `trulic compile` reports that outcome as `TRULIC3005` and names the row, so a CI that runs `compile fix --check` and then `compile` runs the rows once.

<a id="focused-checks"></a>

[`trulic show`](../tooling/README.md#inspect-one-rule-before-an-edit) reads one rule without a build. Add `--review` for callers, examples and any current results.
See [Business decisions](../language/decisions.md) to record a question and approve the example that checks the answer.
`trulic map` lists the current declarations. [Trace calls from a .NET application](../tooling/README.md#trace-calls-from-a-net-application) to see which rules checkout can reach.

**`trulic check` gives fast edit-loop feedback without replacing the build.** It checks parse and semantic errors (`--errors-only`) and runs concrete `verify` examples through the shared verification runtime, using the Core-IR evaluator for pure rules with compiled fallback when needed ([ADR-0118](../../adr/0118-focused-cli-checks.md)). With no arguments, `trulic check` diffs Logic Hashes against `.trulic/check-cache/` (seeded by both `trulic check` and `trulic compile`), runs only the affected examples, prints one dependency path per affected rule, and widens to all own examples whenever the affected set is uncertain. Pass one or more rule, type, or module names to narrow manually, `--callers` to include transitive callers, `--example` or `--line` to select a specific block or row, `--all` or `--fresh` to run without narrowing or reuse, and `--explain` to list every dependency path, unselected rule, and each reused or recomputed example with the reason it ran again (changed Logic Hash, edited example, changed settings, new toolchain, missing result, forced fresh, or unknown reason, with protected values and labels omitted). It reports fresh results, reused results, unselected rules, and omitted checks separately, and leaves source files, `docs/generated`, and `mutation-baseline.json` untouched. Run `trulic compile` for the full build.

<a id="repeat-a-failure"></a>

**Repeat a failure.** Use `trulic check --compact` for text or `trulic check --json` for a tool.
Both options also work with `trulic compile` and `trulic compile replay <file>`.
They change only the output. If you give both, `--json` takes precedence.

For example, the fee at 5,000 cents changes from 0 to 490. The report shows the expected and actual fees.
It gives the selected branch or rejection and public decision IDs when available.
The repeat command can be `trulic check Commerce.Shipping.Fee --line 10 --fresh`.
It runs all examples of that rule on line 10, even if another rule uses the same example name.
Finish with `trulic compile` for the full build.

The [JSON report](../../spec/compact-diagnostics.schema.json) is one document on standard output, without progress.
Read `result` and `exitCode` together. A [replay](../../language-reference.md#6102-replay-a-failure) with `reproduced` and exit 0 confirms the failure.
A focused pass covers only the selected examples. See `omitted` for the checks it skips or `memberOmissions` for each workspace member.

- `totals` counts findings by severity and verification results by state. A diagnostic can explain a failed result. Do not add these counts.
  The verified count includes samples. The build counts skipped claims and exploration failures separately.
  Only `check` divides examples into fresh, reused and outside the selection.
- Each finding gives available details. Files are relative to the project or workspace. Lines, columns and rows start at 1.
  A row number counts from the start of its block. Length counts UTF-16 code units.
- Run `rerun.command` with `rerun.arguments` as separate arguments from the same directory on the same source.
  Check `rerun.scope` first. A workspace repeat selects that line across members because two members can declare the same rule.
  A claim can require the full build.
  Trulic omits protected evidence. If it cannot supply a command, `unavailable` explains why.

**There is one build.** `trulic compile` checks the `verify` rows, `verify … forall` claims and module checks. It shares the proof cache under `.trulic/` with the language server.

After a parse error, analysis error, failed claim or unmet obligation, the build tries to replace `docs/generated` as a unit. The index reports the failure, diagnostics, valid independent modules and unavailable modules. See [publication](#publication) before you share the guide.

**`verify.failOn` in `trulic.json` selects the failing states.** The default set holds `failed` and `unverified`. An optional refusal gives a warning. A refusal to prove required decision coverage stops the build. `"verify": { "failOn": ["failed", "unverified", "refused"] }` adds `refused`. With `["failed"]`, an unverified claim leaves the set, but an [unverified `verify` row still fails the build](../../language-reference.md#612-mutation-analysis). Use `"sampled"` to fail a `forall` claim that Z3 refused and sampling held. Use `[]` for the empty set. A value outside those states is an error (`TRULIC4001`).

**The build also checks extra inputs.** [Exploration](../../language-reference.md#6101-explore-extra-inputs) uses the evaluator and a fixed seed.
Run `trulic compile -v` to see which rules the search could check. Use `--explore-engines both` in CI to compare the evaluator with generated C#.
Use `--no-explore` to skip this search for one build. The claims and mutation checks still run.

**The build lists limits that no claim states.** For example, every shipping fee is at most 490. [Such a limit](../tooling/README.md#find-limits-that-no-claim-states) describes the current code and never fails a build.
Use `--no-discover` to skip this search.

**The verdict names the states it left out.** For example, `Build passed (1 refused excluded by the default failing set — see the rows above).` The [minimum evidence rules](../../language-reference.md#661-contract-verification-obligations) still apply with `[]`. A surviving mutation fails the build, even on a private helper.

**A system with no source is an error.** A `trulic.json` whose root holds no `.trulic` file, or whose `exclude` globs drop every one, is reported as `TRULIC4014` and the build exits 1: a system that a rename emptied is a defect in the pipeline, not a pass.

**A run that evaluated no row says so.** A system whose declarations carry no verification measures nothing. That is legal, so the exit code stays 0, but the verdict reads `Build passed (0 rows evaluated — no declaration in this tree carries a verification, so a passing suite is not evidence).` and a JUnit or TRX report carries the same sentence beside its zero counters. Read it as an unmeasured system, not a clean one.

<a id="ci-reports"></a>

**Use the exit code to gate CI.** JUnit and TRX include the results of the whole build. A report can fail to reach disk. Treat an old file as stale if the command cannot replace it.

| Result | JUnit | TRX |
| --- | --- | --- |
| Verified example or claim | Pass | `Passed` |
| Failed or unverified example or required claim | `failure` | `Failed` |
| Optional refusal, or failed or unverified claim that the build excludes | `skipped` | `NotExecuted` |
| Unmet obligation, error diagnostic or failed mutation check | `failure` | `Failed` |
| Confirmed defect or assertion violation during exploration | `failure` | `Failed` |
| Confirmed engine disagreement or contradiction of a proof during exploration | `error` | `Error` |
| Verification infrastructure error, cancellation or output failure | `error` | `Error` |

Exploration adds a separate result for each confirmed failure. A proof can pass while the rule overflows outside its filter.

Two fee examples can pass while a change from `>` to `>=` survives at 20 kg.
Each report then has three results, with one failure for `TRULIC3017`.
A failed example keeps its result. Its declaration gets a separate failure for the skipped mutation check.
A stricter `verify.failOn` adds a failure for an optional refusal or a sample and keeps the original claim result.
If you also raise the diagnostic to an error, the report counts the failure once.
A mandatory claim and its diagnostic count once. The detail gives the claim state, even when the verifier refused the claim.
Report totals include build checks. Only the examples supply example evidence.

A workspace keeps completed results if a member fails.
A configuration or compilation error can stop a run before verification.
The report names missing obligations individually and summarizes other causes in `trulic compile (aborted)`.
Ctrl+C exits 130. A write failure fails the command and appears in any other writable test report.
Invalid command lines write no reports.

<a id="diagnostics-report"></a>

**A diagnostics report gives a tool the fixes that the editor offers.** `--report diagnostics=FILE` writes JSON for each diagnostic, also when the build fails. An entry holds the code, the severity, the location, the message, the help line, a link and the fixes. Each fix is a list of text edits and says when it applies:

| `applies` | Meaning |
| --- | --- |
| `automatic` | `trulic compile fix` makes the same change |
| `choice` | The change states intent, such as an expected result or which name to keep. A person decides |

```json
{
  "code": "TRULIC2232",
  "severity": "warning",
  "message": "`Shop.Money` is imported, but nothing in this module uses it",
  "help": null,
  "file": "order.trulic",
  "line": 2,
  "column": 1,
  "link": "https://github.com/trulic/trulic/blob/main/docs/diagnostic-codes.md#trulic2232",
  "fixes": [
    {
      "title": "Remove the import of `Shop.Money`",
      "applies": "automatic",
      "edits": [
        { "file": "order.trulic", "startLine": 2, "startColumn": 1, "endLine": 3, "endColumn": 1, "newText": "" }
      ]
    }
  ]
}
```

The report hides each value that the generated documentation [hides](../../language-reference.md#redaction). If a module or its imports use a redacting tag, the report leaves out a fix that writes source of the module again, such as `Format the file`. `trulic compile fix` still makes that fix.

Lines and columns start at 1, a column counts UTF-16 code units, and the end of an edit is not part of it. Apply one fix, then build again: two fixes can change the same text.
A failed claim or extra input is not a diagnostic. Read it in the JUnit or TRX report. The [schema](../../spec/diagnostics-report.schema.json) defines every field, and its [changelog](../../spec/diagnostics-report.CHANGELOG.md) names each change.

**The mutation step shows its progress.** It prints its plan first, then a live display on a terminal or a line in a log when a phase passes into a new tenth; `--verbose` adds each survivor as it is found and the slowest declarations. The first Ctrl+C stops the build, prints what it measured and exits 130; the next build reuses the finished variant runs the outcome cache keeps. See [§6.12](../../language-reference.md#612-mutation-analysis).

**A declaration whose rows fail is not measured further.** When a function's own `verify` row fails, its `verify … forall` claims are skipped and render as `_[skipped: rows failed]_`, and the mutation step leaves the declaration out. A failed or unverified `verify` row fails the build even with `verify.failOn` set to `[]`. The build still checks other declarations.

When a verification fails, `trulic compile` re-runs that row and prints the parameter and `let` binding values that produced the failure inline beneath it — a value-level trace, no debugger or breakpoints (see language-reference §6.11). Runtime faults also resolve back to the `.trulic` line via emitted `#line` mapping.

### Previews and nightlies

The default install selects the stable release. Use the same Trulic version for the CLI and project packages.

For a **preview**, choose a version from [GitHub Releases](https://github.com/trulic/trulic/releases).
Replace `VERSION` with its exact version without the `v` prefix in
`dotnet tool install --tool-path ./preview Trulic.Cli --version VERSION`.
In VS Code, select **Switch to Pre-Release Version** for Trulic to follow the latest preview.
Set `trulic.lspPath` to the absolute path of the matching CLI. On Windows, select `trulic.cmd` if the SDK installs that launcher in the tool folder.

#### Install a nightly

Sign in to GitHub. On the website, select **Download nightly** above the development guide for the build that matches it.
For the latest build, open the newest [successful Nightly run](https://github.com/trulic/trulic/actions/workflows/nightly.yml?query=branch%3Amain+is%3Asuccess).
Select **Download the latest nightly** in the summary.

Extract the archive into an empty `nightly` folder outside the Trulic repository.
Run these commands from its parent to try the build in a new project.

```bash
feed="$PWD/nightly"
version=$(cat "$feed/version.txt")
dotnet tool install Trulic.Cli --tool-path ./tools --source "$feed" --version "$version"
export PATH="$PWD/tools:$PATH"
trulic --version
```

Check `commit.txt` before you use instructions from `main`. A successful run can reuse an earlier build.
For the matching guide, open that commit on GitHub and select `docs/guide/getting-started/README.md`.

<a id="local-feed"></a>

For a nightly or a local build, keep the same shell and folder. Use the package folder for both restores.

```bash
trulic init Shipping.Domain
cd Shipping.Domain
dotnet tool restore --add-source "$feed"
dotnet build --source "$feed" --source https://api.nuget.org/v3/index.json
dotnet trulic compile
```

For later restores, [add the folder as a package source](#pin-the-cli-version-with-dotnet-toolsjson).
For a nightly, install the included VSIX with **Extensions: Install from VSIX** and set `trulic.lspPath` to the nightly CLI as for a preview.
The nightly archive includes the documentation and agent skill. Keep a copy if you need it beyond 30 days.

## Solution-Wide Documentation Generation

For teams running Trulic across multiple domain libraries in one solution, give each domain library its own `trulic.json` and create a workspace `trulic.json` at the solution root with `trulic init --workspace` (see [ADR-0050](../../adr/0050-projects-references-and-workspaces.md)). Each member keeps its own standalone library boundary (`"layout": "library"` by default) and references, while `trulic compile` at the workspace root compiles every member in reference order and renders **one merged doc set** in `docs/generated` under the workspace root.

Cross-module merge behaviour — requirements coverage, governance views — only works when all modules are seen in a single build, which is why there is no option to render part of a system.

### What a build writes, and what it overwrites

[Follow a requirement](../language/documentation.md) from the index to its examples, or [read the evidence](../language/evidence.md) for a transition.

A build writes the formats `docs.formats` in `trulic.json` names. The default, `["markdown"]`, writes one `<Full.Module.Name>.md` per module, [`GLOSSARY.md`](../../language-reference.md#225-what-the-rendered-pages-add), `REQUIREMENTS.md`, [`EVENT-FLOW.md`](../../language-reference.md#225-what-the-rendered-pages-add) and `GOVERNANCE.md` when those views have entries, and a `README.md` indexing the modules it wrote — `README.md` rather than `index.md` because that is the file a directory view renders. `"json"` adds `docs.json`, the artifact for tools, and `"html"` adds `index.html`: every page, a sidebar and a filter on one page that works offline (language reference §2.2.5). `"openapi"` adds `openapi.json`, which [describes the errors of each parser](../integration/README.md#describe-the-errors-in-openapi) for the clients of an API. A list with neither `"markdown"` nor `"html"` writes no page a reader opens, so it warns TRULIC4012, which the `diagnostics` map can raise to an error or silence. Nothing in the output carries a timestamp, so a build of unchanged sources rewrites the same bytes.

```json
{
  "docs": { "formats": ["markdown", "json"] }
}
```

**Source access after v0.4.** For an offline page, set `"docs": { "formats": ["html", "markdown", "json"] }`.
Run these commands separately and copy each guide before the next build.

```sh
trulic compile
trulic compile --docs-source embedded
```

The first build omits listings and source links by default. The second includes eligible declarations.
Use `"source": "links"` under `docs` for local links alone. A member can limit a workspace request.
Formulas, checks and examples can reveal business rules. [Protect confidential functions](../../language-reference.md#96-generated-documentation-governance-406) before you share the guide.

The index nests the modules by name segment: a heading for each name prefix that two or more modules share, and a chain of prefixes with one module under it collapsed into one entry. An entry gives the module name under its heading, the worst verification outcome across the claims of that module, and the first sentence of its rationale. The first sentence ends at a `.`, `?` or `!` outside a link that a space and a non-lowercase character follow, so `U.S. GAAP` ends it at `U.S.`. Write `U.S\. GAAP` to keep the sentence whole: the escaped terminator does not end a sentence, and the page renders it as `U.S. GAAP`. A module without a rationale is its link alone, and one that declares a `rationale` block and leaves it empty reads `_empty rationale_`. The index also states the numeric model once for the system. A module that makes no claim reads `_[no claims]_`. A module that makes a claim the run did not answer reads `_[no result]_`, which is a different fact from a module that claims nothing.

**`docs/generated` belongs to the tool.** The build prepares a temporary folder to replace `docs/generated`. A successful replacement removes obsolete module pages and any files you added. Keep hand-written pages elsewhere. If a lock prevents replacement, the build reports an error and leaves the old folder in place.

<a id="publication"></a>

**Publication.** Publish only the contents of `docs/generated` under the project or workspace root.
Require this run’s `Docs: … file(s) written` confirmation and a successful exit for a release.
A failed verification can still replace the guide with a failure report. Inspect it internally.
If replacement fails, the previous guide can remain. Stop publication even if the files exist.
Keep reports, source downloads and backup folders separate. A rebuild cannot revoke copies you already distributed.

For a large guide, [measure how long readers wait to open the file and find a rule](../../../src/Trulic.Benchmarks/OfflineGuide/README.md).

### Pin the CLI version with `dotnet-tools.json`

`trulic init` creates a tool manifest. For a local build or nightly, keep all the packages together, including the CLI packages for each platform you use.
Add that folder as a NuGet source in your repo's `nuget.config`:

```xml
<configuration>
  <packageSources>
    <add key="trulic-local" value="path/to/packed/packages" />
  </packageSources>
</configuration>
```

If you have no manifest, create `.config/dotnet-tools.json` with the exact package version:

```json
{
  "version": 1,
  "isRoot": true,
  "tools": {
    "trulic.cli": {
      "version": "<packed-version>",
      "commands": ["trulic"]
    }
  }
}
```

`dotnet tool restore` installs that version on any machine, and `dotnet trulic ...` invokes it.

### CI pattern

After checkout and .NET 11 setup, restore the CLI that the project pins.
Set the working directory to the folder with `trulic.json`. Use `.` for a project at the repository root.

```yaml
- name: Restore and check the domain
  working-directory: src/Orders.Domain
  run: |
    dotnet tool restore
    dotnet trulic compile fix --check
    dotnet trulic compile --report junit=results.xml
```

`trulic init` writes no CI workflow, and the `.gitignore` it writes leaves out `docs/generated`: every build renders that folder, so it is output, like `bin/`. A project that commits the folder instead, as this repository does, adds one step after the build that fails when the committed docs differ from what the build rendered:

```yaml
- name: Fail when the committed docs drifted
  working-directory: src/Orders.Domain
  run: |
    git add --intent-to-add -- docs/generated
    git diff --exit-code -- docs/generated
```

The `trulic.json` that `trulic init` writes holds only the `$schema` link, so every setting has its default: `"layout": "library"` (standalone domain library), four-space indentation, and Markdown docs. Pass `trulic init --in-host` to write `"layout": "in-host"`.

### Where `trulic.json` fits

Try the [project settings](../configuration.md) with one pickup rule.
See how to [use folder names](#let-folders-supply-part-of-the-name) in module names.
For CI, [read coverage and complexity](../tooling/README.md#read-coverage-and-complexity-in-ci)
and [inspect the JSON artifact](../tooling/README.md#read-json-documentation-in-a-tool).

Every project must meet the [minimum evidence rule](../../language-reference.md#661-contract-verification-obligations).
If you try to lower a required check, `TRULIC4006` identifies the ignored setting.

`trulic.json` (per-repo configuration) marks the root of the system: every command walks up from the folder it runs in to the first one. Use its `trackers` map to declare issue-tracker URL templates (so the IDs in a `fulfills(...)` clause render as links in the generated docs; see [§6.8](../../language-reference.md#68-the-fulfills-keyword-requirement-traceability)), to adjust advice (`"diagnostics": { "TRULIC6006": "error" }` raises a row label warning to an error), and to set a project-wide `namespace_prefix` that prepends your org's namespace to every module's generated C# (e.g. `"namespace_prefix": "Acme.Billing"` makes module `Refunds` emit into `Acme.Billing.Refunds`). Its `exclude` list names the `.trulic` files under the root that are not part of the system, such as test fixtures: `"exclude": ["samples/bad/**", "tests/fixtures/**"]`. A glob is relative to the root with `/` separators; `**` matches any number of folders, `*` any characters within one name and `?` one character. Matching is case-sensitive on every operating system, and there is no negation. A glob that matches no file is an error (`TRULIC4010`), so a stale entry cannot hide. A second `trulic.json` below the root is an error (`TRULIC4013`) unless an `exclude` glob matches it or a workspace lists both (below); an excluded folder is then a project of its own, which a command run inside it acts on, and the outer project leaves every file in it alone. The optional `trulic_lang` field records the toolchain version used to write the source. It is informational.

**Projects, references and workspaces** ([ADR-0050](../../adr/0050-projects-references-and-workspaces.md)). One `trulic.json` is one project: it compiles to one host unit, in .NET the assembly of the `.csproj` in its folder. A project that imports another project's modules lists that project's folder in `references`, and in .NET the `.csproj` has the matching `<ProjectReference>`:

```json
{ "references": ["../Billing"] }
```

A module imports only from its own project and the projects its project references (`TRULIC2195`), and only what they export: a declaration that is not `private` and not a bare `extern` (`TRULIC2196`). `trulic compile` in the project reads the referenced modules to resolve names, but reports, verifies and documents only its own, and `trulic compile fix` changes only its own files; a reference that does not analyze clean under its own settings is one `TRULIC4018`, an error no setting lowers. A folder that holds no other project is `TRULIC4015`, and a cycle is `TRULIC4016`. `dotnet build` compiles each project the same way: the source generator reads the modules of the `<ProjectReference>` projects whose folder holds a `trulic.json`, emits only the project's own modules, and reports `TRULIC4020`, an error no setting lowers, where `references` and those `<ProjectReference>` items disagree. A `<ProjectReference>` with `ReferenceOutputAssembly="false"`, such as one that loads a project as an analyzer, is not one of them. A `trulic.json` with `projects` is a workspace: it lists member folders below it, owns no module (`TRULIC4019`), and gives its settings to every member. A member may sit inside another member, and the outer member then leaves the inner member's folder alone. A member's `diagnostics` and `trackers` merge with the workspace's entry by entry, and any other key the member writes replaces the workspace's value. `trulic compile` in the workspace folder compiles every member in the order of its references, writes one set of `--report` files with paths from the workspace folder, and writes one `docs/generated/` under the workspace folder, with the formats of the workspace's `docs`, the docs of every member and the links between them. It writes no docs under the members. Each member keeps its own `mutation-baseline.json`. A module name is unique across the members and the projects they reference (`TRULIC2060`), and two members that link one tracker prefix to different URLs is `TRULIC4021`. `trulic compile fix` in the workspace folder fixes every member. `trulic init --workspace` writes a workspace whose `projects` are the folders below that hold a `trulic.json`, and `trulic init` in a folder below a workspace that does not list it says to add the folder.

### Let folders supply part of the name

By default, the header gives the whole module name. To organize modules
by folder, try this in a separate project. Use the first [delivery module](../language/modules.md) as its only source file. Save it at
`domain/billing/Delivery.trulic` and change the header to `module Delivery`.
Add these entries to `trulic.json`.

```json
{
  "module_names": { "mode": "folders", "root": "domain", "prefix": "Shop" },
  "namespace_prefix": "Host"
}
```

Run `trulic compile`. The prefix, folder below the root and declared
name give `Shop.billing.Delivery`. Import that name in Trulic.
The C# namespace is `Host.Shop.billing.Delivery`. A namespace prefix
alone changes no import.

Moving this file to `domain/sales` changes its identity to
`Shop.sales.Delivery`. Update imports and qualified references.
Keep every module under the root (`TRULIC2071`). Folder names preserve
case and turn hyphens into underscores. Avoid siblings such as
`mail-order` and `mail_order` (`TRULIC2073`).

## Project instructions for coding agents

Use project instructions if you want an agent to follow the CLI that the project pins.
The block points to `dotnet trulic guide` and `dotnet trulic --help`. These commands use the installed version.
Run these commands in the folder with the tool manifest.

```bash
dotnet tool restore
dotnet trulic instructions
```

Check the destination and the proposed block. Repeat the command with `--apply` and the token from the preview.
The default file is `AGENTS.md`. To choose another file, use `dotnet trulic instructions CLAUDE.md`.
Use a UTF-8 file in an existing folder under the project root. The path must be relative and free of links.

The block tells the agent to check decisions and independent examples before an edit.
If two policies disagree, the agent should ask which result you expect before it changes the rule.
The instructions distinguish a [focused check](#focused-checks) from the full build.

After a CLI upgrade, run `dotnet trulic instructions` again with the same file. If it reports no change, keep the block.
To preview removal, add `--remove` to the same command.
Removal keeps the file and all text outside the block. A file change invalidates the preview.
If the markers or contents differ, resolve the conflict by hand. Keep local notes outside the markers.
Neither `trulic init` nor a tool restore adds instructions.

## Agent Skill (Optional)

Install the optional skill once if your agent supports skills. It asks the project CLI for commands, syntax and examples.
Two projects can share the same skill and use different Trulic versions. The skill does not install or update the CLI.

Use the skill from 0.5.1 or later. The version in the archive name identifies its source release.
It does not have to match the project's CLI. Choose `.claude/skills` for Claude Code or `.agents/skills` for Codex.

Run these commands at the repository root. If you already have a Trulic skill, review local edits before you replace it.

```bash
version=0.5.1
mkdir -p .claude/skills
curl -fLO "https://github.com/trulic/trulic/releases/download/v$version/trulic-skill-v$version.zip"
unzip "trulic-skill-v$version.zip" -d .claude/skills
```

If your old `trulic/SKILL.md` has `metadata.trulic-version`, replace it once to switch to this workflow.
After a CLI upgrade, restore the project tool. Keep the skill. Run `dotnet trulic guide` in the project to see its topics.
For older tools without a guide, use their help and the project's own examples.

## Curated Examples

The repository includes focused examples in the `examples/` directory:

- `examples/Shared.trulic` — shared aliases used by other modules via imports
- `examples/Core.trulic` — core modeling patterns (traits, transitions, deep updates, decision table, division/rounding)
- `examples/EventsAndProjections.trulic` — write-side event emission and read models
- `examples/Governance.trulic` — typed tags, governance metadata, and sanitization boundaries
- `examples/AdvancedPatterns.trulic` — contextual capabilities, generic envelopes, and bytes usage

## Next Steps

- [Language guide](../language/README.md) — short topics that `trulic guide` prints offline
- [Worked examples](../worked-examples/README.md) — change a rule and check the result
- [All guides](../README.md) — domain modeling, integration and tooling
- [Language Reference](../../language-reference.md) — full syntax and type system specification
- [Design Philosophy](../../design-philosophy.md) — core principles and design decisions
- [Architecture & Tooling](../../architecture.md) — compiler pipeline and host integration
