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

**Evidence in this build** · source `85508ec0c339`

- **Build:** passed
- **Examples:** 20 passed ([NeedsCompileDefault](Trulic.Cli.CliPolicy.md#/declarations/function/4e65656473436f6d70696c6544656661756c74) 8, [ReportKindOf](Trulic.Cli.CliPolicy.md#/declarations/function/5265706f72744b696e644f66) 6, [ProofArtifactIsChecked](Trulic.Cli.CliPolicy.md#/declarations/function/50726f6f6641727469666163744973436865636b6564) 6)
- **Forall claims:** none
- **Outcomes:** 7 of 7 with passing evidence (7 by examples: [ReportKindOf](Trulic.Cli.CliPolicy.md#/declarations/function/5265706f72744b696e644f66) 5, [ProofArtifactIsChecked](Trulic.Cli.CliPolicy.md#/declarations/function/50726f6f6641727469666163744973436865636b6564) 2)
- **Mutations:** [12 variants](Trulic.Cli.CliPolicy.md#/evidence) · 12 detected
- **Trust:** none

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

**Evidence:** no decision · CC 1

**Mutation:** 5 variants · 5 by rows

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
| `_` | `ReportKind.Unknown` | ["Report kind names", row 5](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/5), ["Report kind names", row 6](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/6) |

**Verified behaviors:**

- **Report kind names** _[verified]_ — listed examples checked
  - <a id="/functions/ReportKindOf/verify/1/row/1"></a>`"junit"` == ReportKind.Junit _[verified]_ — returned a value
  - <a id="/functions/ReportKindOf/verify/1/row/2"></a>`"trx"` == ReportKind.Trx _[verified]_ — returned a value
  - <a id="/functions/ReportKindOf/verify/1/row/3"></a>`"cobertura"` == ReportKind.Cobertura _[verified]_ — returned a value
  - <a id="/functions/ReportKindOf/verify/1/row/4"></a>`"proofs"` == ReportKind.Proofs _[verified]_ — returned a value
  - <a id="/functions/ReportKindOf/verify/1/row/5"></a>`"JUnit"` == ReportKind.Unknown _[verified]_ — returned a value
  - <a id="/functions/ReportKindOf/verify/1/row/6"></a>`"coverage"` == ReportKind.Unknown _[verified]_ — returned a value

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 5 variants · 5 by rows

- `ReportKind.Junit -> ReportKind.Trx` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ReportKindOf` ["Report kind names", row 1](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/1)
- `ReportKind.Trx -> ReportKind.Cobertura` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ReportKindOf` ["Report kind names", row 2](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/2)
- `ReportKind.Cobertura -> ReportKind.Proofs` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ReportKindOf` ["Report kind names", row 3](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/3)
- `ReportKind.Proofs -> ReportKind.Unknown` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ReportKindOf` ["Report kind names", row 4](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/4)
- `ReportKind.Unknown -> ReportKind.Junit` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ReportKindOf` ["Report kind names", row 5](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/5), `Trulic.Cli.CliPolicy.ReportKindOf` ["Report kind names", row 6](Trulic.Cli.CliPolicy.md#/functions/ReportKindOf/verify/1/row/6)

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

**Mutation:** 2 variants · 2 by rows

- `true -> false` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ProofArtifactIsChecked` ["Artifact result mapping", row 2](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/2)
- `false -> true` (occurrence 1) caught by `Trulic.Cli.CliPolicy.ProofArtifactIsChecked` ["Artifact result mapping", row 1](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/1), `Trulic.Cli.CliPolicy.ProofArtifactIsChecked` ["Artifact result mapping", row 3](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/3), `Trulic.Cli.CliPolicy.ProofArtifactIsChecked` ["Artifact result mapping", row 4](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/4), `Trulic.Cli.CliPolicy.ProofArtifactIsChecked` ["Artifact result mapping", row 5](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/5), `Trulic.Cli.CliPolicy.ProofArtifactIsChecked` ["Artifact result mapping", row 6](Trulic.Cli.CliPolicy.md#/functions/ProofArtifactIsChecked/verify/1/row/6)

## Unions

<a id="/declarations/union/5265706f72744b696e64"></a>

### `ReportKind`

A `--report <kind>=<path>` kind after vocabulary translation.

- **`Junit`** — JUnit XML of every verification result.
- **`Trx`** — Visual Studio TRX of every verification result.
- **`Cobertura`** — Cobertura XML of the .trulic lines and decisions the rows exercised.
- **`Proofs`** — A directory of checked Z3 proof artifacts for the verified proofs.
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

<a id="/evidence"></a>

## Module evidence

**Evidence:** 7 outcomes · 7 by rows · CC 8

**Mutation:** 12 variants · 12 by rows

## Trust

No trust entries.

