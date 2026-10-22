# Module: Trulic.Cli.CliPolicy

## Rationale

> Single source of truth for the CLI's pure command-surface decisions:
> which --logger selections are usable, how the --fail-on family selects
> the verification states that fail the build, what a gate command does
> with a source tree that holds no module, and how a cached proof claim is
> labelled by `compile proof status`. The commands call the functions
> generated from this module instead of re-implementing the rules — the
> toolchain is its own first adopter.

## Unions

### `LoggerFormat`

The `--logger` selection after vocabulary translation: absent, one of
the two supported formats, or an unrecognized format string.

- **`NoLogger`**
- **`Trx`**
- **`Junit`**
- **`Unknown`**

### `LoggerDecision`

Outcome of validating the `--logger` / `--logger-file` pair. Both
rejections are hard errors (#481): an unknown format would silently
produce no CI artifact, and a `--logger-file` without `--logger` would
be silently ignored.

- **`Proceed`**
- **`RejectUnknownFormat`**
- **`RejectFileWithoutFormat`**

### `CachedProofState`

Cached proof-claim outcome as `compile proof status` sees it: the four
verification states (ADR-0002) plus Uncached for a claim that exists in
source but has never been discharged.

- **`Verified`**
- **`Failed`**
- **`Unverified`**
- **`Refused`**
- **`Uncached`**

### `ProofArtifactStatus`

The result of a requested proof artifact operation.

- **`Generated`**
- **`GeneratedAndChecked`**
- **`ArtifactPathCollision`**
- **`GenerationRejected`**
- **`ProofRejected`**
- **`TimedOut`**

### `FailOnSet`

The set of verification states that fails the build.

- **`Default`** — The default set of ADR-0002, which holds failed and unverified.
- **`AddToDefault`** — The default set plus the states the caller named.
- **`ReplaceDefault`** — The states the caller named, in place of the default set.
- **`Empty`** — The empty set. No state fails the build.

### `FailOnMode`

What the flags select, or why the command stops.

- **`Select`(Set: FailOnSet)** — The flags select a set.
- **`RejectBothFlags`** — Both flags at once. One adds and the other replaces, so the pair has no single meaning.
- **`RejectNoneOnAdditive`** — `none` under the additive flag. The flag adds to the default set, so a token that empties the set contradicts the flag's own law; the empty set has one spelling, on the replacing flag.

### `EmptyInputDecision`

What a gate command does with a source tree that holds no `.trulic`
file.

- **`Proceed`** — The tree holds at least one module, so the command runs.
- **`AllowEmpty`** — The tree holds no module and the caller declared that acceptable.
- **`RejectEmpty`** — The tree holds no module and the caller declared nothing. A gate that passes here reports a green build for a renamed or emptied directory.

## Functions

### `pure ProofArtifactIsChecked(status: ProofArtifactStatus): Boolean`

Whether the operation produced a proof log that passed inspection and
the Z3 proof checker. Generation alone cannot satisfy the request.

**Verified behaviors:**

- **Artifact result mapping** _[verified]_
  - `ProofArtifactStatus.Generated` == false
  - `ProofArtifactStatus.GeneratedAndChecked` == true
  - `ProofArtifactStatus.ArtifactPathCollision` == false
  - `ProofArtifactStatus.GenerationRejected` == false
  - `ProofArtifactStatus.ProofRejected` == false
  - `ProofArtifactStatus.TimedOut` == false

### `pure LoggerSelection(format: LoggerFormat, hasLoggerFile: Boolean): LoggerDecision`

Validate the `--logger` selection. An unknown format is rejected
regardless of `--logger-file`; a `--logger-file` with no `--logger` is
rejected because it would otherwise be dropped without effect.

**Verified behaviors:**

- **Logger selection grid** _[verified]_
  - `(LoggerFormat.NoLogger, false)` == LoggerDecision.Proceed
  - `(LoggerFormat.NoLogger, true)` == LoggerDecision.RejectFileWithoutFormat
  - `(LoggerFormat.Trx, false)` == LoggerDecision.Proceed
  - `(LoggerFormat.Trx, true)` == LoggerDecision.Proceed
  - `(LoggerFormat.Junit, false)` == LoggerDecision.Proceed
  - `(LoggerFormat.Junit, true)` == LoggerDecision.Proceed
  - `(LoggerFormat.Unknown, false)` == LoggerDecision.RejectUnknownFormat
  - `(LoggerFormat.Unknown, true)` == LoggerDecision.RejectUnknownFormat

### `pure FailOnSelection(hasAdditive: Boolean, hasReplacing: Boolean, noneRequested: Boolean): FailOnMode`

Select the mode from the two flags and the `none` token they may carry.
Each rejection names one rule the command line breaks, and every other
spelling selects a set. A `none` token belongs to the flag that carries
it, so `noneRequested` with neither flag is a combination the command
line cannot produce; it reads as the default set.

**Verified behaviors:**

- **Fail-on flag selection** _[verified]_
  - `(true, true, false)` == FailOnMode.RejectBothFlags
  - `(true, true, true)` == FailOnMode.RejectBothFlags
  - `(true, false, true)` == FailOnMode.RejectNoneOnAdditive
  - `(false, true, true)` == FailOnMode.Select(FailOnSet.Empty)
  - `(true, false, false)` == FailOnMode.Select(FailOnSet.AddToDefault)
  - `(false, true, false)` == FailOnMode.Select(FailOnSet.ReplaceDefault)
  - `(false, false, false)` == FailOnMode.Select(FailOnSet.Default)

### `pure StateFailsBuild(set: FailOnSet, mentioned: Boolean, inDefaultSet: Boolean): Boolean`

Whether one verification state fails the build under the selected set.
`mentioned` says the caller named the state on the flag; `inDefaultSet`
says the state belongs to the default set of ADR-0002. Only a selected
set reaches this fold, so a rejected command line has no row here.

**Verified behaviors:**

- **State selection per set** _[verified]_
  - `(FailOnSet.Default, false, false)` == false
  - `(FailOnSet.Default, false, true)` == true
  - `(FailOnSet.Default, true, false)` == false
  - `(FailOnSet.Default, true, true)` == true
  - `(FailOnSet.AddToDefault, false, false)` == false
  - `(FailOnSet.AddToDefault, false, true)` == true
  - `(FailOnSet.AddToDefault, true, false)` == true
  - `(FailOnSet.AddToDefault, true, true)` == true
  - `(FailOnSet.ReplaceDefault, false, false)` == false
  - `(FailOnSet.ReplaceDefault, false, true)` == false
  - `(FailOnSet.ReplaceDefault, true, false)` == true
  - `(FailOnSet.ReplaceDefault, true, true)` == true
  - `(FailOnSet.Empty, false, false)` == false
  - `(FailOnSet.Empty, false, true)` == false
  - `(FailOnSet.Empty, true, false)` == false
  - `(FailOnSet.Empty, true, true)` == false

### `pure EmptyInputVerdict(hasSources: Boolean, allowEmpty: Boolean): EmptyInputDecision`

Decide the zero-input case for the gate commands: `compile verify`,
`compile check`, `compile format --check` and `compile mutate`. Only an
explicit `--allow-empty` turns an empty tree into a pass.

**Verified behaviors:**

- **Empty-input verdict** _[verified]_
  - `(true, false)` == EmptyInputDecision.Proceed
  - `(true, true)` == EmptyInputDecision.Proceed
  - `(false, true)` == EmptyInputDecision.AllowEmpty
  - `(false, false)` == EmptyInputDecision.RejectEmpty

### `pure ProofStatusLabel(isStale: Boolean, taintedByExtern: Boolean, sampled: Boolean, state: CachedProofState): String`

The status label `compile proof status` prints for one claim row.
Staleness dominates: a stale entry's cached state reflects old logic and
cannot be trusted. Extern taint is an Unverified outcome rendered
distinctly so a permanently-undischargeable claim reads differently from
a timed-out / unknown one. A Verified claim reads `proven` when Z3 proved
it and `sampled` when Z3 refused it and the sampler held it (#922); the
command appends the sampler's case count to `sampled`.

**Verified behaviors:**

- **Status label per row shape** _[verified]_
  - `(true, false, false, CachedProofState.Verified)` == "stale"
  - `(true, false, true, CachedProofState.Verified)` == "stale"
  - `(true, true, false, CachedProofState.Uncached)` == "stale"
  - `(false, true, false, CachedProofState.Unverified)` == "tainted-by-extern"
  - `(false, false, false, CachedProofState.Verified)` == "proven"
  - `(false, false, true, CachedProofState.Verified)` == "sampled"
  - `(false, false, false, CachedProofState.Failed)` == "failed"
  - `(false, false, true, CachedProofState.Failed)` == "failed"
  - `(false, false, false, CachedProofState.Unverified)` == "unverified"
  - `(false, false, false, CachedProofState.Refused)` == "refused"
  - `(false, false, true, CachedProofState.Refused)` == "refused"
  - `(false, false, false, CachedProofState.Uncached)` == "uncached"

