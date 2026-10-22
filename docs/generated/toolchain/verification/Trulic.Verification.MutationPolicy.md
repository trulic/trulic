# Module: Trulic.Verification.MutationPolicy

## Rationale

> Single source of truth for how a mutation variant's run is classified
> (ADR-0019): fold the (state, reason) evidence of the variant's executed
> oracle rows into a native outcome — distinguished (by row failure, by
> defect, by analysis, by a forall claim), indistinguishable, no independent
> oracle, unassessed, or proved equivalent. The mutation runner calls the
> functions generated from this module instead of re-implementing the
> fold; the C# adapter translates vocabulary only.

## Unions

### `RowState`

The four-state verification outcome model (ADR-0002) as observed on a
variant run's executed oracle rows.

- **`Verified`**
- **`Failed`**
- **`Unverified`**
- **`Refused`**

### `RowReason`

Why a non-Verified row outcome occurred, folded to the categories the
classification distinguishes. Defect is a runtime defect the variant
introduced (overflow, division by zero, an unhandled rejection);
Infrastructure is a loss in the harness (host-compile failure, a Run
delegate that reported nothing) — evidence of nothing. NotApplicable
covers Verified, Failed, and Refused rows, whose reason plays no part.

- **`NotApplicable`**
- **`Defect`**
- **`Infrastructure`**

### `DistinguishedBy`

Which channel separated a variant from the original.

