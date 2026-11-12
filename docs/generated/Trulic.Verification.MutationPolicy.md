# Module: Trulic.Verification.MutationPolicy

_Numeric model: `exact-rational-v1` (language reference §4.8)._

## Rationale

> Single source of truth for how a mutation variant's run is classified
> (ADR-0019): fold the (state, reason) evidence of the variant's executed
> oracle rows into a native outcome — distinguished (by row failure, by
> defect, by analysis, by a forall claim), indistinguishable, no independent
> oracle, unassessed, or equivalent by proof or sampling. The mutation
> runner calls the generated functions instead of re-implementing the fold;
> the C# adapter translates vocabulary only.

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

How a variant was judged equivalent to the original.

- **`Proved`** — The SMT tier proved variant and original compute the same function over the declared input domain, with equal modeled fault behavior and equal successful observations (ADR-0019).
- **`Sampled`** — The deterministic sample found no distinguishing input.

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

- **`Proved`** — Variant and original have equal modeled fault domains and observations.
- **`EquivalentBySampling`** — No distinguishing input in the deterministic sample.
- **`Disproved`** — The check found a separating input — the variant is distinguishable in principle, just not by the current rows.
- **`RefusedCheck`** — Neither mechanism can compare the variant. The runner records the diagnostic code and cause; the variant stays indistinguishable.

### `ComparisonEvidence`

Omitted when the run stored no comparison evidence kind.

- **`DistinguishedAtInput`** — The whole subjects differed at an input from a predicate or sampled disproof.
- **`SampledEquivalent`** — Sampling compared whole-subject outcomes and found agreement.
- **`Inconclusive`** — Whole-subject comparison ran but did not decide equivalence.
- **`OperationalLoss`** — A resource failure stopped comparison, possibly before any input was compared.

### `SurvivorGuidance`

The user action justified by whole-subject comparison evidence.

- **`OfferRowCandidateAccepted`**
- **`OfferRowCandidateRejected`**
- **`OfferRowNeutral`**
- **`AdviseDeletion`**
- **`ExplainInconclusive`**
- **`ExplainOperationalLoss`**

### `ObservedOutcome`

- **`Returned`**
- **`Rejected`**
- **`Faulted`**
- **`Unknown`**

### `MutationLoss`

What a run lost, if anything. A property of the RUN, not of the gate:
every output reads this one fact — the console line, the JSON artifact,
the baseline write, the exit code — so no consumer re-derives it and
none of them can disagree.

