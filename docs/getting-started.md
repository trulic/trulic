# Getting Started

> [Back to README](../README.md)

## What is Trulic?

**Trulic** (from _Truth + Logic_) is a **domain-focused specification language** for expressing business rules and invariants as executable, verifiable logic.

Trulic is **not** a general-purpose programming language. It implements the **domain core / kernel** of an application: what is valid, what transitions are allowed, and how business decisions are derived from inputs. The output is host-language code (e.g., C#), embedded inside a larger application that provides infrastructure, I/O, persistence, and orchestration.

Most business logic is expressed as `pure` functions. When controlled access to system data is required (such as a frozen "now" time, a correlation ID, or deterministic randomness), Trulic provides `contextual` functions with explicitly declared capabilities.

## Quick Example

```trulic emit
module Commerce.Orders

rationale {
  Order submission follows a strict state machine to ensure
  payment is collected before fulfillment. Draft orders can
  be submitted once all validation passes.
}

type Email: String
  check value.contains("@")
  rejects InvalidEmail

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

shape User {
  Id: Uuid
  Role: String

  example Standard {
    Id: "22222222-2222-2222-2222-222222222222"
    Role: "Customer"
  }
}

pure Submit(order: Order, actor: User): Order rejects OrderError
  verify "Order Submission" {
    // Success case - implicit Ok() unwrapping
    (Order.Standard, User.Standard) == Order.Standard with { Status: OrderStatus.Submitted }

    // Error case - using rejects operator
    (Order.Standard with { Status: OrderStatus.Submitted }, User.Standard) rejects OrderError.InvalidStateTransition
  }
{
  match order.Status {
    Draft => return order with { Status: OrderStatus.Submitted }
    _     => reject OrderError.InvalidStateTransition
  };
}
```

**Key concepts shown:**

- **`type Email`** — a constrained alias that validates at construction
- **`union OrderStatus`** — a closed set of mutually exclusive states
- **`shape Order`** — a domain record with an attached `example` for test data
- **`pure Submit`** — a pure function with an inline `verify` block proving both the success path and error path
- **`with { Status: OrderStatus.Submitted }`** — immutable update syntax

Beyond the row-by-row `verify` shown here, Trulic has two further verification tiers — `proof` (SMT-checked over a whole input domain) and `conjecture` (sampled) — with a refusal model that never reports a green proof it did not establish. See [Beyond `verify`: `proof` and `conjecture`](usage-guide.md#7a-beyond-verify-proof-and-conjecture) in the usage guide.

## Source Generator (Recommended)

The primary way to use Trulic is as a **.NET Source Generator**. Add it to your C# project and `.trulic` files are compiled into C# automatically during build — no separate CLI step needed.

### Project Setup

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

2. Add your `.trulic` files — and your `trulic.json`, if you have one — as `AdditionalFiles`:

```xml
<ItemGroup>
  <AdditionalFiles Include="domain/**/*.trulic" />
  <AdditionalFiles Include="trulic.json" />
</ItemGroup>
```

The source generator cannot read the filesystem, so `trulic.json` only reaches it through this item — without it, project-wide settings like `namespace_prefix` apply to `compile verify`/`compile docs` but not to source-generated code.

3. Build your project — the generator parses each `.trulic` file, runs semantic analysis, and emits:
   - **Domain code** — C# classes implementing your types, shapes, and functions
   - **Verification manifest** — the per-module metadata the verification runtime executes for your `verify`, `proof`, and `conjecture` blocks

`dotnet build` emits code and the manifest; it does **not** run your verifications (ADR-0016). Verification reaches you through two channels: the LSP as you edit (see [IDE Integration](#ide-integration)) and `trulic compile verify` in CI (see [Standalone CLI](#standalone-cli)).

Compiler errors and warnings from `.trulic` files appear as standard build diagnostics in your IDE and build output.

### IDE Integration

The VS Code extension provides language server support for `.trulic` files:

- **Diagnostics** — syntax and semantic errors appear inline as you type
- **Go-to-definition** — jump to shape, type, function, and module declarations
- **Hover documentation** — see type signatures and doc comments on hover
- **Document symbols** — outline view of shapes, unions, functions, and tags
- **Completions** — context-aware suggestions for keywords, types, and functions
- **Semantic tokens** — rich syntax highlighting beyond TextMate grammar

1. Install the extension from `vscode-extension/` (press `F5` for dev host, or install the `.vsix`)
2. Ensure `trulic` is on your PATH, or set `trulic.lspPath` in VS Code settings
3. Open any `.trulic` file — the language server starts automatically

## Standalone CLI

Trulic also provides a standalone CLI for compiling `.trulic` files outside of a .NET project. It requires the .NET 10 SDK.

The CLI is not published to NuGet. Pack it from a clone of this repository and install the package as a global tool from that folder:

```bash
git clone https://github.com/trulic/trulic.git
dotnet pack trulic/src/Trulic.Cli -c Release -o trulic/artifacts/packages
dotnet tool install --global Trulic.Cli --add-source trulic/artifacts/packages --prerelease
```

`trulic` is then on your PATH. To run it without installing, replace `trulic <command>` below with `dotnet run --project trulic/src/Trulic.Cli -c Release -- <command>`.

```bash
# Run all verifications through the unified runtime (ADR-0002)
trulic compile verify --input ./domain

# Emit TRX / JUnit XML for CI integration
trulic compile verify --input ./domain --logger trx
trulic compile verify --input ./domain --logger junit

# Choose the states that fail the build. --fail-on ADDS to the default set
# failed,unverified; --fail-on-only REPLACES it, and carries the empty set.
trulic compile verify --input ./domain --fail-on refused
trulic compile verify --input ./domain --fail-on-only failed
trulic compile verify --input ./domain --fail-on-only none

# Accept a directory that holds no .trulic file (without the flag it fails)
trulic compile verify --input ./domain --allow-empty

# Emit a Cobertura coverage report over the .trulic sources (see docs/coverage.md)
trulic compile verify --input ./domain --coverage ./coverage/trulic.xml

# Export checked Z3 proof artifacts for verified proof claims
trulic compile verify --input ./domain --proof-artifacts ./proof-artifacts

# Parse and analyze without executing verifications
trulic compile check --input ./domain

# Measure the verify surface's distinguishing power (mutation analysis,
# see language-reference §6.12; ratchet mode is the intended CI gate)
trulic compile mutate --input ./domain
trulic compile mutate --input ./domain --fail-on-new mutation-baseline.json

# Write the generated C# to a directory (source-based alternative to the
# build-time source generator; byte-identical output)
trulic compile emit --input ./domain --output ./Generated

# Render living documentation (JSON + Markdown + Mermaid state diagrams)
trulic compile docs --input ./domain --output ./docs-out
```

**The gate commands refuse an empty tree.** `compile verify`, `compile check`, `compile format --check` and `compile mutate` exit non-zero when the input directory holds no `.trulic` file, and the message names the directory. A directory that a rename emptied or removed is a defect in the pipeline, not a pass, so `compile verify` writes the same failing suite for both. Pass `--allow-empty` where a tree legitimately holds no module.

**Read what `--allow-empty` writes.** The flag says the empty tree is expected, so `compile verify` runs on and reports an empty run: `--logger` writes a suite of zero tests that a publisher reads as **passing**, and `--coverage` writes a report with zero lines and a 100% rate that a threshold reads as passing. The console names the empty tree first, but an artifact consumer sees only the artifact. Use `--allow-empty` where that reading is correct, and leave it off where the empty tree is the accident the gate exists to catch.

**The `--fail-on` family selects the failing states.** The default set holds `failed` and `unverified`; `refused` is warning-level. `--fail-on <states>` adds the named states to that set, so `--fail-on refused` is strictly stricter and still fails on a failed row. `--fail-on-only <states>` replaces the set, which is the only way to drop a default state, and `--fail-on-only none` is the explicit empty set. The two flags together are an error, and so is `none` on `--fail-on`, which adds rather than replaces.

**Both verdicts name the states they left out.** A state that occurs but sits outside the failing set does not flip the exit code, so each verdict says which: `All verifications passed (1 failed excluded by --fail-on-only — see the rows above).` and `Verification failed (1 unverified excluded by --fail-on-only — see the rows above).` A bare `All verifications passed.` therefore means what it says.

**A run that evaluated no row says so.** A tree whose declarations carry no verification — a `domain/types/` folder of entities, or a tree a rename reduced to one — passes the empty-tree gate and then measures nothing. That is legal, so the exit code stays 0, but the verdict reads `All verifications passed (0 rows evaluated — no declaration in this tree carries a verification, so a passing suite is not evidence).` and the `--logger` artifact carries the same sentence beside its zero counters. Read it as an unmeasured tree, not a clean one.

**An aborted run still writes its `--logger` file.** When the config, analysis, the host compile, an empty tree or a missing directory stops the run, the TRX or JUnit file holds one `unverified` entry that names the offending file and carries the aborting diagnostics. The entry is unverified rather than failed because no claim was attempted, and both formats still count it as a failure, so a CI publisher reports a failing suite instead of no suite. An invalid command line is the exception: it is validated before any workspace decision, so it reports itself and the run never chose a tree to report on.

When a verification fails, `compile verify` re-runs that row and prints the parameter and `let` binding values that produced the failure inline beneath it — a value-level trace, no debugger or breakpoints (see language-reference §6.11). Runtime faults also resolve back to the `.trulic` line via emitted `#line` mapping.

## Solution-Wide Documentation Generation

For teams running Trulic across multiple `.csproj` files in one solution, `trulic compile docs --input <dir>` walks `*.trulic` files recursively under the given directory. Point it at the solution root and every module across every project is picked up in **one merged doc set**.

Cross-module merge behaviour — requirements coverage, governance views, transition diagrams — only works when all modules are seen in a single invocation. Per-project invocations produce N disconnected outputs.

### Several doc sets in one tree

When you do want separate doc sets, say one per project, list them in the `docs` section of `trulic.json` and run `trulic compile docs` without `--input`:

```json
{
  "docs": {
    "root": "docs/generated",
    "runs": [
      { "input": "src/Billing", "output": "billing" },
      { "input": "src/Shipping", "output": "shipping" }
    ]
  }
}
```

```bash
trulic compile docs --deterministic
```

Each run writes exactly what `--input src/Billing --output docs/generated/billing` would, and the runs stay separate doc sets. After the last run, the command writes `docs/generated/README.md`, which lists each directory, the source tree it renders, its module count, and the command to regenerate the tree. A single run cannot write that page, because no run knows about the others. `input` and `root` are relative to `trulic.json` and `output` is relative to `root`. A path may not be absolute or contain `..`, and no two outputs may be the same directory or nest inside each other, because each run owns its output directory. A section that breaks these rules is `TRULIC4010`. `--output` replaces `root` for one invocation, so CI can regenerate into a scratch directory and compare it with the committed tree using `diff -r`. The command deletes the tree's old `README.md` before the first run. It stops at the first run that fails, and at a run whose source tree holds no `.trulic` file, and then writes no new `README.md`. With `--format json` it writes no `README.md` at either level.

### What a run writes, and what it overwrites

A Markdown run writes one `.md` per module, `REQUIREMENTS.md` and `GOVERNANCE.md` when those views have entries, and a `README.md` indexing the modules it wrote — `README.md` rather than `index.md` because that is the file a directory view renders. A JSON run writes `docs.json`. `--include-mermaid` adds a `.mmd` per shape or entity with transitions.

The index holds one row for each module. A row gives the module name, the first sentence of its rationale, and the worst verification outcome across the claims of that module. The first sentence ends at a `.`, `?` or `!` outside a link that a space and a non-lowercase character follow, so `U.S. GAAP` ends it at `U.S.`. Write `U.S\. GAAP` to keep the sentence whole: the escaped terminator does not end a sentence, and the page renders it as `U.S. GAAP`. A module without a rationale reads `_no rationale_`, and one that declares a `rationale` block and leaves it empty reads `_empty rationale_`. A module that makes no claim reads `_no claims_`. A module that makes a claim the run did not answer reads `_no result_`, which is a different fact from a module that claims nothing. The `--no-verification-status` flag removes the status column.

**The output directory belongs to the tool.** Every run overwrites the files it generates there, `README.md` included, and deletes the ones a previous run generated and this one no longer does (a renamed module leaves no orphan page). Files the tool never generated are left alone. Point `--output` at a directory you keep generated docs in — the default `./docs-out` — not at a hand-maintained one.

### Pin the CLI version with `dotnet-tools.json`

The packed `.nupkg` also works through a tool manifest, which pins one version for every machine. Add the folder that holds the package as a NuGet source in your repo's `nuget.config`:

```xml
<configuration>
  <packageSources>
    <add key="trulic-local" value="path/to/packed/packages" />
  </packageSources>
</configuration>
```

Then commit `.config/dotnet-tools.json` with the version `dotnet pack` printed:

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

CI builds the CLI from a checkout of this repository:

```yaml
- name: Check out Trulic
  uses: actions/checkout@v4
  with:
    repository: trulic/trulic
    path: trulic

- name: Build the Trulic CLI
  run: dotnet build trulic/src/Trulic.Cli -c Release

- name: Compile check on every push
  run: dotnet run --project trulic/src/Trulic.Cli -c Release --no-build -- compile check --input src

- name: Generate merged documentation (release stage only)
  if: github.ref == 'refs/heads/main'
  run: dotnet run --project trulic/src/Trulic.Cli -c Release --no-build -- compile docs --input src --output docs-out --deterministic
```

Notes:

- The `--deterministic` flag omits `generatedAt` from the JSON output so artifacts are byte-stable across runs.
- Docs generation is a release-stage concern — the source generator already produces per-build code + tests + inline `///` XML docs. There's no need to regenerate the full doc artifact on every CI run.

### Where `trulic.json` fits

`trulic.json` (per-repo configuration) is auto-discovered by walking up from `--input`. Use its `trackers` map to declare issue-tracker URL templates (so the IDs in a `fulfills(...)` clause render as links in the generated docs; see [§6.8](language-reference.md#68-the-fulfills-keyword-requirement-traceability)), to adjust diagnostic severities, and to set a project-wide `namespace_prefix` that prepends your org's namespace to every module's generated C# (e.g. `"namespace_prefix": "Acme.Billing"` makes module `Refunds` emit into `Acme.Billing.Refunds`). Its `docs` section lists the runs of a docs tree that a bare `trulic compile docs` performs (see [Several doc sets in one tree](#several-doc-sets-in-one-tree)). The `trulic_lang` field declares which Trulic toolchain version the source was authored against — informational pre-1.0, but it's the natural anchor for future compatibility tooling.

## Curated Examples

The repository includes focused examples in the `examples/` directory:

- `examples/Shared.trulic` — shared aliases used by other modules via imports
- `examples/Core.trulic` — core modeling patterns (traits, transitions, deep updates, decision table, division/rounding)
- `examples/EventsAndProjections.trulic` — write-side event emission and read-side projections
- `examples/Governance.trulic` — typed tags, governance metadata, and sanitization boundaries
- `examples/AdvancedPatterns.trulic` — contextual capabilities, generic envelopes, and bytes usage

## Next Steps

- [Usage Guide](usage-guide.md) — practical walkthrough of modeling domains with Trulic
- [Language Reference](language-reference.md) — full syntax and type system specification
- [Design Philosophy](design-philosophy.md) — core principles and design decisions
- [Architecture & Tooling](architecture.md) — compiler pipeline and host integration
