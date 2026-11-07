# Module: Trulic.Cli.CliPolicy

_Numeric model: `exact-rational-v1` (language reference §4.8)._

## Rationale

> Single source of truth for the CLI's pure command-surface decisions:
> which report kinds `trulic compile --report` writes, and whether a
> requested proof artifact counts as checked. The commands call the
> functions generated from this module instead of re-implementing the
> rules — the toolchain is its own first adopter.

## Unions

### `ReportKind`

A `--report <kind>=<path>` kind after vocabulary translation.

- **`Junit`** — JUnit XML of every verification result.
- **`Trx`** — Visual Studio TRX of every verification result.
- **`Cobertura`** — Cobertura XML of the .trulic lines and decisions the rows exercised.
- **`Proofs`** — A directory of checked Z3 proof artifacts for the verified proofs.
- **`Unknown`** — A kind the command does not write. The command line is rejected, because a CI job that asked for an artifact must not get none.

### `ProofArtifactStatus`

The result of a requested proof artifact operation.

- **`Generated`**
- **`GeneratedAndChecked`**
- **`ArtifactPathCollision`**
- **`GenerationRejected`**
- **`ProofRejected`**
- **`TimedOut`**

## Functions

### `pure NeedsCompileDefault(command: String, startsWithOption: Boolean, requestsHelp: Boolean): Boolean`

Select the build before parsing its options; help remains on the branch.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 5 variants · 5 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **default build routing** _[verified]_
  - `(command: "compile", startsWithOption: true, requestsHelp: false)` == true
  - `(command: "compile", startsWithOption: true, requestsHelp: true)` == false
  - `(command: "compile", startsWithOption: false, requestsHelp: false)` == false
  - `(command: "compile", startsWithOption: false, requestsHelp: true)` == false
  - `(command: "init", startsWithOption: true, requestsHelp: false)` == false
  - `(command: "init", startsWithOption: true, requestsHelp: true)` == false
  - `(command: "init", startsWithOption: false, requestsHelp: false)` == false
  - `(command: "init", startsWithOption: false, requestsHelp: true)` == false

### `pure ReportKindOf(name: String): ReportKind`

The report kind a `--report` name selects. Names are case-sensitive.

**Evidence:** 5 outcomes · 5 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 5

**Mutation:** 5 variants · 5 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Report kind names** _[verified]_
  - `"junit"` == ReportKind.Junit
  - `"trx"` == ReportKind.Trx
  - `"cobertura"` == ReportKind.Cobertura
  - `"proofs"` == ReportKind.Proofs
  - `"JUnit"` == ReportKind.Unknown
  - `"coverage"` == ReportKind.Unknown

### `pure ProofArtifactIsChecked(status: ProofArtifactStatus): Boolean`

Whether the operation produced a proof log that passed inspection and
the Z3 proof checker. Generation alone cannot satisfy the request.

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** no variants

**Verified behaviors:**

- **Artifact result mapping** _[verified]_
  - `ProofArtifactStatus.Generated` == false
  - `ProofArtifactStatus.GeneratedAndChecked` == true
  - `ProofArtifactStatus.ArtifactPathCollision` == false
  - `ProofArtifactStatus.GenerationRejected` == false
  - `ProofArtifactStatus.ProofRejected` == false
  - `ProofArtifactStatus.TimedOut` == false

## Module evidence

**Evidence:** 7 outcomes · 7 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 8

**Mutation:** 10 variants · 10 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 7 outcomes · 7 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 8; mutation: 10 variants · 10 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

