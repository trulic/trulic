# Module: Trulic.Cli.CliPolicy

[Source file](../../src/Trulic.Cli/CliPolicy.trulic)

_Project: `src/Trulic.Cli`_

## Rationale

> Single source of truth for the CLI's pure command-surface decisions:
> which report kinds `trulic compile --report` writes, and whether a
> requested proof artifact counts as checked. The commands call the
> functions generated from this module instead of re-implementing the
> rules — the toolchain is its own first adopter.

## Scenarios

- default build routing · `NeedsCompileDefault` · verified
- Report kind names · `ReportKindOf` · verified
- Artifact result mapping · `ProofArtifactIsChecked` · verified
- each source mode and member limit · `MemberSource` · verified

**Evidence in this build** · source `c58e51669020`

- **Build:** passed
- **Examples:** 30 passed ([NeedsCompileDefault](Trulic.Cli.CliPolicy.md#/declarations/function/4e65656473436f6d70696c6544656661756c74) 8, [ReportKindOf](Trulic.Cli.CliPolicy.md#/declarations/function/5265706f72744b696e644f66) 7, [ProofArtifactIsChecked](Trulic.Cli.CliPolicy.md#/declarations/function/50726f6f6641727469666163744973436865636b6564) 6, [MemberSource](Trulic.Cli.CliPolicy.md#/declarations/function/4d656d626572536f75726365) 9)
- **Claims about all inputs:** none
- **Outcomes:** 13 of 13 with passing evidence (13 by examples: [ReportKindOf](Trulic.Cli.CliPolicy.md#/declarations/function/5265706f72744b696e644f66) 6, [ProofArtifactIsChecked](Trulic.Cli.CliPolicy.md#/declarations/function/50726f6f6641727469666163744973436865636b6564) 2, [MemberSource](Trulic.Cli.CliPolicy.md#/declarations/function/4d656d626572536f75726365) 5)
- **Would we notice a change?** [16 changes](Trulic.Cli.CliPolicy.md#/evidence) · 15 detected · 1 equivalent
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/4e65656473436f6d70696c6544656661756c74"></a>

### `pure NeedsCompileDefault`(command: `String`, buildInvocation: `Boolean`, requestsHelp: `Boolean`): `Boolean`

Select the build before parsing its options; help remains on the branch.

**Rule:** `command == "compile" && buildInvocation && !requestsHelp`

**Verified behaviors:**

- **default build routing** _[verified]_ — listed examples checked
  - <a id="/functions/NeedsCompileDefault/verify/1/row/1"></a>`(command: "compile", buildInvocation: true, requestsHelp: false)` == true _[verified]_ — returned a value
  - <a id="/functions/NeedsCompileDefault/verify/1/row/2"></a>`(command: "compile", buildInvocation: true, requestsHelp: true)` == false _[verified]_ — returned a value
  - <a id="/functions/NeedsCompileDefault/verify/1/row/3"></a>`(command: "compile", buildInvocation: false, requestsHelp: false)` == false _[verified]_ — returned a value
  - <a id="/functions/NeedsCompileDefault/verify/1/row/4"></a>`(command: "compile", buildInvocation: false, requestsHelp: true)` == false _[verified]_ — returned a value
  - <a id="/functions/NeedsCompileDefault/verify/1/row/5"></a>`(command: "init", buildInvocation: true, requestsHelp: false)` == false _[verified]_ — returned a value
  - `(command: "init", buildInvocation: true, requestsHelp: true)` == false _[verified]_ — returned a value
  - <a id="/functions/NeedsCompileDefault/verify/1/row/7"></a>`(command: "init", buildInvocation: false, requestsHelp: false)` == false _[verified]_ — returned a value
  - `(command: "init", buildInvocation: false, requestsHelp: true)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 5 changes · 5 caught by examples

- `(buildInvocation: Boolean, requestsHelp: Boolean) -> (requestsHelp: Boolean, buildInvocation: Boolean)` (occurrence 1) caught by `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 1](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/1), `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 4](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/4)
- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 2](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/2), `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 3](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/3), `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 5](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/5), `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 7](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/7)
- `&& -> ||` (occurrence 2) caught by `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 3](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/3), `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 5](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/5)
- `== -> !=` (occurrence 1) caught by `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 1](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/1), `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 5](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/5)
- `!requestsHelp -> requestsHelp` (occurrence 1) caught by `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 1](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/1), `Trulic.Cli.CliPolicy.NeedsCompileDefault` ["default build routing", row 2](Trulic.Cli.CliPolicy.md#/functions/NeedsCompileDefault/verify/1/row/2)

<a id="/declarations/function/5265706f72744b696e644f66"></a>

### `pure ReportKindOf`(name: `String`): [ReportKind](Trulic.Cli.CliPolicy.md#/declarations/union/5265706f72744b696e64)

The report kind a `--report` name selects. Names are case-sensitive.

**Rule:** cases of `name`

| case | result | shown by |
|---|---|---|
| `"junit"` | `ReportKind.Junit` | ["Report kind names", row 1](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/1) |
| `"trx"` | `ReportKind.Trx` | ["Report kind names", row 2](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/2) |
| `"cobertura"` | `ReportKind.Cobertura` | ["Report kind names", row 3](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/3) |
| `"proofs"` | `ReportKind.Proofs` | ["Report kind names", row 4](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/4) |
| `"diagnostics"` | `ReportKind.Diagnostics` | ["Report kind names", row 5](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/5) |
| `_` | `ReportKind.Unknown` | ["Report kind names", row 6](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/6), ["Report kind names", row 7](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/7) |

**Verified behaviors:**

- **Report kind names** _[verified]_ — listed examples checked
  - <a id="/functions/ReportKindOf/verify/1/row/1"></a>`"junit"` == ReportKind.Junit _[verified]_ — returned a value
  - <a id="/functions/ReportKindOf/verify/1/row/2"></a>`"trx"` == ReportKind.Trx _[verified]_ — returned a value
  - <a id="/functions/ReportKindOf/verify/1/row/3"></a>`"cobertura"` == ReportKind.Cobertura _[verified]_ — returned a value
  - <a id="/functions/ReportKindOf/verify/1/row/4"></a>`"proofs"` == ReportKind.Proofs _[verified]_ — returned a value
  - <a id="/functions/ReportKindOf/verify/1/row/5"></a>`"diagnostics"` == ReportKind.Diagnostics _[verified]_ — returned a value
  - <a id="/functions/ReportKindOf/verify/1/row/6"></a>`"JUnit"` == ReportKind.Unknown _[verified]_ — returned a value
  - <a id="/functions/ReportKindOf/verify/1/row/7"></a>`"coverage"` == ReportKind.Unknown _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 6

**Mutation:** 6 changes · 6 caught by examples

- `ReportKind.Junit -> ReportKind.Trx` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ReportKindOf` ["Report kind names", row 1](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/1)
- `ReportKind.Trx -> ReportKind.Cobertura` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ReportKindOf` ["Report kind names", row 2](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/2)
- `ReportKind.Cobertura -> ReportKind.Proofs` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ReportKindOf` ["Report kind names", row 3](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/3)
- `ReportKind.Proofs -> ReportKind.Diagnostics` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ReportKindOf` ["Report kind names", row 4](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/4)
- `ReportKind.Diagnostics -> ReportKind.Unknown` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ReportKindOf` ["Report kind names", row 5](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/5)
- `ReportKind.Unknown -> ReportKind.Junit` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ReportKindOf` ["Report kind names", row 6](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/6), `Trulic.Cli.CliPolicy.ReportKindOf` ["Report kind names", row 7](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/7)

<a id="/declarations/function/50726f6f6641727469666163744973436865636b6564"></a>

### `pure ProofArtifactIsChecked`(status: [ProofArtifactStatus](Trulic.Cli.CliPolicy.md#/declarations/union/50726f6f664172746966616374537461747573)): `Boolean`

Whether the operation produced a proof log that passed inspection and
the Z3 proof checker. Generation alone cannot satisfy the request.

**Rule:** cases of `status`

| case | result | shown by |
|---|---|---|
| `GeneratedAndChecked` | `true` | ["Artifact result mapping", row 2](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/2) |
| `_` | `false` | ["Artifact result mapping", row 1](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/1), ["Artifact result mapping", row 3](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/3), ["Artifact result mapping", row 4](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/4), ["Artifact result mapping", row 5](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/5), ["Artifact result mapping", row 6](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/6) |

**Verified behaviors:**

- **Artifact result mapping** _[verified]_ — listed examples checked
  - <a id="/functions/ProofArtifactIsChecked/verify/1/row/1"></a>`ProofArtifactStatus.Generated` == false _[verified]_ — returned `false`
  - <a id="/functions/ProofArtifactIsChecked/verify/1/row/2"></a>`ProofArtifactStatus.GeneratedAndChecked` == true _[verified]_ — returned `true`
  - <a id="/functions/ProofArtifactIsChecked/verify/1/row/3"></a>`ProofArtifactStatus.ArtifactPathCollision` == false _[verified]_ — returned `false`
  - <a id="/functions/ProofArtifactIsChecked/verify/1/row/4"></a>`ProofArtifactStatus.GenerationRejected` == false _[verified]_ — returned `false`
  - <a id="/functions/ProofArtifactIsChecked/verify/1/row/5"></a>`ProofArtifactStatus.ProofRejected` == false _[verified]_ — returned `false`
  - <a id="/functions/ProofArtifactIsChecked/verify/1/row/6"></a>`ProofArtifactStatus.TimedOut` == false _[verified]_ — returned `false`

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 changes · 2 caught by examples

- `true -> false` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ProofArtifactIsChecked` ["Artifact result mapping", row 2](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/2)
- `false -> true` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ProofArtifactIsChecked` ["Artifact result mapping", row 1](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/1), `Trulic.Cli.CliPolicy.ProofArtifactIsChecked` ["Artifact result mapping", row 3](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/3), `Trulic.Cli.CliPolicy.ProofArtifactIsChecked` ["Artifact result mapping", row 4](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/4), `Trulic.Cli.CliPolicy.ProofArtifactIsChecked` ["Artifact result mapping", row 5](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/5), `Trulic.Cli.CliPolicy.ProofArtifactIsChecked` ["Artifact result mapping", row 6](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/6)

<a id="/declarations/function/4d656d626572536f75726365"></a>

### `pure MemberSource`(requested: `String`, limit: `String`): `String`

A workspace request can narrow a member's explicit source limit.

**Rule:** decision table

| `requested` | `limit` | result | shown by |
|---|---|---|---|
| `"none"` | `_` | `"none"` | ["each source mode and member limit", row 1](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/1), ["each source mode and member limit", row 2](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/2), ["each source mode and member limit", row 3](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/3) |
| `_` | `"none"` | `"none"` | ["each source mode and member limit", row 4](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/4), ["each source mode and member limit", row 7](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/7) |
| `"links"` | `_` | `"links"` | ["each source mode and member limit", row 5](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/5), ["each source mode and member limit", row 6](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/6) |
| `_` | `"links"` | `"links"` | ["each source mode and member limit", row 8](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/8) |
| `_` | `_` | `"embedded"` | ["each source mode and member limit", row 9](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/9) |

**Verified behaviors:**

- **each source mode and member limit** _[verified]_ — listed examples checked
  - <a id="/functions/MemberSource/verify/1/row/1"></a>`(requested: "none", limit: "none")` == "none" _[verified]_ — returned `"none"`
  - <a id="/functions/MemberSource/verify/1/row/2"></a>`(requested: "none", limit: "links")` == "none" _[verified]_ — returned `"none"`
  - <a id="/functions/MemberSource/verify/1/row/3"></a>`(requested: "none", limit: "embedded")` == "none" _[verified]_ — returned `"none"`
  - <a id="/functions/MemberSource/verify/1/row/4"></a>`(requested: "links", limit: "none")` == "none" _[verified]_ — returned `"none"`
  - <a id="/functions/MemberSource/verify/1/row/5"></a>`(requested: "links", limit: "links")` == "links" _[verified]_ — returned `"links"`
  - <a id="/functions/MemberSource/verify/1/row/6"></a>`(requested: "links", limit: "embedded")` == "links" _[verified]_ — returned `"links"`
  - <a id="/functions/MemberSource/verify/1/row/7"></a>`(requested: "embedded", limit: "none")` == "none" _[verified]_ — returned `"none"`
  - <a id="/functions/MemberSource/verify/1/row/8"></a>`(requested: "embedded", limit: "links")` == "links" _[verified]_ — returned `"links"`
  - <a id="/functions/MemberSource/verify/1/row/9"></a>`(requested: "embedded", limit: "embedded")` == "embedded" _[verified]_ — returned `"embedded"`

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 3 changes · 2 caught by examples · 1 equivalent on all inputs

- `("none", _); (_, "links") -> (_, "links"); ("none", _)` (occurrence 1) caught by `Trulic.Cli.CliPolicy.MemberSource` ["each source mode and member limit", row 2](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/2)
- `(_, "none"); ("links", _) -> ("links", _); (_, "none")` (occurrence 1) caught by `Trulic.Cli.CliPolicy.MemberSource` ["each source mode and member limit", row 4](Trulic.Cli.CliPolicy.md#/functions/MemberSource/verify/1/row/4)

## Unions

<a id="/declarations/union/5265706f72744b696e64"></a>

### `ReportKind`

A `--report <kind>=<path>` kind after vocabulary translation.

- **`Junit`** — JUnit XML of every verification result.
- **`Trx`** — Visual Studio TRX of every verification result.
- **`Cobertura`** — Cobertura XML of the .trulic lines and decisions the rows exercised.
- **`Proofs`** — A directory of checked Z3 proof artifacts for the verified proofs.
- **`Diagnostics`** — JSON of every diagnostic, with its fixes as text edits.
- **`Unknown`** — A kind the command does not write. The command line is rejected, because a CI job that asked for an artifact must not get none.

<a id="/declarations/union/50726f6f664172746966616374537461747573"></a>

### `ProofArtifactStatus`

The result of a requested proof artifact operation.

- **`Generated`**
- **`GeneratedAndChecked`**
- **`ArtifactPathCollision`**
- **`GenerationRejected`**
- **`ProofRejected`**
- **`TimedOut`**

## Verification work

- `Trulic.Cli.CliPolicy.NeedsCompileDefault` arguments · routine check · reached the input budget. Distinct inputs 86 of 86, checked 86, excluded 0, lost 0. Evaluator calls 86. Evaluator only. Sources Example 8, Boundary 5, Draw 82. Independent draws 8. Generator 4, seed 42.
- `Trulic.Cli.CliPolicy.ReportKindOf` arguments · routine check · reached the input budget. Distinct inputs 86 of 86, checked 86, excluded 0, lost 0. Evaluator calls 86. Evaluator only. Sources Example 7, Boundary 7, Draw 84. Independent draws 8. Generator 4, seed 42.
- `Trulic.Cli.CliPolicy.MemberSource` arguments · routine check · reached the input budget. Distinct inputs 86 of 86, checked 86, excluded 0, lost 0. Evaluator calls 86. Evaluator only. Sources Example 9, Boundary 9, Draw 78. Independent draws 8. Generator 4, seed 42.
- `Trulic.Cli.CliPolicy.ProofArtifactIsChecked` arguments · routine check · checked the full admitted domain. Population 6 before admission. Distinct inputs 6 of 6, checked 6, excluded 0, lost 0. Evaluator calls 6. Evaluator only. Sources Example 6, Draw 1. Independent draws 1. Generator 4, seed 42.
- Exploration · questions 4, failures 0, unresolved 3.
- Inputs from the budget 264. Evaluator calls 264, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 13 outcomes · 13 by rows · CC 14

**Mutation:** 16 changes · 15 caught by examples · 1 equivalent on all inputs

## Trust

No trust entries.