- **`NoLoss`** — Every variant the run derived reached a verdict.
- **`VariantsLost`** — The harness dropped at least one variant before it reached a verdict.
- **`NothingAssessed`** — No variant entered the distinguishing-power denominator, and entanglement is part of why: the run assessed nothing.
- **`NothingDerived`** — The catalog derived no variant at all, so the run measured its own reach rather than the verify surface (#755).

## Enums

### `EquivalenceSampling`

Fixed equivalence sampling constants; no project configuration overrides them.

| Member | Value | Wire string | Description |
|---|---|---|---|
| `Seed` | 1285 | `Seed` | — |
| `Cases` | 1000 | `Cases` | — |

## Functions

### `pure SignalOf(state: RowState, reason: RowReason): RowSignal`

Classify one executed row's evidence. A Failed row is the oracle doing
its job; an Unverified row with a defect reason is the variant crashing
where the original did not; an Unverified row lost to the harness — and
a Refused row, which declined rather than judged — is evidence of
nothing.

**Evidence:** 5 outcomes · 5 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 5

**Mutation:** 5 variants · 5 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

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

**Evidence:** 5 outcomes · 5 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 4

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Signal fold precedence** _[verified]_
  - `(acc: RowSignal.Distinguishes(DistinguishedBy.ByRowFailure), next: RowSignal.Agrees)` == RowSignal.Distinguishes(DistinguishedBy.ByRowFailure)
  - `(acc: RowSignal.Distinguishes(DistinguishedBy.ByRowFailure), next: RowSignal.NoEvidence)` == RowSignal.Distinguishes(DistinguishedBy.ByRowFailure)
  - `(acc: RowSignal.Distinguishes(DistinguishedBy.ByDefect), next: RowSignal.Distinguishes(DistinguishedBy.ByRowFailure))` == RowSignal.Distinguishes(DistinguishedBy.ByDefect)
  - `(acc: RowSignal.NoEvidence, next: RowSignal.Distinguishes(DistinguishedBy.ByDefect))` == RowSignal.Distinguishes(DistinguishedBy.ByDefect)
  - `(acc: RowSignal.NoEvidence, next: RowSignal.NoEvidence)` == RowSignal.NoEvidence
  - `(acc: RowSignal.NoEvidence, next: RowSignal.Agrees)` == RowSignal.NoEvidence
  - `(acc: RowSignal.Agrees, next: RowSignal.Distinguishes(DistinguishedBy.ByRowFailure))` == RowSignal.Distinguishes(DistinguishedBy.ByRowFailure)
  - `(acc: RowSignal.Agrees, next: RowSignal.NoEvidence)` == RowSignal.NoEvidence
  - `(acc: RowSignal.Agrees, next: RowSignal.Agrees)` == RowSignal.Agrees

### `pure Classify(analysisRejected: Boolean, oracleEmpty: Boolean, folded: RowSignal): MutationOutcome`

Classify a variant run. Analysis rejection is decided before any
compile or execution; an entitled oracle emptied by entanglement is a
finding of its own (the mirroring tautology made visible); otherwise
the folded row evidence decides. A variant whose site no oracle row
reaches executes nothing, folds the identity (Agrees), and is honestly
Indistinguishable.

**Evidence:** 7 outcomes · 7 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 5

**Mutation:** 5 variants · 5 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Variant classification** _[verified]_
  - `(analysisRejected: true, oracleEmpty: false, folded: RowSignal.Agrees)` == MutationOutcome.Distinguished(DistinguishedBy.ByAnalysis)
  - `(analysisRejected: true, oracleEmpty: true, folded: RowSignal.Agrees)` == MutationOutcome.Distinguished(DistinguishedBy.ByAnalysis)
  - `(analysisRejected: false, oracleEmpty: true, folded: RowSignal.Agrees)` == MutationOutcome.NoIndependentOracle
  - `(analysisRejected: false, oracleEmpty: false, folded: RowSignal.Distinguishes(DistinguishedBy.ByRowFailure))` == MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure)
  - `(analysisRejected: false, oracleEmpty: false, folded: RowSignal.Distinguishes(DistinguishedBy.ByDefect))` == MutationOutcome.Distinguished(DistinguishedBy.ByDefect)
  - `(analysisRejected: false, oracleEmpty: false, folded: RowSignal.NoEvidence)` == MutationOutcome.Unassessed
  - `(analysisRejected: false, oracleEmpty: false, folded: RowSignal.Agrees)` == MutationOutcome.Indistinguishable

### `pure ProofFlipDistinguishes(variantOutcome: RowState): Boolean`

Whether a re-discharged forall claim's outcome, against its
baseline-Verified self, distinguishes the variant: a flip to Failed or
Refused is evidence (the claim no longer holds, or no longer even
encodes); a flip to Unverified is solver loss, evidence of nothing;
Verified is no flip at all.

**Evidence:** 3 outcomes · 3 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 3

**Mutation:** no variants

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

**Evidence:** 4 outcomes · 4 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 3

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Proof tier application** _[verified]_
  - `(MutationOutcome.Indistinguishable, true)` == MutationOutcome.Distinguished(DistinguishedBy.ByProof)
  - `(MutationOutcome.Indistinguishable, false)` == MutationOutcome.Indistinguishable
  - `(MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure), true)` == MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure)
  - `(MutationOutcome.NoIndependentOracle, true)` == MutationOutcome.NoIndependentOracle
  - `(MutationOutcome.Unassessed, true)` == MutationOutcome.Unassessed

### `pure GuidanceForComparison(evidence: ComparisonEvidence, candidate: ObservedOutcome, rowPresent: Boolean): SurvivorGuidance`

Select guidance from typed evidence, never from diagnostic prose.

**Evidence:** 9 outcomes · 9 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 7

