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

### `FailOnMode`

How the `--fail-on` family of `compile verify` selects the verification
states that fail the build.

- **`Default`** — Neither flag: the default set of ADR-0002, which holds failed and unverified.
- **`AddToDefault`** — `--fail-on <states>`: the named states join the default set, so a stricter request stays stricter.
- **`ReplaceDefault`** — `--fail-on-only <states>`: the named states replace the default set, which is the only way to drop a default state.
- **`SelectNone`** — `none`: the explicit empty set. No state fails the build.
- **`RejectBothFlags`** — Both flags at once. One adds and the other replaces, so the pair has no single meaning and the command reports the conflict.

### `EmptyInputDecision`

What a gate command does with a source tree that holds no `.trulic`
file.

- **`Proceed`** — The tree holds at least one module, so the command runs.
- **`AllowEmpty`** — The tree holds no module and the caller declared that acceptable.
- **`RejectEmpty`** — The tree holds no module and the caller declared nothing. A gate that passes here reports a green build for a renamed or emptied directory.

## Functions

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

Select the mode from the two flags. The conflict dominates, because a
command line that asks for two different sets selects neither; `none`
dominates the flag that carries it, because the empty set is the same
set from both spellings.

**Verified behaviors:**

- **Fail-on flag selection** _[verified]_
  - `(true, true, false)` == FailOnMode.RejectBothFlags
  - `(true, true, true)` == FailOnMode.RejectBothFlags
  - `(true, false, true)` == FailOnMode.SelectNone
  - `(false, true, true)` == FailOnMode.SelectNone
  - `(true, false, false)` == FailOnMode.AddToDefault
  - `(false, true, false)` == FailOnMode.ReplaceDefault
  - `(false, false, false)` == FailOnMode.Default

### `pure StateFailsBuild(mode: FailOnMode, mentioned: Boolean, inDefaultSet: Boolean): Boolean`

Whether one verification state fails the build under the selected mode.
`mentioned` says the caller named the state on the flag; `inDefaultSet`
says the state belongs to the default set of ADR-0002. The rejected
mode selects nothing, because the command stops before it runs.

**Verified behaviors:**

- **State selection per mode** _[verified]_
  - `(FailOnMode.Default, false, true)` == true
  - `(FailOnMode.Default, true, false)` == false
  - `(FailOnMode.AddToDefault, false, true)` == true
  - `(FailOnMode.AddToDefault, true, false)` == true
  - `(FailOnMode.AddToDefault, false, false)` == false
  - `(FailOnMode.ReplaceDefault, true, false)` == true
  - `(FailOnMode.ReplaceDefault, false, true)` == false
  - `(FailOnMode.SelectNone, true, true)` == false
  - `(FailOnMode.RejectBothFlags, true, true)` == false

### `pure EmptyInputVerdict(hasSources: Boolean, allowEmpty: Boolean): EmptyInputDecision`

Decide the zero-input case for `compile verify`, `compile check` and
`compile format --check`. Only an explicit `--allow-empty` turns an
empty tree into a pass.

**Verified behaviors:**

- **Empty-input verdict** _[verified]_
  - `(true, false)` == EmptyInputDecision.Proceed
  - `(true, true)` == EmptyInputDecision.Proceed
  - `(false, true)` == EmptyInputDecision.AllowEmpty
  - `(false, false)` == EmptyInputDecision.RejectEmpty

### `pure ProofStatusLabel(isStale: Boolean, taintedByExtern: Boolean, state: CachedProofState): String`

The status label `compile proof status` prints for one claim row.
Staleness dominates: a stale entry's cached state reflects old logic and
cannot be trusted. Extern taint is an Unverified outcome rendered
distinctly so a permanently-undischargeable proof reads differently from
a timed-out / unknown one.

**Verified behaviors:**

- **Status label per row shape** _[verified]_
  - `(true, false, CachedProofState.Verified)` == "stale"
  - `(true, true, CachedProofState.Uncached)` == "stale"
  - `(false, true, CachedProofState.Unverified)` == "tainted-by-extern"
  - `(false, false, CachedProofState.Verified)` == "verified"
  - `(false, false, CachedProofState.Failed)` == "failed"
  - `(false, false, CachedProofState.Unverified)` == "unverified"
  - `(false, false, CachedProofState.Refused)` == "refused"
  - `(false, false, CachedProofState.Uncached)` == "uncached"

