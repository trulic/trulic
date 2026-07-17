# Module: CliPolicy

_Emit namespace: `Trulic.Cli.CliPolicy`_

## Rationale

> Single source of truth for the CLI's pure command-surface decisions:
> which --logger selections are usable and how a cached proof claim is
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