**Mutation:** 8 variants · 8 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Comparison guidance** _[verified]_
  - `(evidence: ComparisonEvidence.DistinguishedAtInput, candidate: ObservedOutcome.Returned, rowPresent: true)` == SurvivorGuidance.OfferRowCandidateAccepted
  - `(evidence: ComparisonEvidence.DistinguishedAtInput, candidate: ObservedOutcome.Rejected, rowPresent: true)` == SurvivorGuidance.OfferRowCandidateRejected
  - `(evidence: ComparisonEvidence.DistinguishedAtInput, candidate: ObservedOutcome.Faulted, rowPresent: true)` == SurvivorGuidance.OfferRowNeutral
  - `(evidence: ComparisonEvidence.DistinguishedAtInput, candidate: ObservedOutcome.Unknown, rowPresent: false)` == SurvivorGuidance.OfferRowNeutral
  - `(evidence: ComparisonEvidence.SampledEquivalent, candidate: ObservedOutcome.Rejected, rowPresent: true)` == SurvivorGuidance.AdviseDeletion
  - `(evidence: ComparisonEvidence.Inconclusive, candidate: ObservedOutcome.Returned, rowPresent: false)` == SurvivorGuidance.ExplainInconclusive
  - `(evidence: ComparisonEvidence.OperationalLoss, candidate: ObservedOutcome.Unknown, rowPresent: false)` == SurvivorGuidance.ExplainOperationalLoss

### `pure ApplyEquivalence(rowOutcome: MutationOutcome, verdict: EquivalenceVerdict): MutationOutcome`

Fold proof or sampled evidence into an outcome. Only an
Indistinguishable candidate is submitted; disproof and refusal leave it.

**Evidence:** 5 outcomes · 5 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 4

**Mutation:** 3 variants · 3 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Equivalence application** _[verified]_
  - `(MutationOutcome.Indistinguishable, EquivalenceVerdict.Proved)` == MutationOutcome.Equivalent(EquivalenceEvidence.Proved)
  - `(MutationOutcome.Indistinguishable, EquivalenceVerdict.EquivalentBySampling)` == MutationOutcome.Equivalent(EquivalenceEvidence.Sampled)
  - `(MutationOutcome.Indistinguishable, EquivalenceVerdict.Disproved)` == MutationOutcome.Indistinguishable
  - `(MutationOutcome.Indistinguishable, EquivalenceVerdict.RefusedCheck)` == MutationOutcome.Indistinguishable
  - `(MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure), EquivalenceVerdict.Proved)` == MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure)
  - `(MutationOutcome.NoIndependentOracle, EquivalenceVerdict.Proved)` == MutationOutcome.NoIndependentOracle

### `pure ChannelCountsInDenominator(channel: DistinguishedBy): Boolean`

Whether a distinguishing channel enters the distinguishing-power
denominator: analysis rejection is evidence about the type system, not
the rows, so it is reported separately and excluded (ADR-0019).

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** no variants

**Verified behaviors:**

- **Channel denominator membership** _[verified]_
  - `DistinguishedBy.ByRowFailure` == true
  - `DistinguishedBy.ByDefect` == true
  - `DistinguishedBy.ByProof` == true
  - `DistinguishedBy.ByAnalysis` == false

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
reads it, and the build fails on VariantsLost and NothingAssessed.

**Evidence:** 10 outcomes · 10 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 5

**Mutation:** 12 variants · 12 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Measurement loss** _[verified]_
  - `(unassessed: 0, noIndependentOracle: 0, denominator: 0, derived: 0)` == MutationLoss.NothingDerived
  - `(unassessed: 0, noIndependentOracle: 0, denominator: 1, derived: 1)` == MutationLoss.NoLoss
  - `(unassessed: 1, noIndependentOracle: 0, denominator: 0, derived: 1)` == MutationLoss.VariantsLost
  - `(unassessed: 0, noIndependentOracle: 1, denominator: 0, derived: 1)` == MutationLoss.NothingAssessed
  - `(unassessed: 0, noIndependentOracle: 1, denominator: 1, derived: 2)` == MutationLoss.NoLoss
  - `(unassessed: 1, noIndependentOracle: 1, denominator: 0, derived: 2)` == MutationLoss.VariantsLost
  - `(unassessed: 0, noIndependentOracle: 0, denominator: 0, derived: 1)` == MutationLoss.NoLoss

### `pure SurfacesContractDiagnostic(outcome: MutationOutcome, isLibraryInternalExtern: Boolean): Boolean`