- **`ByRowFailure`** — A valid oracle row failed on the variant.
- **`ByDefect`** — The variant introduced a runtime defect an oracle row surfaced.
- **`ByAnalysis`** — Semantic analysis rejected the mutated module — evidence about the type system, excluded from the distinguishing-power denominator.
- **`ByProof`** — A baseline-Verified `verify … forall` claim on the mutated declaration flipped under re-discharge (the opt-in forall tier). A proven claim is judged by Z3 and a sampled one by the sampler (#922).

### `EquivalenceEvidence`

How a variant was proved equivalent to the original.

- **`Proved`** — The SMT tier proved variant and original compute the same function over the declared input domain, defect-freedom side-conditions included (ADR-0019).

### `MutationOutcome`

The native mutation outcome vocabulary (ADR-0019, CONTEXT.md).

- **`Distinguished`(By: DistinguishedBy)**
- **`Indistinguishable`**
- **`NoIndependentOracle`**
- **`Unassessed`**
- **`Equivalent`(Evidence: EquivalenceEvidence)**

### `RowSignal`

The evidence one executed oracle row contributes to a variant's
classification.

- **`Distinguishes`(By: DistinguishedBy)** — The row separated the variant from the original.
- **`NoEvidence`** — The row was lost to the harness; its verdict is unknown.
- **`Agrees`** — The row held on the variant exactly as on the baseline.

### `EquivalenceVerdict`

What the lazy equivalence check concluded about an indistinguishable
candidate.

- **`Proved`** — Variant ≡ original over the declared domain, defect-freedom deltas included.
- **`Disproved`** — The prover found a separating input — the variant is distinguishable in principle, just not by the current rows.
- **`RefusedCheck`** — The encoder declined (unencodable types, defect-freedom unprovable, out-of-fragment construct). The variant stays indistinguishable and the runner records the diagnostic code and cause — never silently equivalent.

### `MutationLoss`

What a run lost, if anything. A property of the RUN, not of the gate:
every output reads this one fact — the console line, the JSON artifact,
the baseline write, the exit code — so no consumer re-derives it and
none of them can disagree.

- **`NoLoss`** — Every variant the run derived reached a verdict.
- **`VariantsLost`** — The harness dropped at least one variant before it reached a verdict.
- **`NothingAssessed`** — No variant entered the distinguishing-power denominator, and entanglement is part of why: the run assessed nothing.
- **`NothingDerived`** — The catalog derived no variant at all, so the run measured its own reach rather than the verify surface (#755).

## Functions

### `pure SignalOf(state: RowState, reason: RowReason): RowSignal`

Classify one executed row's evidence. A Failed row is the oracle doing
its job; an Unverified row with a defect reason is the variant crashing
where the original did not; an Unverified row lost to the harness — and
a Refused row, which declined rather than judged — is evidence of
nothing.

**Verified behaviors:**

- **Row signal per state and reason** _[verified]_
  - `(RowState.Verified, RowReason.NotApplicable)` == RowSignal.Agrees
  - `(RowState.Verified, RowReason.Defect)` == RowSignal.Agrees
  - `(RowState.Verified, RowReason.Infrastructure)` == RowSignal.Agrees
  - `(RowState.Failed, RowReason.NotApplicable)` == RowSignal.Distinguishes(DistinguishedBy.ByRowFailure)
  - `(RowState.Failed, RowReason.Defect)` == RowSignal.Distinguishes(DistinguishedBy.ByRowFailure)
  - `(RowState.Failed, RowReason.Infrastructure)` == RowSignal.Distinguishes(DistinguishedBy.ByRowFailure)
  - `(RowState.Unverified, RowReason.Defect)` == RowSignal.Distinguishes(DistinguishedBy.ByDefect)
  - `(RowState.Unverified, RowReason.Infrastructure)` == RowSignal.NoEvidence
  - `(RowState.Unverified, RowReason.NotApplicable)` == RowSignal.NoEvidence
  - `(RowState.Refused, RowReason.NotApplicable)` == RowSignal.NoEvidence
  - `(RowState.Refused, RowReason.Defect)` == RowSignal.NoEvidence
  - `(RowState.Refused, RowReason.Infrastructure)` == RowSignal.NoEvidence

### `pure CombineSignals(acc: RowSignal, next: RowSignal): RowSignal`

Fold two row signals. Distinguishing evidence dominates — one failing
row separates the variant no matter what the others did — and an
evidence loss dominates agreement, because the lost row might have
distinguished. The fold's identity is Agrees.

**Verified behaviors:**

- **Signal fold precedence** _[verified]_
  - `(RowSignal.Distinguishes(DistinguishedBy.ByRowFailure), RowSignal.Agrees)` == RowSignal.Distinguishes(DistinguishedBy.ByRowFailure)
  - `(RowSignal.Distinguishes(DistinguishedBy.ByRowFailure), RowSignal.NoEvidence)` == RowSignal.Distinguishes(DistinguishedBy.ByRowFailure)
  - `(RowSignal.Distinguishes(DistinguishedBy.ByDefect), RowSignal.Distinguishes(DistinguishedBy.ByRowFailure))` == RowSignal.Distinguishes(DistinguishedBy.ByDefect)
  - `(RowSignal.NoEvidence, RowSignal.Distinguishes(DistinguishedBy.ByDefect))` == RowSignal.Distinguishes(DistinguishedBy.ByDefect)
  - `(RowSignal.NoEvidence, RowSignal.NoEvidence)` == RowSignal.NoEvidence
  - `(RowSignal.NoEvidence, RowSignal.Agrees)` == RowSignal.NoEvidence
  - `(RowSignal.Agrees, RowSignal.Distinguishes(DistinguishedBy.ByRowFailure))` == RowSignal.Distinguishes(DistinguishedBy.ByRowFailure)
  - `(RowSignal.Agrees, RowSignal.NoEvidence)` == RowSignal.NoEvidence
  - `(RowSignal.Agrees, RowSignal.Agrees)` == RowSignal.Agrees

### `pure Classify(analysisRejected: Boolean, oracleEmpty: Boolean, folded: RowSignal): MutationOutcome`

Classify a variant run. Analysis rejection is decided before any
compile or execution; an entitled oracle emptied by entanglement is a
finding of its own (the mirroring tautology made visible); otherwise
the folded row evidence decides. A variant whose site no oracle row
reaches executes nothing, folds the identity (Agrees), and is honestly
Indistinguishable.

**Verified behaviors:**

- **Variant classification** _[verified]_
  - `(true, false, RowSignal.Agrees)` == MutationOutcome.Distinguished(DistinguishedBy.ByAnalysis)
  - `(true, true, RowSignal.Agrees)` == MutationOutcome.Distinguished(DistinguishedBy.ByAnalysis)
  - `(false, true, RowSignal.Agrees)` == MutationOutcome.NoIndependentOracle
  - `(false, false, RowSignal.Distinguishes(DistinguishedBy.ByRowFailure))` == MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure)
  - `(false, false, RowSignal.Distinguishes(DistinguishedBy.ByDefect))` == MutationOutcome.Distinguished(DistinguishedBy.ByDefect)
  - `(false, false, RowSignal.NoEvidence)` == MutationOutcome.Unassessed
  - `(false, false, RowSignal.Agrees)` == MutationOutcome.Indistinguishable

### `pure ProofFlipDistinguishes(variantOutcome: RowState): Boolean`

Whether a re-discharged forall claim's outcome, against its
baseline-Verified self, distinguishes the variant: a flip to Failed or
Refused is evidence (the claim no longer holds, or no longer even
encodes); a flip to Unverified is solver loss, evidence of nothing;
Verified is no flip at all.

**Verified behaviors:**

- **Proof flip per variant outcome** _[verified]_
  - `RowState.Verified` == false
  - `RowState.Failed` == true
  - `RowState.Refused` == true
  - `RowState.Unverified` == false

### `pure ApplyProofTier(rowOutcome: MutationOutcome, proofDistinguishes: Boolean): MutationOutcome`

Fold the opt-in forall tier into a row-based outcome. Its evidence
can only upgrade an Indistinguishable variant — every other outcome is
already decided by a stronger channel, or by the absence of any
entitled channel.

**Verified behaviors:**

- **Proof tier application** _[verified]_
  - `(MutationOutcome.Indistinguishable, true)` == MutationOutcome.Distinguished(DistinguishedBy.ByProof)
  - `(MutationOutcome.Indistinguishable, false)` == MutationOutcome.Indistinguishable
  - `(MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure), true)` == MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure)
  - `(MutationOutcome.NoIndependentOracle, true)` == MutationOutcome.NoIndependentOracle
  - `(MutationOutcome.Unassessed, true)` == MutationOutcome.Unassessed

