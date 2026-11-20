# Module: Trulic.Cli.CliPolicy

## Rationale

> Single source of truth for the CLI's pure command-surface decisions:
> which report kinds `trulic compile --report` writes, and whether a
> requested proof artifact counts as checked. The commands call the
> functions generated from this module instead of re-implementing the
> rules — the toolchain is its own first adopter.

**Claims:** verified

## Functions

<a id="/declarations/function/4e65656473436f6d70696c6544656661756c74"></a>

### `pure NeedsCompileDefault`(command: `String`, buildInvocation: `Boolean`, requestsHelp: `Boolean`): `Boolean`

Select the build before parsing its options; help remains on the branch.

**Rule:** `command == "compile" && buildInvocation && !requestsHelp`

**Verified behaviors:**

- **default build routing** _[verified]_
  - `(command: "compile", buildInvocation: true, requestsHelp: false)` == true
  - `(command: "compile", buildInvocation: true, requestsHelp: true)` == false
  - `(command: "compile", buildInvocation: false, requestsHelp: false)` == false
  - `(command: "compile", buildInvocation: false, requestsHelp: true)` == false
  - `(command: "init", buildInvocation: true, requestsHelp: false)` == false
  - `(command: "init", buildInvocation: true, requestsHelp: true)` == false
  - `(command: "init", buildInvocation: false, requestsHelp: false)` == false
  - `(command: "init", buildInvocation: false, requestsHelp: true)` == false

**Evidence:** no decision · CC 1

**Mutation:** 5 variants · 5 by rows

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

- **Report kind names** _[verified]_
  - <a id="/functions/ReportKindOf/verify/1/row/1"></a>`"junit"` == ReportKind.Junit
  - <a id="/functions/ReportKindOf/verify/1/row/2"></a>`"trx"` == ReportKind.Trx
  - <a id="/functions/ReportKindOf/verify/1/row/3"></a>`"cobertura"` == ReportKind.Cobertura
  - <a id="/functions/ReportKindOf/verify/1/row/4"></a>`"proofs"` == ReportKind.Proofs
  - <a id="/functions/ReportKindOf/verify/1/row/5"></a>`"JUnit"` == ReportKind.Unknown
  - <a id="/functions/ReportKindOf/verify/1/row/6"></a>`"coverage"` == ReportKind.Unknown

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 5 variants · 5 by rows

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

- **Artifact result mapping** _[verified]_
  - <a id="/functions/ProofArtifactIsChecked/verify/1/row/1"></a>`ProofArtifactStatus.Generated` == false
  - <a id="/functions/ProofArtifactIsChecked/verify/1/row/2"></a>`ProofArtifactStatus.GeneratedAndChecked` == true
  - <a id="/functions/ProofArtifactIsChecked/verify/1/row/3"></a>`ProofArtifactStatus.ArtifactPathCollision` == false
  - <a id="/functions/ProofArtifactIsChecked/verify/1/row/4"></a>`ProofArtifactStatus.GenerationRejected` == false
  - <a id="/functions/ProofArtifactIsChecked/verify/1/row/5"></a>`ProofArtifactStatus.ProofRejected` == false
  - <a id="/functions/ProofArtifactIsChecked/verify/1/row/6"></a>`ProofArtifactStatus.TimedOut` == false

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 variants · 2 by rows

<a id="/declarations/function/50726f67726573735374796c654f66"></a>

### `pure ProgressStyleOf`(outputRedirected: `Boolean`, consoleInteractive: `Boolean`): [ProgressStyle](Trulic.Cli.CliPolicy.md#/declarations/union/50726f67726573735374796c65)

Redraw in place only on a terminal: a redirected or CI log keeps every
frame a live display draws.

**Rule:** `if (!outputRedirected && consoleInteractive) { ProgressStyle.Live } else { ProgressStyle.Lines }`

**Verified behaviors:**