Whether an assessed variant surfaces the per-declaration contract
diagnostic (TRULIC3017): only an indistinguishable variant, the
under-constraint finding, and not on a library-internal extern (a bare
`extern`, exempt from the exported surface's obligations). A private
function's survivors surface: its callers' rows are its oracle (#1278).
Distinguished variants are the oracle working; no-oracle, unassessed,
and proved-equivalent variants carry no under-constraint claim.

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Contract diagnostic surface** _[verified]_
  - `(MutationOutcome.Indistinguishable, false)` == true
  - `(MutationOutcome.Indistinguishable, true)` == false
  - `(MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure), false)` == false
  - `(MutationOutcome.Distinguished(DistinguishedBy.ByAnalysis), false)` == false
  - `(MutationOutcome.NoIndependentOracle, false)` == false
  - `(MutationOutcome.Unassessed, false)` == false
  - `(MutationOutcome.Equivalent(EquivalenceEvidence.Proved), false)` == false

### `pure CountsInDenominator(outcome: MutationOutcome): Boolean`

Whether an outcome enters the distinguishing-power denominator.
Analysis-rejected variants are evidence about the type system, not the
rows; equivalent variants carry proof or sampled evidence; a variant
with no independent oracle, or one lost to infrastructure, asserts
nothing either way.

**Evidence:** 3 outcomes · 3 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 3

**Mutation:** no variants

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

### `pure ExecutedRowReason(noOutcome: Boolean, operationalFailure: Boolean): RowReason`

Operational failure and missing outcomes carry no mutation evidence.

**Evidence:** 6 outcomes · 6 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 3

**Mutation:** 4 variants · 3 by rows · 0 by defect · 0 by analysis · 0 by proof · 1 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **all executed row loss states** _[verified]_
  - `(noOutcome: false, operationalFailure: false)` == RowReason.Defect
  - `(noOutcome: true, operationalFailure: false)` == RowReason.Infrastructure
  - `(noOutcome: false, operationalFailure: true)` == RowReason.Infrastructure
  - `(noOutcome: true, operationalFailure: true)` == RowReason.Infrastructure

### `pure ReuseEvidence(catalogMatches: Boolean, sourceMatches: Boolean, currentMeasurement: Boolean, complete: Boolean): Boolean`

Reuse requires current producer evidence, matching source and a complete assessment.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 6 variants · 3 by rows · 0 by defect · 0 by analysis · 0 by proof · 3 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **all reuse states** _[verified]_
  - `(catalogMatches: false, sourceMatches: false, currentMeasurement: false, complete: false)` == false
  - `(catalogMatches: false, sourceMatches: false, currentMeasurement: false, complete: true)` == false
  - `(catalogMatches: false, sourceMatches: false, currentMeasurement: true, complete: false)` == false
  - `(catalogMatches: false, sourceMatches: false, currentMeasurement: true, complete: true)` == false
  - `(catalogMatches: false, sourceMatches: true, currentMeasurement: false, complete: false)` == false
  - `(catalogMatches: false, sourceMatches: true, currentMeasurement: false, complete: true)` == false
  - `(catalogMatches: false, sourceMatches: true, currentMeasurement: true, complete: false)` == false
  - `(catalogMatches: false, sourceMatches: true, currentMeasurement: true, complete: true)` == false
  - `(catalogMatches: true, sourceMatches: false, currentMeasurement: false, complete: false)` == false
  - `(catalogMatches: true, sourceMatches: false, currentMeasurement: false, complete: true)` == false
  - `(catalogMatches: true, sourceMatches: false, currentMeasurement: true, complete: false)` == false
  - `(catalogMatches: true, sourceMatches: false, currentMeasurement: true, complete: true)` == false
  - `(catalogMatches: true, sourceMatches: true, currentMeasurement: false, complete: false)` == false
  - `(catalogMatches: true, sourceMatches: true, currentMeasurement: false, complete: true)` == false
  - `(catalogMatches: true, sourceMatches: true, currentMeasurement: true, complete: false)` == false
  - `(catalogMatches: true, sourceMatches: true, currentMeasurement: true, complete: true)` == true

## Module evidence

**Evidence:** 61 outcomes · 61 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 47

**Mutation:** 48 variants · 44 by rows · 0 by defect · 0 by analysis · 0 by proof · 4 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 61 outcomes · 61 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 47; mutation: 48 variants · 44 by rows · 0 by defect · 0 by analysis · 0 by proof · 4 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