### `pure ApplyEquivalence(rowOutcome: MutationOutcome, verdict: EquivalenceVerdict): MutationOutcome`

Fold the equivalence verdict into an outcome. Only a proved
equivalence reclassifies, and only an Indistinguishable candidate is
ever submitted; a disproof or refusal leaves the finding standing.

**Verified behaviors:**

- **Equivalence application** _[verified]_
  - `(MutationOutcome.Indistinguishable, EquivalenceVerdict.Proved)` == MutationOutcome.Equivalent(EquivalenceEvidence.Proved)
  - `(MutationOutcome.Indistinguishable, EquivalenceVerdict.Disproved)` == MutationOutcome.Indistinguishable
  - `(MutationOutcome.Indistinguishable, EquivalenceVerdict.RefusedCheck)` == MutationOutcome.Indistinguishable
  - `(MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure), EquivalenceVerdict.Proved)` == MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure)
  - `(MutationOutcome.NoIndependentOracle, EquivalenceVerdict.Proved)` == MutationOutcome.NoIndependentOracle

### `pure ChannelCountsInDenominator(channel: DistinguishedBy): Boolean`

Whether a distinguishing channel enters the distinguishing-power
denominator: analysis rejection is evidence about the type system, not
the rows, so it is reported separately and excluded (ADR-0019).

**Verified behaviors:**

- **Channel denominator membership** _[verified]_
  - `DistinguishedBy.ByRowFailure` == true
  - `DistinguishedBy.ByDefect` == true
  - `DistinguishedBy.ByProof` == true
  - `DistinguishedBy.ByAnalysis` == false

### `pure MutateGateFindings(indistinguishable: Integer, newIndistinguishable: Integer, failOnIndistinguishable: Boolean, failOnNew: Boolean): Integer`

How many findings the `compile mutate` gate counts, given the gates the
caller selected: `--fail-on indistinguishable` counts every
indistinguishable variant, the Logic-Hash ratchet (`--fail-on-new`)
counts only the indistinguishable variants whose target declaration's
Logic Hash changed against the stored baseline. Every ratchet finding
is an indistinguishable variant, so the full gate subsumes the ratchet
when both are selected — a finding is never counted twice. With
neither selected the run is informational and nothing gates.

**Verified behaviors:**

- **Gate selection** _[verified]_
  - `(3, 1, true, false)` == 3
  - `(3, 1, false, true)` == 1
  - `(3, 1, true, true)` == 3
  - `(3, 1, false, false)` == 0

### `pure MutateMeasurementLoss(unassessed: Integer, noIndependentOracle: Integer, denominator: Integer, derived: Integer): MutationLoss`

What the run lost. A run that derived nothing reports NothingDerived:
the catalog, not the verify surface, is what it measured. A dropped
variant reports VariantsLost: nothing judged it, so a count taken over
the rest is silence about it. An empty denominator with at least one
no-oracle variant reports NothingAssessed: entanglement emptied the rows
entitled to judge, so reading that run as clean is the mirroring
tautology passing itself. The denominator is the ASSESSED population,
not the derived one, so one variant leaving by another door cannot hide
the emptiness. The other two doors out of the denominator carry evidence
rather than silence — an analysis-rejected variant is the type system
doing the work, and a proved-equivalent variant carries a certificate —
so a denominator only they empty is no loss. Which gate the caller
selected plays no part: this is what the run measured, and every output
reads it. MutateExitCode is where a gate turns a loss into an exit code.