- **every console** _[verified]_
  - `(outputRedirected: false, consoleInteractive: true)` == ProgressStyle.Live
  - `(outputRedirected: false, consoleInteractive: false)` == ProgressStyle.Lines
  - `(outputRedirected: true, consoleInteractive: true)` == ProgressStyle.Lines
  - `(outputRedirected: true, consoleInteractive: false)` == ProgressStyle.Lines

**Evidence:** 6 outcomes · 6 by rows · CC 3

**Mutation:** 5 variants · 5 by rows

<a id="/declarations/function/486561727462656174447565"></a>

### `pure HeartbeatDue`(secondsSinceStart: `Integer`, tenthsDone: `Integer`, tenthsAtLastLine: `Integer`, secondsSinceLastLine: `Integer`): `Boolean`

Whether a log gets a progress line now: at each tenth of the phase, and
after 30 seconds without one, so a slow phase still shows it is alive.
The first 5 seconds get none, so a fast build prints no progress.

**Rule:** `secondsSinceStart >= 5 && (tenthsDone > tenthsAtLastLine || secondsSinceLastLine >= 30)`

**Verified behaviors:**

- **tenths, the 30-second limit and the quiet start** _[verified]_
  - `(secondsSinceStart: 4, tenthsDone: 5, tenthsAtLastLine: 0, secondsSinceLastLine: 4)` == false
  - `(secondsSinceStart: 4, tenthsDone: 0, tenthsAtLastLine: 0, secondsSinceLastLine: 30)` == false
  - `(secondsSinceStart: 5, tenthsDone: 1, tenthsAtLastLine: 0, secondsSinceLastLine: 5)` == true
  - `(secondsSinceStart: 40, tenthsDone: 3, tenthsAtLastLine: 3, secondsSinceLastLine: 29)` == false
  - `(secondsSinceStart: 40, tenthsDone: 3, tenthsAtLastLine: 3, secondsSinceLastLine: 30)` == true
  - `(secondsSinceStart: 40, tenthsDone: 4, tenthsAtLastLine: 3, secondsSinceLastLine: 0)` == true

**Evidence:** no decision · CC 1

**Mutation:** 8 variants · 8 by rows

<a id="/declarations/function/416e6e6f746174696f6e436f6d6d616e644f66"></a>

### `pure AnnotationCommandOf`(severity: [BuildSeverity](Trulic.Cli.CliPolicy.md#/declarations/union/4275696c645365766572697479)): `String`

The GitHub Actions workflow command that annotates a diagnostic at its
source line. GitHub has no info level, so info is a notice.

**Rule:** cases of `severity`

| case | result | shown by |
|---|---|---|
| `Error` | `"error"` | ["every severity", row 1](Trulic.Cli.CliPolicy.md#/functions/AnnotationCommandOf/verify/1/row/1) |
| `Warning` | `"warning"` | ["every severity", row 2](Trulic.Cli.CliPolicy.md#/functions/AnnotationCommandOf/verify/1/row/2) |
| `Info` | `"notice"` | ["every severity", row 3](Trulic.Cli.CliPolicy.md#/functions/AnnotationCommandOf/verify/1/row/3) |

**Verified behaviors:**

- **every severity** _[verified]_
  - <a id="/functions/AnnotationCommandOf/verify/1/row/1"></a>`BuildSeverity.Error` == "error"
  - <a id="/functions/AnnotationCommandOf/verify/1/row/2"></a>`BuildSeverity.Warning` == "warning"
  - <a id="/functions/AnnotationCommandOf/verify/1/row/3"></a>`BuildSeverity.Info` == "notice"

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** no variants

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

<a id="/declarations/union/50726f67726573735374796c65"></a>

### `ProgressStyle`

How `trulic compile` shows the progress of its mutation step.

- **`Live`** — A live display that redraws in place.
- **`Lines`** — A line at each phase and at each heartbeat, for a log.

<a id="/declarations/union/4275696c645365766572697479"></a>

### `BuildSeverity`

The severity of a diagnostic the build prints.

- **`Error`**
- **`Warning`**
- **`Info`**

## Module evidence

**Evidence:** 16 outcomes · 16 by rows · CC 15

**Mutation:** 25 variants · 25 by rows

## Trust

No trust entries.