**Verified behaviors:**

- **Measurement loss** _[verified]_
  - `(0, 0, 0, 0)` == MutationLoss.NothingDerived
  - `(0, 0, 1, 1)` == MutationLoss.NoLoss
  - `(1, 0, 0, 1)` == MutationLoss.VariantsLost
  - `(0, 1, 0, 1)` == MutationLoss.NothingAssessed
  - `(0, 1, 1, 2)` == MutationLoss.NoLoss
  - `(1, 1, 0, 2)` == MutationLoss.VariantsLost
  - `(0, 0, 0, 1)` == MutationLoss.NoLoss

### `pure MutateExitCode(baselineRefused: Boolean, loss: MutationLoss, gateSelected: Boolean, gateFindings: Integer): Integer`

The `compile mutate` process exit code, and the one place a selected
gate turns a run's loss into a verdict. A refusal is its own failure
mode with its own code — the run never measured anything, which must not
read like a gate failure. Two invocations refuse: one against a non-green
baseline, and one that asks for a whole-tree baseline from a run scoped
to a single declaration. A real finding takes
the third code and outranks a loss, because a run that produced a
finding did measure something and the finding is the actionable half. A
dropped variant or an unassessed denominator takes a fourth code under a
selected gate: zero findings over evidence nothing judged is not the
same claim as a clean gate. A run that derived nothing exits 0 — it
measured the catalog's reach, which #755 owns — and an informational run
exits 0 whatever it lost, because it gates nothing. Option and input
errors exit 1 before this decision is ever consulted.

**Verified behaviors:**

- **Mutate exit decision** _[verified]_
  - `(true, MutationLoss.NoLoss, true, 0)` == 2
  - `(true, MutationLoss.VariantsLost, true, 0)` == 2
  - `(true, MutationLoss.NoLoss, true, 3)` == 2
  - `(false, MutationLoss.NoLoss, true, 2)` == 3
  - `(false, MutationLoss.VariantsLost, true, 2)` == 3
  - `(false, MutationLoss.VariantsLost, true, 0)` == 4
  - `(false, MutationLoss.NothingAssessed, true, 0)` == 4
  - `(false, MutationLoss.NothingDerived, true, 0)` == 0
  - `(false, MutationLoss.NoLoss, true, 0)` == 0
  - `(false, MutationLoss.VariantsLost, false, 0)` == 0
  - `(false, MutationLoss.NothingAssessed, false, 0)` == 0

### `pure SurfacesContractDiagnostic(outcome: MutationOutcome, isPublicDeclaration: Boolean): Boolean`

Whether an assessed variant surfaces the per-declaration contract
diagnostic (TRULIC3017): only an indistinguishable variant on a public
declaration — the under-constraint finding on an exported surface.
Distinguished variants are the oracle working; no-oracle, unassessed,
and proved-equivalent variants carry no under-constraint claim.

**Verified behaviors:**

- **Contract diagnostic surface** _[verified]_
  - `(MutationOutcome.Indistinguishable, true)` == true
  - `(MutationOutcome.Indistinguishable, false)` == false
  - `(MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure), true)` == false
  - `(MutationOutcome.Distinguished(DistinguishedBy.ByAnalysis), true)` == false
  - `(MutationOutcome.NoIndependentOracle, true)` == false
  - `(MutationOutcome.Unassessed, true)` == false
  - `(MutationOutcome.Equivalent(EquivalenceEvidence.Proved), true)` == false

### `pure CountsInDenominator(outcome: MutationOutcome): Boolean`

Whether an outcome enters the distinguishing-power denominator.
Analysis-rejected variants are evidence about the type system, not the
rows; proved-equivalent variants compute the same function; a variant
with no independent oracle, or one lost to infrastructure, asserts
nothing either way.

**Verified behaviors:**

- **Denominator membership** _[verified]_
  - `MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure)` == true
  - `MutationOutcome.Distinguished(DistinguishedBy.ByDefect)` == true
  - `MutationOutcome.Distinguished(DistinguishedBy.ByProof)` == true
  - `MutationOutcome.Distinguished(DistinguishedBy.ByAnalysis)` == false
  - `MutationOutcome.Indistinguishable` == true
  - `MutationOutcome.NoIndependentOracle` == false
  - `MutationOutcome.Unassessed` == false
  - `MutationOutcome.Equivalent(EquivalenceEvidence.Proved)` == false

