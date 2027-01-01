# Module: Trulic.Verification.MutationPolicy

[Source file](../../src/Trulic.Verification/MutationPolicy.trulic)

_Project: `src/Trulic.Verification`_

## Rationale

> Single source of truth for how a mutation variant's run is classified
> (ADR-0019): fold the (state, reason) evidence of the variant's executed
> oracle rows into a native outcome — distinguished (by row failure, by
> defect, by analysis, by a forall claim), indistinguishable, no independent
> oracle, unassessed, or equivalent by proof or exhaustive comparison. The mutation
> runner calls the generated functions instead of re-implementing the fold;
> the C# adapter translates vocabulary only.

## Scenarios

- Row signal per state and reason · `SignalOf` · verified
- Signal fold precedence · `CombineSignals` · verified
- Variant classification · `Classify` · verified
- Proof flip per variant outcome · `ProofFlipDistinguishes` · verified
- Proof tier application · `ApplyProofTier` · verified
- Comparison guidance · `GuidanceForComparison` · verified
- Equivalence application · `ApplyEquivalence` · verified
- Channel denominator membership · `ChannelCountsInDenominator` · verified
- Measurement loss · `MutateMeasurementLoss` · verified
- Contract diagnostic surface · `SurfacesContractDiagnostic` · verified
- Denominator membership · `CountsInDenominator` · verified
- all executed row loss states · `ExecutedRowReason` · verified
- all reuse states · `ReuseEvidence` · verified
- only a measured move can stop the search · `StopsArmMoves` · verified
- only an unexplained refusal leaves the exchange open · `OpenExchange` · verified
- only an open exchange without an input is left out · `Measures` · verified
- every outcome's column · `ProgressTallyOf` · verified
- Each check needs an open question and permission to run · `Plan` · verified
- an operational loss or a disagreement ends comparison · `StopComparison` · verified
- exhaustion already checked every input class · `AfterProver` · verified
- an exchange compares the order even on a type · `Route` · verified
- only retry an unsupported arm exchange · `TryArmOrder` · verified
- the first obstacle explains the refusal · `Eligible` · verified
- a sample alone cannot prove equivalence · `AfterSample` · verified
- a masked edit needs whole-subject evidence · `AfterMaskedInput` · verified

**Evidence in this build** · source `561451ec5a8d`

- **Build:** passed
- **Examples:** 177 passed ([SignalOf](Trulic.Verification.MutationPolicy.md#/declarations/function/5369676e616c4f66) 12, [CombineSignals](Trulic.Verification.MutationPolicy.md#/declarations/function/436f6d62696e655369676e616c73) 9, [Classify](Trulic.Verification.MutationPolicy.md#/declarations/function/436c617373696679) 7, [ProofFlipDistinguishes](Trulic.Verification.MutationPolicy.md#/declarations/function/50726f6f66466c697044697374696e67756973686573) 4, [ApplyProofTier](Trulic.Verification.MutationPolicy.md#/declarations/function/4170706c7950726f6f6654696572) 5, [GuidanceForComparison](Trulic.Verification.MutationPolicy.md#/declarations/function/47756964616e6365466f72436f6d70617269736f6e) 7, [ApplyEquivalence](Trulic.Verification.MutationPolicy.md#/declarations/function/4170706c794571756976616c656e6365) 6, [ChannelCountsInDenominator](Trulic.Verification.MutationPolicy.md#/declarations/function/4368616e6e656c436f756e7473496e44656e6f6d696e61746f72) 4, [MutateMeasurementLoss](Trulic.Verification.MutationPolicy.md#/declarations/function/4d75746174654d6561737572656d656e744c6f7373) 7, [SurfacesContractDiagnostic](Trulic.Verification.MutationPolicy.md#/declarations/function/5375726661636573436f6e7472616374446961676e6f73746963) 7, [CountsInDenominator](Trulic.Verification.MutationPolicy.md#/declarations/function/436f756e7473496e44656e6f6d696e61746f72) 8, [ExecutedRowReason](Trulic.Verification.MutationPolicy.md#/declarations/function/4578656375746564526f77526561736f6e) 7, [ReuseEvidence](Trulic.Verification.MutationPolicy.md#/declarations/function/526575736545766964656e6365) 16, [StopsArmMoves](Trulic.Verification.MutationPolicy.md#/declarations/function/53746f707341726d4d6f766573) 11, [OpenExchange](Trulic.Verification.MutationPolicy.md#/declarations/function/4f70656e45786368616e6765) 4, [Measures](Trulic.Verification.MutationPolicy.md#/declarations/function/4d65617375726573) 6, [ProgressTallyOf](Trulic.Verification.MutationPolicy.md#/declarations/function/50726f677265737354616c6c794f66) 9, [Plan](Trulic.Verification.MutationPolicy.md#/declarations/function/506c616e) 10, [StopComparison](Trulic.Verification.MutationPolicy.md#/declarations/function/53746f70436f6d70617269736f6e) 3, [AfterProver](Trulic.Verification.MutationPolicy.md#/declarations/function/416674657250726f766572) 4, [Route](Trulic.Verification.MutationPolicy.md#/declarations/function/526f757465) 5, [TryArmOrder](Trulic.Verification.MutationPolicy.md#/declarations/function/54727941726d4f72646572) 4, [Eligible](Trulic.Verification.MutationPolicy.md#/declarations/function/456c696769626c65) 5, [AfterSample](Trulic.Verification.MutationPolicy.md#/declarations/function/416674657253616d706c65) 10, [AfterMaskedInput](Trulic.Verification.MutationPolicy.md#/declarations/function/41667465724d61736b6564496e707574) 7)
- **Claims about all inputs:** none
- **Outcomes:** 128 of 128 with passing evidence (128 by examples: [SignalOf](Trulic.Verification.MutationPolicy.md#/declarations/function/5369676e616c4f66) 5, [CombineSignals](Trulic.Verification.MutationPolicy.md#/declarations/function/436f6d62696e655369676e616c73) 5, [Classify](Trulic.Verification.MutationPolicy.md#/declarations/function/436c617373696679) 7, [ProofFlipDistinguishes](Trulic.Verification.MutationPolicy.md#/declarations/function/50726f6f66466c697044697374696e67756973686573) 2, [ApplyProofTier](Trulic.Verification.MutationPolicy.md#/declarations/function/4170706c7950726f6f6654696572) 4, [GuidanceForComparison](Trulic.Verification.MutationPolicy.md#/declarations/function/47756964616e6365466f72436f6d70617269736f6e) 9, [ApplyEquivalence](Trulic.Verification.MutationPolicy.md#/declarations/function/4170706c794571756976616c656e6365) 5, [ChannelCountsInDenominator](Trulic.Verification.MutationPolicy.md#/declarations/function/4368616e6e656c436f756e7473496e44656e6f6d696e61746f72) 2, [MutateMeasurementLoss](Trulic.Verification.MutationPolicy.md#/declarations/function/4d75746174654d6561737572656d656e744c6f7373) 10, [SurfacesContractDiagnostic](Trulic.Verification.MutationPolicy.md#/declarations/function/5375726661636573436f6e7472616374446961676e6f73746963) 2, [CountsInDenominator](Trulic.Verification.MutationPolicy.md#/declarations/function/436f756e7473496e44656e6f6d696e61746f72) 3, [ExecutedRowReason](Trulic.Verification.MutationPolicy.md#/declarations/function/4578656375746564526f77526561736f6e) 8, [StopsArmMoves](Trulic.Verification.MutationPolicy.md#/declarations/function/53746f707341726d4d6f766573) 3, [Measures](Trulic.Verification.MutationPolicy.md#/declarations/function/4d65617375726573) 3, [ProgressTallyOf](Trulic.Verification.MutationPolicy.md#/declarations/function/50726f677265737354616c6c794f66) 6, [Plan](Trulic.Verification.MutationPolicy.md#/declarations/function/506c616e) 9, [AfterProver](Trulic.Verification.MutationPolicy.md#/declarations/function/416674657250726f766572) 4, [Route](Trulic.Verification.MutationPolicy.md#/declarations/function/526f757465) 8, [Eligible](Trulic.Verification.MutationPolicy.md#/declarations/function/456c696769626c65) 8, [AfterSample](Trulic.Verification.MutationPolicy.md#/declarations/function/416674657253616d706c65) 13, [AfterMaskedInput](Trulic.Verification.MutationPolicy.md#/declarations/function/41667465724d61736b6564496e707574) 12)
- **Would we notice a change?** [160 changes](Trulic.Verification.MutationPolicy.md#/evidence) · 153 detected · 7 equivalent
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/5369676e616c4f66"></a>

### `pure SignalOf`(state: [RowState](Trulic.Verification.MutationPolicy.md#/declarations/union/526f775374617465), reason: [RowReason](Trulic.Verification.MutationPolicy.md#/declarations/union/526f77526561736f6e)): [RowSignal](Trulic.Verification.MutationPolicy.md#/declarations/union/526f775369676e616c)

Classify one executed row's evidence. A Failed row is the oracle doing
its job; an Unverified row with a defect reason is the variant crashing
where the original did not; an Unverified row lost to the harness — and
a Refused row, which declined rather than judged — is evidence of
nothing.

**Rule:** decision table

| `state` | `reason` | result | shown by |
|---|---|---|---|
| `Failed` | `_` | `RowSignal.Distinguishes(DistinguishedBy.ByRowFailure)` | ["Row signal per state and reason", row 4](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/4), ["Row signal per state and reason", row 5](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/5), ["Row signal per state and reason", row 6](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/6) |
| `Unverified` | `Defect` | `RowSignal.Distinguishes(DistinguishedBy.ByDefect)` | ["Row signal per state and reason", row 7](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/7) |
| `Unverified` | `_` | `RowSignal.NoEvidence` | ["Row signal per state and reason", row 8](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/8), ["Row signal per state and reason", row 9](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/9) |
| `Refused` | `_` | `RowSignal.NoEvidence` | ["Row signal per state and reason", row 10](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/10), ["Row signal per state and reason", row 11](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/11), ["Row signal per state and reason", row 12](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/12) |
| `_` | `_` | `RowSignal.Agrees` | ["Row signal per state and reason", row 1](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/1), ["Row signal per state and reason", row 2](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/2), ["Row signal per state and reason", row 3](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/3) |

**Verified behaviors:**

- **Row signal per state and reason** _[verified]_ — listed examples checked
  - <a id="/functions/SignalOf/verify/1/row/1"></a>`(RowState.Verified, RowReason.NotApplicable)` == RowSignal.Agrees _[verified]_ — returned a value
  - <a id="/functions/SignalOf/verify/1/row/2"></a>`(RowState.Verified, RowReason.Defect)` == RowSignal.Agrees _[verified]_ — returned a value
  - <a id="/functions/SignalOf/verify/1/row/3"></a>`(RowState.Verified, RowReason.Infrastructure)` == RowSignal.Agrees _[verified]_ — returned a value
  - <a id="/functions/SignalOf/verify/1/row/4"></a>`(RowState.Failed, RowReason.NotApplicable)` == RowSignal.Distinguishes(DistinguishedBy.ByRowFailure) _[verified]_ — returned a value
  - <a id="/functions/SignalOf/verify/1/row/5"></a>`(RowState.Failed, RowReason.Defect)` == RowSignal.Distinguishes(DistinguishedBy.ByRowFailure) _[verified]_ — returned a value
  - <a id="/functions/SignalOf/verify/1/row/6"></a>`(RowState.Failed, RowReason.Infrastructure)` == RowSignal.Distinguishes(DistinguishedBy.ByRowFailure) _[verified]_ — returned a value
  - <a id="/functions/SignalOf/verify/1/row/7"></a>`(RowState.Unverified, RowReason.Defect)` == RowSignal.Distinguishes(DistinguishedBy.ByDefect) _[verified]_ — returned a value
  - <a id="/functions/SignalOf/verify/1/row/8"></a>`(RowState.Unverified, RowReason.Infrastructure)` == RowSignal.NoEvidence _[verified]_ — returned a value
  - <a id="/functions/SignalOf/verify/1/row/9"></a>`(RowState.Unverified, RowReason.NotApplicable)` == RowSignal.NoEvidence _[verified]_ — returned a value
  - <a id="/functions/SignalOf/verify/1/row/10"></a>`(RowState.Refused, RowReason.NotApplicable)` == RowSignal.NoEvidence _[verified]_ — returned a value
  - <a id="/functions/SignalOf/verify/1/row/11"></a>`(RowState.Refused, RowReason.Defect)` == RowSignal.NoEvidence _[verified]_ — returned a value
  - <a id="/functions/SignalOf/verify/1/row/12"></a>`(RowState.Refused, RowReason.Infrastructure)` == RowSignal.NoEvidence _[verified]_ — returned a value

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 5 changes · 5 caught by examples

- `DistinguishedBy.ByRowFailure -> DistinguishedBy.ByDefect` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.SignalOf` ["Row signal per state and reason", row 4](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/4), `Trulic.Verification.MutationPolicy.SignalOf` ["Row signal per state and reason", row 5](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/5), `Trulic.Verification.MutationPolicy.SignalOf` ["Row signal per state and reason", row 6](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/6)
- `DistinguishedBy.ByDefect -> DistinguishedBy.ByAnalysis` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.SignalOf` ["Row signal per state and reason", row 7](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/7)
- `RowSignal.NoEvidence -> RowSignal.Agrees` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.SignalOf` ["Row signal per state and reason", row 8](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/8), `Trulic.Verification.MutationPolicy.SignalOf` ["Row signal per state and reason", row 9](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/9)
- `RowSignal.NoEvidence -> RowSignal.Agrees` (occurrence 2) caught by `Trulic.Verification.MutationPolicy.SignalOf` ["Row signal per state and reason", row 10](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/10), `Trulic.Verification.MutationPolicy.SignalOf` ["Row signal per state and reason", row 11](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/11), `Trulic.Verification.MutationPolicy.SignalOf` ["Row signal per state and reason", row 12](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/12)
- `RowSignal.Agrees -> RowSignal.NoEvidence` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.SignalOf` ["Row signal per state and reason", row 1](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/1), `Trulic.Verification.MutationPolicy.SignalOf` ["Row signal per state and reason", row 2](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/2), `Trulic.Verification.MutationPolicy.SignalOf` ["Row signal per state and reason", row 3](Trulic.Verification.MutationPolicy.md#/functions/SignalOf/verify/1/row/3)

<a id="/declarations/function/436f6d62696e655369676e616c73"></a>

### `pure CombineSignals`(acc: [RowSignal](Trulic.Verification.MutationPolicy.md#/declarations/union/526f775369676e616c), next: [RowSignal](Trulic.Verification.MutationPolicy.md#/declarations/union/526f775369676e616c)): [RowSignal](Trulic.Verification.MutationPolicy.md#/declarations/union/526f775369676e616c)

Fold two row signals. Distinguishing evidence dominates — one failing
row separates the variant no matter what the others did — and an
evidence loss dominates agreement, because the lost row might have
distinguished. The fold's identity is Agrees.

**Rule:** cases of `acc`

| case | result | shown by |
|---|---|---|
| `Distinguishes(_)` | `acc` | ["Signal fold precedence", row 1](Trulic.Verification.MutationPolicy.md#/functions/CombineSignals/verify/1/row/1), ["Signal fold precedence", row 2](Trulic.Verification.MutationPolicy.md#/functions/CombineSignals/verify/1/row/2), ["Signal fold precedence", row 3](Trulic.Verification.MutationPolicy.md#/functions/CombineSignals/verify/1/row/3) |
| `NoEvidence` | `match next { Distinguishes(_) => next, _ => RowSignal.NoEvidence }` | ["Signal fold precedence", row 4](Trulic.Verification.MutationPolicy.md#/functions/CombineSignals/verify/1/row/4), ["Signal fold precedence", row 5](Trulic.Verification.MutationPolicy.md#/functions/CombineSignals/verify/1/row/5), ["Signal fold precedence", row 6](Trulic.Verification.MutationPolicy.md#/functions/CombineSignals/verify/1/row/6) |
| `Agrees` | `next` | ["Signal fold precedence", row 7](Trulic.Verification.MutationPolicy.md#/functions/CombineSignals/verify/1/row/7), ["Signal fold precedence", row 8](Trulic.Verification.MutationPolicy.md#/functions/CombineSignals/verify/1/row/8), ["Signal fold precedence", row 9](Trulic.Verification.MutationPolicy.md#/functions/CombineSignals/verify/1/row/9) |

**Verified behaviors:**

- **Signal fold precedence** _[verified]_ — listed examples checked
  - <a id="/functions/CombineSignals/verify/1/row/1"></a>`(acc: RowSignal.Distinguishes(DistinguishedBy.ByRowFailure), next: RowSignal.Agrees)` == RowSignal.Distinguishes(DistinguishedBy.ByRowFailure) _[verified]_ — returned a value
  - <a id="/functions/CombineSignals/verify/1/row/2"></a>`(acc: RowSignal.Distinguishes(DistinguishedBy.ByRowFailure), next: RowSignal.NoEvidence)` == RowSignal.Distinguishes(DistinguishedBy.ByRowFailure) _[verified]_ — returned a value
  - <a id="/functions/CombineSignals/verify/1/row/3"></a>`(acc: RowSignal.Distinguishes(DistinguishedBy.ByDefect), next: RowSignal.Distinguishes(DistinguishedBy.ByRowFailure))` == RowSignal.Distinguishes(DistinguishedBy.ByDefect) _[verified]_ — returned a value
  - <a id="/functions/CombineSignals/verify/1/row/4"></a>`(acc: RowSignal.NoEvidence, next: RowSignal.Distinguishes(DistinguishedBy.ByDefect))` == RowSignal.Distinguishes(DistinguishedBy.ByDefect) _[verified]_ — returned a value
  - <a id="/functions/CombineSignals/verify/1/row/5"></a>`(acc: RowSignal.NoEvidence, next: RowSignal.NoEvidence)` == RowSignal.NoEvidence _[verified]_ — returned a value
  - <a id="/functions/CombineSignals/verify/1/row/6"></a>`(acc: RowSignal.NoEvidence, next: RowSignal.Agrees)` == RowSignal.NoEvidence _[verified]_ — returned a value
  - <a id="/functions/CombineSignals/verify/1/row/7"></a>`(acc: RowSignal.Agrees, next: RowSignal.Distinguishes(DistinguishedBy.ByRowFailure))` == RowSignal.Distinguishes(DistinguishedBy.ByRowFailure) _[verified]_ — returned a value
  - <a id="/functions/CombineSignals/verify/1/row/8"></a>`(acc: RowSignal.Agrees, next: RowSignal.NoEvidence)` == RowSignal.NoEvidence _[verified]_ — returned a value
  - <a id="/functions/CombineSignals/verify/1/row/9"></a>`(acc: RowSignal.Agrees, next: RowSignal.Agrees)` == RowSignal.Agrees _[verified]_ — returned a value

**Evidence:** 5 outcomes · 5 by rows · CC 4

**Mutation:** 2 changes · 2 caught by examples

- `(acc: RowSignal, next: RowSignal) -> (next: RowSignal, acc: RowSignal)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.CombineSignals` ["Signal fold precedence", row 3](Trulic.Verification.MutationPolicy.md#/functions/CombineSignals/verify/1/row/3)
- `RowSignal.NoEvidence -> RowSignal.Agrees` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.CombineSignals` ["Signal fold precedence", row 5](Trulic.Verification.MutationPolicy.md#/functions/CombineSignals/verify/1/row/5), `Trulic.Verification.MutationPolicy.CombineSignals` ["Signal fold precedence", row 6](Trulic.Verification.MutationPolicy.md#/functions/CombineSignals/verify/1/row/6)

<a id="/declarations/function/436c617373696679"></a>

### `pure Classify`(analysisRejected: `Boolean`, oracleEmpty: `Boolean`, folded: [RowSignal](Trulic.Verification.MutationPolicy.md#/declarations/union/526f775369676e616c)): [MutationOutcome](Trulic.Verification.MutationPolicy.md#/declarations/union/4d75746174696f6e4f7574636f6d65)

Classify a variant run. Analysis rejection is decided before any
compile or execution; an entitled oracle emptied by entanglement is a
finding of its own (the mirroring tautology made visible); otherwise
the folded row evidence decides. A variant whose site no oracle row
reaches executes nothing, folds the identity (Agrees), and is honestly
Indistinguishable.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (analysisRejected) {
        return MutationOutcome.Distinguished(DistinguishedBy.ByAnalysis)
    } else if (oracleEmpty) {
        return MutationOutcome.NoIndependentOracle
    }
    return match folded {
        Distinguishes(channel) => MutationOutcome.Distinguished(channel)
        NoEvidence => MutationOutcome.Unassessed
        Agrees => MutationOutcome.Indistinguishable
    }
}
```

</details>

**Verified behaviors:**

- **Variant classification** _[verified]_ — listed examples checked
  - <a id="/functions/Classify/verify/1/row/1"></a>`(analysisRejected: true, oracleEmpty: false, folded: RowSignal.Agrees)` == MutationOutcome.Distinguished(DistinguishedBy.ByAnalysis) _[verified]_ — returned a value
  - <a id="/functions/Classify/verify/1/row/2"></a>`(analysisRejected: true, oracleEmpty: true, folded: RowSignal.Agrees)` == MutationOutcome.Distinguished(DistinguishedBy.ByAnalysis) _[verified]_ — returned a value
  - <a id="/functions/Classify/verify/1/row/3"></a>`(analysisRejected: false, oracleEmpty: true, folded: RowSignal.Agrees)` == MutationOutcome.NoIndependentOracle _[verified]_ — returned a value
  - <a id="/functions/Classify/verify/1/row/4"></a>`(analysisRejected: false, oracleEmpty: false, folded: RowSignal.Distinguishes(DistinguishedBy.ByRowFailure))` == MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure) _[verified]_ — returned a value
  - <a id="/functions/Classify/verify/1/row/5"></a>`(analysisRejected: false, oracleEmpty: false, folded: RowSignal.Distinguishes(DistinguishedBy.ByDefect))` == MutationOutcome.Distinguished(DistinguishedBy.ByDefect) _[verified]_ — returned a value
  - <a id="/functions/Classify/verify/1/row/6"></a>`(analysisRejected: false, oracleEmpty: false, folded: RowSignal.NoEvidence)` == MutationOutcome.Unassessed _[verified]_ — returned a value
  - <a id="/functions/Classify/verify/1/row/7"></a>`(analysisRejected: false, oracleEmpty: false, folded: RowSignal.Agrees)` == MutationOutcome.Indistinguishable _[verified]_ — returned a value

**Evidence:** 7 outcomes · 7 by rows · CC 5

**Mutation:** 7 changes · 7 caught by examples

- `(analysisRejected: Boolean, oracleEmpty: Boolean) -> (oracleEmpty: Boolean, analysisRejected: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Classify` ["Variant classification", row 1](Trulic.Verification.MutationPolicy.md#/functions/Classify/verify/1/row/1), `Trulic.Verification.MutationPolicy.Classify` ["Variant classification", row 3](Trulic.Verification.MutationPolicy.md#/functions/Classify/verify/1/row/3)
- `if (analysisRejected) -> if (!analysisRejected)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Classify` ["Variant classification", row 1](Trulic.Verification.MutationPolicy.md#/functions/Classify/verify/1/row/1), `Trulic.Verification.MutationPolicy.Classify` ["Variant classification", row 2](Trulic.Verification.MutationPolicy.md#/functions/Classify/verify/1/row/2), `Trulic.Verification.MutationPolicy.Classify` ["Variant classification", row 3](Trulic.Verification.MutationPolicy.md#/functions/Classify/verify/1/row/3), `Trulic.Verification.MutationPolicy.Classify` ["Variant classification", row 4](Trulic.Verification.MutationPolicy.md#/functions/Classify/verify/1/row/4), `Trulic.Verification.MutationPolicy.Classify` ["Variant classification", row 5](Trulic.Verification.MutationPolicy.md#/functions/Classify/verify/1/row/5), `Trulic.Verification.MutationPolicy.Classify` ["Variant classification", row 6](Trulic.Verification.MutationPolicy.md#/functions/Classify/verify/1/row/6), `Trulic.Verification.MutationPolicy.Classify` ["Variant classification", row 7](Trulic.Verification.MutationPolicy.md#/functions/Classify/verify/1/row/7)
- `DistinguishedBy.ByAnalysis -> DistinguishedBy.ByProof` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Classify` ["Variant classification", row 1](Trulic.Verification.MutationPolicy.md#/functions/Classify/verify/1/row/1), `Trulic.Verification.MutationPolicy.Classify` ["Variant classification", row 2](Trulic.Verification.MutationPolicy.md#/functions/Classify/verify/1/row/2)
- `if (oracleEmpty) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Classify` ["Variant classification", row 3](Trulic.Verification.MutationPolicy.md#/functions/Classify/verify/1/row/3)
- `MutationOutcome.NoIndependentOracle -> MutationOutcome.Unassessed` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Classify` ["Variant classification", row 3](Trulic.Verification.MutationPolicy.md#/functions/Classify/verify/1/row/3)
- `MutationOutcome.Unassessed -> MutationOutcome.Indistinguishable` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Classify` ["Variant classification", row 6](Trulic.Verification.MutationPolicy.md#/functions/Classify/verify/1/row/6)
- `MutationOutcome.Indistinguishable -> MutationOutcome.NoIndependentOracle` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Classify` ["Variant classification", row 7](Trulic.Verification.MutationPolicy.md#/functions/Classify/verify/1/row/7)

<a id="/declarations/function/50726f6f66466c697044697374696e67756973686573"></a>

### `pure ProofFlipDistinguishes`(variantOutcome: [RowState](Trulic.Verification.MutationPolicy.md#/declarations/union/526f775374617465)): `Boolean`

Only a counterexample can distinguish a variant by a landing or a claim.
A refusal or a timeout leaves the other oracles to judge the variant.

**Rule:** cases of `variantOutcome`

| case | result | shown by |
|---|---|---|
| `Failed` | `true` | ["Proof flip per variant outcome", row 2](Trulic.Verification.MutationPolicy.md#/functions/ProofFlipDistinguishes/verify/1/row/2) |
| `_` | `false` | ["Proof flip per variant outcome", row 1](Trulic.Verification.MutationPolicy.md#/functions/ProofFlipDistinguishes/verify/1/row/1), ["Proof flip per variant outcome", row 3](Trulic.Verification.MutationPolicy.md#/functions/ProofFlipDistinguishes/verify/1/row/3), ["Proof flip per variant outcome", row 4](Trulic.Verification.MutationPolicy.md#/functions/ProofFlipDistinguishes/verify/1/row/4) |

**Verified behaviors:**

- **Proof flip per variant outcome** _[verified]_ — listed examples checked
  - <a id="/functions/ProofFlipDistinguishes/verify/1/row/1"></a>`RowState.Verified` == false _[verified]_ — returned `false`
  - <a id="/functions/ProofFlipDistinguishes/verify/1/row/2"></a>`RowState.Failed` == true _[verified]_ — returned `true`
  - <a id="/functions/ProofFlipDistinguishes/verify/1/row/3"></a>`RowState.Refused` == false _[verified]_ — returned `false`
  - <a id="/functions/ProofFlipDistinguishes/verify/1/row/4"></a>`RowState.Unverified` == false _[verified]_ — returned `false`

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 changes · 2 caught by examples

- `true -> false` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ProofFlipDistinguishes` ["Proof flip per variant outcome", row 2](Trulic.Verification.MutationPolicy.md#/functions/ProofFlipDistinguishes/verify/1/row/2)
- `false -> true` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ProofFlipDistinguishes` ["Proof flip per variant outcome", row 1](Trulic.Verification.MutationPolicy.md#/functions/ProofFlipDistinguishes/verify/1/row/1), `Trulic.Verification.MutationPolicy.ProofFlipDistinguishes` ["Proof flip per variant outcome", row 3](Trulic.Verification.MutationPolicy.md#/functions/ProofFlipDistinguishes/verify/1/row/3), `Trulic.Verification.MutationPolicy.ProofFlipDistinguishes` ["Proof flip per variant outcome", row 4](Trulic.Verification.MutationPolicy.md#/functions/ProofFlipDistinguishes/verify/1/row/4)

<a id="/declarations/function/4170706c7950726f6f6654696572"></a>

### `pure ApplyProofTier`(rowOutcome: [MutationOutcome](Trulic.Verification.MutationPolicy.md#/declarations/union/4d75746174696f6e4f7574636f6d65), proofDistinguishes: `Boolean`): [MutationOutcome](Trulic.Verification.MutationPolicy.md#/declarations/union/4d75746174696f6e4f7574636f6d65)

Fold the opt-in forall tier into a row-based outcome. Its evidence
can only upgrade an Indistinguishable variant — every other outcome is
already decided by a stronger channel, or by the absence of any
entitled channel.

**Rule:** cases of `rowOutcome`

| case | result | shown by |
|---|---|---|
| `Indistinguishable` | `proofDistinguishes ? MutationOutcome.Distinguished(DistinguishedBy.ByProof) : MutationOutcome.Indistinguishable` | ["Proof tier application", row 1](Trulic.Verification.MutationPolicy.md#/functions/ApplyProofTier/verify/1/row/1), ["Proof tier application", row 2](Trulic.Verification.MutationPolicy.md#/functions/ApplyProofTier/verify/1/row/2) |
| `_` | `rowOutcome` | ["Proof tier application", row 3](Trulic.Verification.MutationPolicy.md#/functions/ApplyProofTier/verify/1/row/3), ["Proof tier application", row 4](Trulic.Verification.MutationPolicy.md#/functions/ApplyProofTier/verify/1/row/4), ["Proof tier application", row 5](Trulic.Verification.MutationPolicy.md#/functions/ApplyProofTier/verify/1/row/5) |

**Verified behaviors:**

- **Proof tier application** _[verified]_ — listed examples checked
  - <a id="/functions/ApplyProofTier/verify/1/row/1"></a>`(MutationOutcome.Indistinguishable, true)` == MutationOutcome.Distinguished(DistinguishedBy.ByProof) _[verified]_ — returned a value
  - <a id="/functions/ApplyProofTier/verify/1/row/2"></a>`(MutationOutcome.Indistinguishable, false)` == MutationOutcome.Indistinguishable _[verified]_ — returned a value
  - <a id="/functions/ApplyProofTier/verify/1/row/3"></a>`(MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure), true)` == MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure) _[verified]_ — returned a value
  - <a id="/functions/ApplyProofTier/verify/1/row/4"></a>`(MutationOutcome.NoIndependentOracle, true)` == MutationOutcome.NoIndependentOracle _[verified]_ — returned a value
  - <a id="/functions/ApplyProofTier/verify/1/row/5"></a>`(MutationOutcome.Unassessed, true)` == MutationOutcome.Unassessed _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 3 changes · 3 caught by examples

- `proofDistinguishes ? … -> !proofDistinguishes ? …` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ApplyProofTier` ["Proof tier application", row 1](Trulic.Verification.MutationPolicy.md#/functions/ApplyProofTier/verify/1/row/1), `Trulic.Verification.MutationPolicy.ApplyProofTier` ["Proof tier application", row 2](Trulic.Verification.MutationPolicy.md#/functions/ApplyProofTier/verify/1/row/2)
- `DistinguishedBy.ByProof -> DistinguishedBy.ByRowFailure` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ApplyProofTier` ["Proof tier application", row 1](Trulic.Verification.MutationPolicy.md#/functions/ApplyProofTier/verify/1/row/1)
- `MutationOutcome.Indistinguishable -> MutationOutcome.NoIndependentOracle` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ApplyProofTier` ["Proof tier application", row 2](Trulic.Verification.MutationPolicy.md#/functions/ApplyProofTier/verify/1/row/2)

<a id="/declarations/function/47756964616e6365466f72436f6d70617269736f6e"></a>

### `pure GuidanceForComparison`(evidence: [ComparisonEvidence](Trulic.Verification.MutationPolicy.md#/declarations/union/436f6d70617269736f6e45766964656e6365), variant: [ObservedOutcome](Trulic.Verification.MutationPolicy.md#/declarations/union/4f627365727665644f7574636f6d65), rowPresent: `Boolean`): [SurvivorGuidance](Trulic.Verification.MutationPolicy.md#/declarations/union/5375727669766f7247756964616e6365)

Select guidance from typed evidence, never from diagnostic prose.

**Rule:** cases of `evidence`

| case | result | shown by |
|---|---|---|
| `DistinguishedAtInput` | `!rowPresent ? SurvivorGuidance.OfferRowNeutral : match variant { Returned => SurvivorGuidance.OfferRowWithDirection, Rejected => SurvivorGuidance.OfferRowWithDirection, _ => SurvivorGuidance.OfferRowNeutral }` | ["Comparison guidance", row 1](Trulic.Verification.MutationPolicy.md#/functions/GuidanceForComparison/verify/1/row/1), ["Comparison guidance", row 2](Trulic.Verification.MutationPolicy.md#/functions/GuidanceForComparison/verify/1/row/2), ["Comparison guidance", row 3](Trulic.Verification.MutationPolicy.md#/functions/GuidanceForComparison/verify/1/row/3), ["Comparison guidance", row 4](Trulic.Verification.MutationPolicy.md#/functions/GuidanceForComparison/verify/1/row/4) |
| `NoDifferenceFound` | `SurvivorGuidance.AdviseDeletion` | ["Comparison guidance", row 5](Trulic.Verification.MutationPolicy.md#/functions/GuidanceForComparison/verify/1/row/5) |
| `Inconclusive` | `SurvivorGuidance.ExplainInconclusive` | ["Comparison guidance", row 6](Trulic.Verification.MutationPolicy.md#/functions/GuidanceForComparison/verify/1/row/6) |
| `OperationalLoss` | `SurvivorGuidance.ExplainOperationalLoss` | ["Comparison guidance", row 7](Trulic.Verification.MutationPolicy.md#/functions/GuidanceForComparison/verify/1/row/7) |

**Verified behaviors:**

- **Comparison guidance** _[verified]_ — listed examples checked
  - <a id="/functions/GuidanceForComparison/verify/1/row/1"></a>`(evidence: ComparisonEvidence.DistinguishedAtInput, variant: ObservedOutcome.Returned, rowPresent: true)` == SurvivorGuidance.OfferRowWithDirection _[verified]_ — returned a value
  - <a id="/functions/GuidanceForComparison/verify/1/row/2"></a>`(evidence: ComparisonEvidence.DistinguishedAtInput, variant: ObservedOutcome.Rejected, rowPresent: true)` == SurvivorGuidance.OfferRowWithDirection _[verified]_ — returned a value
  - <a id="/functions/GuidanceForComparison/verify/1/row/3"></a>`(evidence: ComparisonEvidence.DistinguishedAtInput, variant: ObservedOutcome.Faulted, rowPresent: true)` == SurvivorGuidance.OfferRowNeutral _[verified]_ — returned a value
  - <a id="/functions/GuidanceForComparison/verify/1/row/4"></a>`(evidence: ComparisonEvidence.DistinguishedAtInput, variant: ObservedOutcome.Unknown, rowPresent: false)` == SurvivorGuidance.OfferRowNeutral _[verified]_ — returned a value
  - <a id="/functions/GuidanceForComparison/verify/1/row/5"></a>`(evidence: ComparisonEvidence.NoDifferenceFound, variant: ObservedOutcome.Rejected, rowPresent: true)` == SurvivorGuidance.AdviseDeletion _[verified]_ — returned a value
  - <a id="/functions/GuidanceForComparison/verify/1/row/6"></a>`(evidence: ComparisonEvidence.Inconclusive, variant: ObservedOutcome.Returned, rowPresent: false)` == SurvivorGuidance.ExplainInconclusive _[verified]_ — returned a value
  - <a id="/functions/GuidanceForComparison/verify/1/row/7"></a>`(evidence: ComparisonEvidence.OperationalLoss, variant: ObservedOutcome.Unknown, rowPresent: false)` == SurvivorGuidance.ExplainOperationalLoss _[verified]_ — returned a value

**Evidence:** 9 outcomes · 9 by rows · CC 7

**Mutation:** 8 changes · 8 caught by examples

- `!rowPresent -> rowPresent` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.GuidanceForComparison` ["Comparison guidance", row 1](Trulic.Verification.MutationPolicy.md#/functions/GuidanceForComparison/verify/1/row/1), `Trulic.Verification.MutationPolicy.GuidanceForComparison` ["Comparison guidance", row 2](Trulic.Verification.MutationPolicy.md#/functions/GuidanceForComparison/verify/1/row/2)
- `SurvivorGuidance.OfferRowNeutral -> SurvivorGuidance.AdviseDeletion` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.GuidanceForComparison` ["Comparison guidance", row 4](Trulic.Verification.MutationPolicy.md#/functions/GuidanceForComparison/verify/1/row/4)
- `SurvivorGuidance.OfferRowWithDirection -> SurvivorGuidance.OfferRowNeutral` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.GuidanceForComparison` ["Comparison guidance", row 1](Trulic.Verification.MutationPolicy.md#/functions/GuidanceForComparison/verify/1/row/1)
- `SurvivorGuidance.OfferRowWithDirection -> SurvivorGuidance.OfferRowNeutral` (occurrence 2) caught by `Trulic.Verification.MutationPolicy.GuidanceForComparison` ["Comparison guidance", row 2](Trulic.Verification.MutationPolicy.md#/functions/GuidanceForComparison/verify/1/row/2)
- `SurvivorGuidance.OfferRowNeutral -> SurvivorGuidance.AdviseDeletion` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.GuidanceForComparison` ["Comparison guidance", row 3](Trulic.Verification.MutationPolicy.md#/functions/GuidanceForComparison/verify/1/row/3)
- `SurvivorGuidance.AdviseDeletion -> SurvivorGuidance.ExplainInconclusive` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.GuidanceForComparison` ["Comparison guidance", row 5](Trulic.Verification.MutationPolicy.md#/functions/GuidanceForComparison/verify/1/row/5)
- `SurvivorGuidance.ExplainInconclusive -> SurvivorGuidance.ExplainOperationalLoss` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.GuidanceForComparison` ["Comparison guidance", row 6](Trulic.Verification.MutationPolicy.md#/functions/GuidanceForComparison/verify/1/row/6)
- `SurvivorGuidance.ExplainOperationalLoss -> SurvivorGuidance.OfferRowWithDirection` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.GuidanceForComparison` ["Comparison guidance", row 7](Trulic.Verification.MutationPolicy.md#/functions/GuidanceForComparison/verify/1/row/7)

<a id="/declarations/function/4170706c794571756976616c656e6365"></a>

### `pure ApplyEquivalence`(rowOutcome: [MutationOutcome](Trulic.Verification.MutationPolicy.md#/declarations/union/4d75746174696f6e4f7574636f6d65), verdict: [EquivalenceVerdict](Trulic.Verification.MutationPolicy.md#/declarations/union/4571756976616c656e636556657264696374)): [MutationOutcome](Trulic.Verification.MutationPolicy.md#/declarations/union/4d75746174696f6e4f7574636f6d65)

Fold proof or exhaustive evidence into an outcome. Only an
Indistinguishable candidate is submitted; disproof and refusal leave it.

**Rule:** cases of `rowOutcome`

| case | result | shown by |
|---|---|---|
| `Indistinguishable` | `match verdict { Proved => MutationOutcome.Equivalent(EquivalenceEvidence.Proved), EquivalentByExhaustion => MutationOutcome.Equivalent(EquivalenceEvidence.Exhaustive), _ => MutationOutcome.Indistinguishable }` | ["Equivalence application", row 1](Trulic.Verification.MutationPolicy.md#/functions/ApplyEquivalence/verify/1/row/1), ["Equivalence application", row 2](Trulic.Verification.MutationPolicy.md#/functions/ApplyEquivalence/verify/1/row/2), ["Equivalence application", row 3](Trulic.Verification.MutationPolicy.md#/functions/ApplyEquivalence/verify/1/row/3), ["Equivalence application", row 4](Trulic.Verification.MutationPolicy.md#/functions/ApplyEquivalence/verify/1/row/4) |
| `_` | `rowOutcome` | ["Equivalence application", row 5](Trulic.Verification.MutationPolicy.md#/functions/ApplyEquivalence/verify/1/row/5), ["Equivalence application", row 6](Trulic.Verification.MutationPolicy.md#/functions/ApplyEquivalence/verify/1/row/6) |

**Verified behaviors:**

- **Equivalence application** _[verified]_ — listed examples checked
  - <a id="/functions/ApplyEquivalence/verify/1/row/1"></a>`(MutationOutcome.Indistinguishable, EquivalenceVerdict.Proved)` == MutationOutcome.Equivalent(EquivalenceEvidence.Proved) _[verified]_ — returned a value
  - <a id="/functions/ApplyEquivalence/verify/1/row/2"></a>`(MutationOutcome.Indistinguishable, EquivalenceVerdict.EquivalentByExhaustion)` == MutationOutcome.Equivalent(EquivalenceEvidence.Exhaustive) _[verified]_ — returned a value
  - <a id="/functions/ApplyEquivalence/verify/1/row/3"></a>`(MutationOutcome.Indistinguishable, EquivalenceVerdict.Disproved)` == MutationOutcome.Indistinguishable _[verified]_ — returned a value
  - <a id="/functions/ApplyEquivalence/verify/1/row/4"></a>`(MutationOutcome.Indistinguishable, EquivalenceVerdict.RefusedCheck)` == MutationOutcome.Indistinguishable _[verified]_ — returned a value
  - <a id="/functions/ApplyEquivalence/verify/1/row/5"></a>`(MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure), EquivalenceVerdict.Proved)` == MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure) _[verified]_ — returned a value
  - <a id="/functions/ApplyEquivalence/verify/1/row/6"></a>`(MutationOutcome.NoIndependentOracle, EquivalenceVerdict.Proved)` == MutationOutcome.NoIndependentOracle _[verified]_ — returned a value

**Evidence:** 5 outcomes · 5 by rows · CC 4

**Mutation:** 3 changes · 3 caught by examples

- `EquivalenceEvidence.Proved -> EquivalenceEvidence.Exhaustive` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ApplyEquivalence` ["Equivalence application", row 1](Trulic.Verification.MutationPolicy.md#/functions/ApplyEquivalence/verify/1/row/1)
- `EquivalenceEvidence.Exhaustive -> EquivalenceEvidence.Proved` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ApplyEquivalence` ["Equivalence application", row 2](Trulic.Verification.MutationPolicy.md#/functions/ApplyEquivalence/verify/1/row/2)
- `MutationOutcome.Indistinguishable -> MutationOutcome.NoIndependentOracle` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ApplyEquivalence` ["Equivalence application", row 3](Trulic.Verification.MutationPolicy.md#/functions/ApplyEquivalence/verify/1/row/3), `Trulic.Verification.MutationPolicy.ApplyEquivalence` ["Equivalence application", row 4](Trulic.Verification.MutationPolicy.md#/functions/ApplyEquivalence/verify/1/row/4)

<a id="/declarations/function/4368616e6e656c436f756e7473496e44656e6f6d696e61746f72"></a>

### `pure ChannelCountsInDenominator`(channel: [DistinguishedBy](Trulic.Verification.MutationPolicy.md#/declarations/union/44697374696e677569736865644279)): `Boolean`

Whether a distinguishing channel enters the distinguishing-power
denominator: analysis rejection is evidence about the type system, not
the rows, so it is reported separately and excluded (ADR-0019).

**Rule:** cases of `channel`

| case | result | shown by |
|---|---|---|
| `ByAnalysis` | `false` | ["Channel denominator membership", row 4](Trulic.Verification.MutationPolicy.md#/functions/ChannelCountsInDenominator/verify/1/row/4), ["Denominator membership", row 4](Trulic.Verification.MutationPolicy.md#/functions/CountsInDenominator/verify/1/row/4) |
| `_` | `true` | ["Channel denominator membership", row 1](Trulic.Verification.MutationPolicy.md#/functions/ChannelCountsInDenominator/verify/1/row/1), ["Channel denominator membership", row 2](Trulic.Verification.MutationPolicy.md#/functions/ChannelCountsInDenominator/verify/1/row/2), ["Channel denominator membership", row 3](Trulic.Verification.MutationPolicy.md#/functions/ChannelCountsInDenominator/verify/1/row/3), ["Denominator membership", row 1](Trulic.Verification.MutationPolicy.md#/functions/CountsInDenominator/verify/1/row/1), ["Denominator membership", row 2](Trulic.Verification.MutationPolicy.md#/functions/CountsInDenominator/verify/1/row/2), ["Denominator membership", row 3](Trulic.Verification.MutationPolicy.md#/functions/CountsInDenominator/verify/1/row/3) |

**Called by Trulic functions:** [Trulic.Verification.MutationPolicy.CountsInDenominator](Trulic.Verification.MutationPolicy.md#/declarations/function/436f756e7473496e44656e6f6d696e61746f72)

**Verified behaviors:**

- **Channel denominator membership** _[verified]_ — listed examples checked
  - <a id="/functions/ChannelCountsInDenominator/verify/1/row/1"></a>`DistinguishedBy.ByRowFailure` == true _[verified]_ — returned `true`
  - <a id="/functions/ChannelCountsInDenominator/verify/1/row/2"></a>`DistinguishedBy.ByDefect` == true _[verified]_ — returned `true`
  - <a id="/functions/ChannelCountsInDenominator/verify/1/row/3"></a>`DistinguishedBy.ByProof` == true _[verified]_ — returned `true`
  - <a id="/functions/ChannelCountsInDenominator/verify/1/row/4"></a>`DistinguishedBy.ByAnalysis` == false _[verified]_ — returned `false`

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 changes · 2 caught by examples

- `false -> true` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ChannelCountsInDenominator` ["Channel denominator membership", row 4](Trulic.Verification.MutationPolicy.md#/functions/ChannelCountsInDenominator/verify/1/row/4), `Trulic.Verification.MutationPolicy.CountsInDenominator` ["Denominator membership", row 4](Trulic.Verification.MutationPolicy.md#/functions/CountsInDenominator/verify/1/row/4)
- `true -> false` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ChannelCountsInDenominator` ["Channel denominator membership", row 1](Trulic.Verification.MutationPolicy.md#/functions/ChannelCountsInDenominator/verify/1/row/1), `Trulic.Verification.MutationPolicy.ChannelCountsInDenominator` ["Channel denominator membership", row 2](Trulic.Verification.MutationPolicy.md#/functions/ChannelCountsInDenominator/verify/1/row/2), `Trulic.Verification.MutationPolicy.ChannelCountsInDenominator` ["Channel denominator membership", row 3](Trulic.Verification.MutationPolicy.md#/functions/ChannelCountsInDenominator/verify/1/row/3), `Trulic.Verification.MutationPolicy.CountsInDenominator` ["Denominator membership", row 1](Trulic.Verification.MutationPolicy.md#/functions/CountsInDenominator/verify/1/row/1), `Trulic.Verification.MutationPolicy.CountsInDenominator` ["Denominator membership", row 2](Trulic.Verification.MutationPolicy.md#/functions/CountsInDenominator/verify/1/row/2), `Trulic.Verification.MutationPolicy.CountsInDenominator` ["Denominator membership", row 3](Trulic.Verification.MutationPolicy.md#/functions/CountsInDenominator/verify/1/row/3)

<a id="/declarations/function/4d75746174654d6561737572656d656e744c6f7373"></a>

### `pure MutateMeasurementLoss`(unassessed: `Integer`, noIndependentOracle: `Integer`, denominator: `Integer`, derived: `Integer`): [MutationLoss](Trulic.Verification.MutationPolicy.md#/declarations/union/4d75746174696f6e4c6f7373)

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

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (derived == 0) {
        return MutationLoss.NothingDerived
    } else if (unassessed > 0) {
        return MutationLoss.VariantsLost
    } else if (noIndependentOracle > 0 && denominator == 0) {
        return MutationLoss.NothingAssessed
    }
    return MutationLoss.NoLoss
}
```

</details>

**Verified behaviors:**

- **Measurement loss** _[verified]_ — listed examples checked
  - <a id="/functions/MutateMeasurementLoss/verify/1/row/1"></a>`(unassessed: 0, noIndependentOracle: 0, denominator: 0, derived: 0)` == MutationLoss.NothingDerived _[verified]_ — returned a value
  - <a id="/functions/MutateMeasurementLoss/verify/1/row/2"></a>`(unassessed: 0, noIndependentOracle: 0, denominator: 1, derived: 1)` == MutationLoss.NoLoss _[verified]_ — returned a value
  - <a id="/functions/MutateMeasurementLoss/verify/1/row/3"></a>`(unassessed: 1, noIndependentOracle: 0, denominator: 0, derived: 1)` == MutationLoss.VariantsLost _[verified]_ — returned a value
  - <a id="/functions/MutateMeasurementLoss/verify/1/row/4"></a>`(unassessed: 0, noIndependentOracle: 1, denominator: 0, derived: 1)` == MutationLoss.NothingAssessed _[verified]_ — returned a value
  - <a id="/functions/MutateMeasurementLoss/verify/1/row/5"></a>`(unassessed: 0, noIndependentOracle: 1, denominator: 1, derived: 2)` == MutationLoss.NoLoss _[verified]_ — returned a value
  - <a id="/functions/MutateMeasurementLoss/verify/1/row/6"></a>`(unassessed: 1, noIndependentOracle: 1, denominator: 0, derived: 2)` == MutationLoss.VariantsLost _[verified]_ — returned a value
  - <a id="/functions/MutateMeasurementLoss/verify/1/row/7"></a>`(unassessed: 0, noIndependentOracle: 0, denominator: 0, derived: 1)` == MutationLoss.NoLoss _[verified]_ — returned a value

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/4d75746174654d6561737572656d656e744c6f7373/questions/2EF041F5C3F1F02201277F92B49302130087C622A8A6C7067DD5C6E3E0329D0D"></a>**What should MutateMeasurementLoss do when derived is 1?**
  `MutateMeasurementLoss(1, 1, 0, 1)` returned `MutationLoss.VariantsLost`. Based on ["Measurement loss", row 6](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/6).
- <a id="/declarations/function/4d75746174654d6561737572656d656e744c6f7373/questions/EC123542B9ABC61B816A61A755C89068202833497FD0870E3A9DD5BA59B65164"></a>**Should MutateMeasurementLoss return a value when derived is -1?**
  `MutateMeasurementLoss(1, 1, 0, -1)` returned `MutationLoss.VariantsLost`. Based on ["Measurement loss", row 6](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/6).
- <a id="/declarations/function/4d75746174654d6561737572656d656e744c6f7373/questions/E82DF5BCB3E7797D5119FE3E168DCC22462CB975E5F1E665E61EA71686E477C5"></a>**What should MutateMeasurementLoss do when derived is 0?**
  `MutateMeasurementLoss(1, 1, 0, 0)` returned `MutationLoss.NothingDerived`. Based on ["Measurement loss", row 6](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/6).
- <a id="/declarations/function/4d75746174654d6561737572656d656e744c6f7373/questions/8FD2E00E62FD69F03307D1DB74DE258F0D350B2B5AB0FC5FBB34C187FCE643BA"></a>**Should MutateMeasurementLoss return a value when derived is -1?**
  `MutateMeasurementLoss(0, 1, 0, -1)` returned `MutationLoss.NothingAssessed`. Based on ["Measurement loss", row 4](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/4).
- <a id="/declarations/function/4d75746174654d6561737572656d656e744c6f7373/questions/C6386B218F92E6329F795A3C51D7FA2080AEB5BD8CFCD2769158FD5561A62DA1"></a>**What should MutateMeasurementLoss do when derived is 0?**
  `MutateMeasurementLoss(0, 1, 0, 0)` returned `MutationLoss.NothingDerived`. Based on ["Measurement loss", row 4](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/4).

**Evidence:** 10 outcomes · 10 by rows · CC 5

**Mutation:** 13 changes · 13 caught by examples

- `(unassessed: Integer, noIndependentOracle: Integer) -> (noIndependentOracle: Integer, unassessed: Integer)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 3](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/3), `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 4](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/4), `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 5](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/5)
- `(noIndependentOracle: Integer, denominator: Integer) -> (denominator: Integer, noIndependentOracle: Integer)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 2](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/2), `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 4](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/4)
- `(denominator: Integer, derived: Integer) -> (derived: Integer, denominator: Integer)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 3](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/3), `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 4](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/4), `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 6](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/6), `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 7](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/7)
- `== -> !=` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 1](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/1), `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 2](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/2), `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 3](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/3), `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 4](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/4), `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 5](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/5), `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 6](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/6), `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 7](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/7)
- `MutationLoss.NothingDerived -> MutationLoss.NoLoss` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 1](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/1)
- `> -> >=` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 2](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/2), `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 4](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/4), `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 5](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/5), `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 7](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/7)
- `MutationLoss.VariantsLost -> MutationLoss.NothingAssessed` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 3](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/3), `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 6](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/6)
- `if (noIndependentOracle > 0 && denominator == 0) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 4](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/4)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 5](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/5), `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 7](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/7)
- `> -> >=` (occurrence 2) caught by `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 7](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/7)
- `== -> !=` (occurrence 2) caught by `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 4](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/4), `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 5](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/5)
- `MutationLoss.NothingAssessed -> MutationLoss.NothingDerived` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 4](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/4)
- `MutationLoss.NoLoss -> MutationLoss.VariantsLost` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 2](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/2), `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 5](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/5), `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` ["Measurement loss", row 7](Trulic.Verification.MutationPolicy.md#/functions/MutateMeasurementLoss/verify/1/row/7)

<a id="/declarations/function/5375726661636573436f6e7472616374446961676e6f73746963"></a>

### `pure SurfacesContractDiagnostic`(outcome: [MutationOutcome](Trulic.Verification.MutationPolicy.md#/declarations/union/4d75746174696f6e4f7574636f6d65), isLibraryInternalExtern: `Boolean`): `Boolean`

Whether an assessed variant surfaces the per-declaration contract
diagnostic (TRULIC3017): only an indistinguishable variant, the
under-constraint finding, and not on a library-internal extern (a bare
`extern`, exempt from the exported surface's obligations). A private
function's survivors surface: its callers' rows are its oracle (#1278).
Distinguished variants are the oracle working; no-oracle, unassessed,
and proved-equivalent variants carry no under-constraint claim.

**Rule:** cases of `outcome`

| case | result | shown by |
|---|---|---|
| `Indistinguishable` | `!isLibraryInternalExtern` | ["Contract diagnostic surface", row 1](Trulic.Verification.MutationPolicy.md#/functions/SurfacesContractDiagnostic/verify/1/row/1), ["Contract diagnostic surface", row 2](Trulic.Verification.MutationPolicy.md#/functions/SurfacesContractDiagnostic/verify/1/row/2) |
| `_` | `false` | ["Contract diagnostic surface", row 3](Trulic.Verification.MutationPolicy.md#/functions/SurfacesContractDiagnostic/verify/1/row/3), ["Contract diagnostic surface", row 4](Trulic.Verification.MutationPolicy.md#/functions/SurfacesContractDiagnostic/verify/1/row/4), ["Contract diagnostic surface", row 5](Trulic.Verification.MutationPolicy.md#/functions/SurfacesContractDiagnostic/verify/1/row/5), ["Contract diagnostic surface", row 6](Trulic.Verification.MutationPolicy.md#/functions/SurfacesContractDiagnostic/verify/1/row/6), ["Contract diagnostic surface", row 7](Trulic.Verification.MutationPolicy.md#/functions/SurfacesContractDiagnostic/verify/1/row/7) |

**Verified behaviors:**

- **Contract diagnostic surface** _[verified]_ — listed examples checked
  - <a id="/functions/SurfacesContractDiagnostic/verify/1/row/1"></a>`(MutationOutcome.Indistinguishable, false)` == true _[verified]_ — returned a value
  - <a id="/functions/SurfacesContractDiagnostic/verify/1/row/2"></a>`(MutationOutcome.Indistinguishable, true)` == false _[verified]_ — returned `false`
  - <a id="/functions/SurfacesContractDiagnostic/verify/1/row/3"></a>`(MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure), false)` == false _[verified]_ — returned `false`
  - <a id="/functions/SurfacesContractDiagnostic/verify/1/row/4"></a>`(MutationOutcome.Distinguished(DistinguishedBy.ByAnalysis), false)` == false _[verified]_ — returned `false`
  - <a id="/functions/SurfacesContractDiagnostic/verify/1/row/5"></a>`(MutationOutcome.NoIndependentOracle, false)` == false _[verified]_ — returned `false`
  - <a id="/functions/SurfacesContractDiagnostic/verify/1/row/6"></a>`(MutationOutcome.Unassessed, false)` == false _[verified]_ — returned `false`
  - <a id="/functions/SurfacesContractDiagnostic/verify/1/row/7"></a>`(MutationOutcome.Equivalent(EquivalenceEvidence.Proved), false)` == false _[verified]_ — returned `false`

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 changes · 2 caught by examples

- `!isLibraryInternalExtern -> isLibraryInternalExtern` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.SurfacesContractDiagnostic` ["Contract diagnostic surface", row 1](Trulic.Verification.MutationPolicy.md#/functions/SurfacesContractDiagnostic/verify/1/row/1), `Trulic.Verification.MutationPolicy.SurfacesContractDiagnostic` ["Contract diagnostic surface", row 2](Trulic.Verification.MutationPolicy.md#/functions/SurfacesContractDiagnostic/verify/1/row/2)
- `false -> true` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.SurfacesContractDiagnostic` ["Contract diagnostic surface", row 3](Trulic.Verification.MutationPolicy.md#/functions/SurfacesContractDiagnostic/verify/1/row/3), `Trulic.Verification.MutationPolicy.SurfacesContractDiagnostic` ["Contract diagnostic surface", row 4](Trulic.Verification.MutationPolicy.md#/functions/SurfacesContractDiagnostic/verify/1/row/4), `Trulic.Verification.MutationPolicy.SurfacesContractDiagnostic` ["Contract diagnostic surface", row 5](Trulic.Verification.MutationPolicy.md#/functions/SurfacesContractDiagnostic/verify/1/row/5), `Trulic.Verification.MutationPolicy.SurfacesContractDiagnostic` ["Contract diagnostic surface", row 6](Trulic.Verification.MutationPolicy.md#/functions/SurfacesContractDiagnostic/verify/1/row/6), `Trulic.Verification.MutationPolicy.SurfacesContractDiagnostic` ["Contract diagnostic surface", row 7](Trulic.Verification.MutationPolicy.md#/functions/SurfacesContractDiagnostic/verify/1/row/7)

<a id="/declarations/function/436f756e7473496e44656e6f6d696e61746f72"></a>

### `pure CountsInDenominator`(outcome: [MutationOutcome](Trulic.Verification.MutationPolicy.md#/declarations/union/4d75746174696f6e4f7574636f6d65)): `Boolean`

Whether an outcome enters the distinguishing-power denominator.
Analysis-rejected variants are evidence about the type system, not the
rows; equivalent variants carry proof or exhaustive evidence; a variant
with no independent oracle, or one lost to infrastructure, asserts
nothing either way.

**Rule:** cases of `outcome`

| case | result | shown by |
|---|---|---|
| `Distinguished(channel)` | `ChannelCountsInDenominator(channel)` | ["Denominator membership", row 1](Trulic.Verification.MutationPolicy.md#/functions/CountsInDenominator/verify/1/row/1), ["Denominator membership", row 2](Trulic.Verification.MutationPolicy.md#/functions/CountsInDenominator/verify/1/row/2), ["Denominator membership", row 3](Trulic.Verification.MutationPolicy.md#/functions/CountsInDenominator/verify/1/row/3), ["Denominator membership", row 4](Trulic.Verification.MutationPolicy.md#/functions/CountsInDenominator/verify/1/row/4) |
| `Indistinguishable` | `true` | ["Denominator membership", row 5](Trulic.Verification.MutationPolicy.md#/functions/CountsInDenominator/verify/1/row/5) |
| `_` | `false` | ["Denominator membership", row 6](Trulic.Verification.MutationPolicy.md#/functions/CountsInDenominator/verify/1/row/6), ["Denominator membership", row 7](Trulic.Verification.MutationPolicy.md#/functions/CountsInDenominator/verify/1/row/7), ["Denominator membership", row 8](Trulic.Verification.MutationPolicy.md#/functions/CountsInDenominator/verify/1/row/8) |

**Calls:** [Trulic.Verification.MutationPolicy.ChannelCountsInDenominator](Trulic.Verification.MutationPolicy.md#/declarations/function/4368616e6e656c436f756e7473496e44656e6f6d696e61746f72)

**Verified behaviors:**

- **Denominator membership** _[verified]_ — listed examples checked
  - <a id="/functions/CountsInDenominator/verify/1/row/1"></a>`MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure)` == true _[verified]_ — returned `true`
  - <a id="/functions/CountsInDenominator/verify/1/row/2"></a>`MutationOutcome.Distinguished(DistinguishedBy.ByDefect)` == true _[verified]_ — returned `true`
  - <a id="/functions/CountsInDenominator/verify/1/row/3"></a>`MutationOutcome.Distinguished(DistinguishedBy.ByProof)` == true _[verified]_ — returned `true`
  - <a id="/functions/CountsInDenominator/verify/1/row/4"></a>`MutationOutcome.Distinguished(DistinguishedBy.ByAnalysis)` == false _[verified]_ — returned `false`
  - <a id="/functions/CountsInDenominator/verify/1/row/5"></a>`MutationOutcome.Indistinguishable` == true _[verified]_ — returned `true`
  - <a id="/functions/CountsInDenominator/verify/1/row/6"></a>`MutationOutcome.NoIndependentOracle` == false _[verified]_ — returned `false`
  - <a id="/functions/CountsInDenominator/verify/1/row/7"></a>`MutationOutcome.Unassessed` == false _[verified]_ — returned `false`
  - <a id="/functions/CountsInDenominator/verify/1/row/8"></a>`MutationOutcome.Equivalent(EquivalenceEvidence.Proved)` == false _[verified]_ — returned `false`

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 2 changes · 2 caught by examples

- `true -> false` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.CountsInDenominator` ["Denominator membership", row 5](Trulic.Verification.MutationPolicy.md#/functions/CountsInDenominator/verify/1/row/5)
- `false -> true` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.CountsInDenominator` ["Denominator membership", row 6](Trulic.Verification.MutationPolicy.md#/functions/CountsInDenominator/verify/1/row/6), `Trulic.Verification.MutationPolicy.CountsInDenominator` ["Denominator membership", row 7](Trulic.Verification.MutationPolicy.md#/functions/CountsInDenominator/verify/1/row/7), `Trulic.Verification.MutationPolicy.CountsInDenominator` ["Denominator membership", row 8](Trulic.Verification.MutationPolicy.md#/functions/CountsInDenominator/verify/1/row/8)

<a id="/declarations/function/4578656375746564526f77526561736f6e"></a>

### `pure ExecutedRowReason`(state: [RowState](Trulic.Verification.MutationPolicy.md#/declarations/union/526f775374617465), noOutcome: `Boolean`, operationalFailure: `Boolean`): [RowReason](Trulic.Verification.MutationPolicy.md#/declarations/union/526f77526561736f6e)

Operational failure and missing outcomes carry no mutation evidence.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| `state != RowState.Unverified` | `RowReason.NotApplicable` | ["all executed row loss states", row 1](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/1), ["all executed row loss states", row 2](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/2), ["all executed row loss states", row 3](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/3) |
| _otherwise_ | `noOutcome \|\| operationalFailure ? RowReason.Infrastructure : RowReason.Defect` | ["all executed row loss states", row 4](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/4), ["all executed row loss states", row 5](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/5), ["all executed row loss states", row 6](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/6), ["all executed row loss states", row 7](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/7) |

**Verified behaviors:**

- **all executed row loss states** _[verified]_ — listed examples checked
  - <a id="/functions/ExecutedRowReason/verify/1/row/1"></a>`(RowState.Verified, noOutcome: false, operationalFailure: false)` == RowReason.NotApplicable _[verified]_ — returned a value
  - <a id="/functions/ExecutedRowReason/verify/1/row/2"></a>`(RowState.Failed, noOutcome: false, operationalFailure: false)` == RowReason.NotApplicable _[verified]_ — returned a value
  - <a id="/functions/ExecutedRowReason/verify/1/row/3"></a>`(RowState.Refused, noOutcome: false, operationalFailure: true)` == RowReason.NotApplicable _[verified]_ — returned a value
  - <a id="/functions/ExecutedRowReason/verify/1/row/4"></a>`(RowState.Unverified, noOutcome: false, operationalFailure: false)` == RowReason.Defect _[verified]_ — returned a value
  - <a id="/functions/ExecutedRowReason/verify/1/row/5"></a>`(RowState.Unverified, noOutcome: true, operationalFailure: false)` == RowReason.Infrastructure _[verified]_ — returned a value
  - <a id="/functions/ExecutedRowReason/verify/1/row/6"></a>`(RowState.Unverified, noOutcome: false, operationalFailure: true)` == RowReason.Infrastructure _[verified]_ — returned a value
  - <a id="/functions/ExecutedRowReason/verify/1/row/7"></a>`(RowState.Unverified, noOutcome: true, operationalFailure: true)` == RowReason.Infrastructure _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 4

**Mutation:** 8 changes · 7 caught by examples · 1 proved equivalent

- `if (state != RowState.Unverified) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 1](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/1), `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 2](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/2), `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 3](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/3)
- `!= -> ==` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 1](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/1), `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 2](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/2), `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 3](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/3), `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 4](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/4), `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 5](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/5), `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 6](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/6), `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 7](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/7)
- `RowState.Unverified -> RowState.Refused` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 3](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/3), `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 4](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/4), `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 5](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/5), `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 6](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/6), `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 7](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/7)
- `RowReason.NotApplicable -> RowReason.Defect` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 1](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/1), `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 2](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/2), `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 3](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/3)
- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 5](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/5), `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 6](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/6)
- `RowReason.Infrastructure -> RowReason.NotApplicable` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 5](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/5), `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 6](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/6), `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 7](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/7)
- `RowReason.Defect -> RowReason.Infrastructure` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ExecutedRowReason` ["all executed row loss states", row 4](Trulic.Verification.MutationPolicy.md#/functions/ExecutedRowReason/verify/1/row/4)

<a id="/declarations/function/526575736545766964656e6365"></a>

### `pure ReuseEvidence`(catalogMatches: `Boolean`, sourceMatches: `Boolean`, currentMeasurement: `Boolean`, complete: `Boolean`): `Boolean`

Reuse requires current producer evidence, matching source and a complete assessment.

**Rule:** `catalogMatches && sourceMatches && currentMeasurement && complete`

**Verified behaviors:**

- **all reuse states** _[verified]_ — listed examples checked
  - `(catalogMatches: false, sourceMatches: false, currentMeasurement: false, complete: false)` == false _[verified]_ — returned a value
  - <a id="/functions/ReuseEvidence/verify/1/row/2"></a>`(catalogMatches: false, sourceMatches: false, currentMeasurement: false, complete: true)` == false _[verified]_ — returned a value
  - `(catalogMatches: false, sourceMatches: false, currentMeasurement: true, complete: false)` == false _[verified]_ — returned a value
  - <a id="/functions/ReuseEvidence/verify/1/row/4"></a>`(catalogMatches: false, sourceMatches: false, currentMeasurement: true, complete: true)` == false _[verified]_ — returned a value
  - `(catalogMatches: false, sourceMatches: true, currentMeasurement: false, complete: false)` == false _[verified]_ — returned a value
  - <a id="/functions/ReuseEvidence/verify/1/row/6"></a>`(catalogMatches: false, sourceMatches: true, currentMeasurement: false, complete: true)` == false _[verified]_ — returned a value
  - `(catalogMatches: false, sourceMatches: true, currentMeasurement: true, complete: false)` == false _[verified]_ — returned a value
  - <a id="/functions/ReuseEvidence/verify/1/row/8"></a>`(catalogMatches: false, sourceMatches: true, currentMeasurement: true, complete: true)` == false _[verified]_ — returned a value
  - `(catalogMatches: true, sourceMatches: false, currentMeasurement: false, complete: false)` == false _[verified]_ — returned a value
  - <a id="/functions/ReuseEvidence/verify/1/row/10"></a>`(catalogMatches: true, sourceMatches: false, currentMeasurement: false, complete: true)` == false _[verified]_ — returned a value
  - `(catalogMatches: true, sourceMatches: false, currentMeasurement: true, complete: false)` == false _[verified]_ — returned a value
  - <a id="/functions/ReuseEvidence/verify/1/row/12"></a>`(catalogMatches: true, sourceMatches: false, currentMeasurement: true, complete: true)` == false _[verified]_ — returned a value
  - `(catalogMatches: true, sourceMatches: true, currentMeasurement: false, complete: false)` == false _[verified]_ — returned a value
  - <a id="/functions/ReuseEvidence/verify/1/row/14"></a>`(catalogMatches: true, sourceMatches: true, currentMeasurement: false, complete: true)` == false _[verified]_ — returned a value
  - <a id="/functions/ReuseEvidence/verify/1/row/15"></a>`(catalogMatches: true, sourceMatches: true, currentMeasurement: true, complete: false)` == false _[verified]_ — returned a value
  - `(catalogMatches: true, sourceMatches: true, currentMeasurement: true, complete: true)` == true _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 6 changes · 3 caught by examples · 3 proved equivalent

- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ReuseEvidence` ["all reuse states", row 10](Trulic.Verification.MutationPolicy.md#/functions/ReuseEvidence/verify/1/row/10), `Trulic.Verification.MutationPolicy.ReuseEvidence` ["all reuse states", row 12](Trulic.Verification.MutationPolicy.md#/functions/ReuseEvidence/verify/1/row/12), `Trulic.Verification.MutationPolicy.ReuseEvidence` ["all reuse states", row 14](Trulic.Verification.MutationPolicy.md#/functions/ReuseEvidence/verify/1/row/14), `Trulic.Verification.MutationPolicy.ReuseEvidence` ["all reuse states", row 15](Trulic.Verification.MutationPolicy.md#/functions/ReuseEvidence/verify/1/row/15), `Trulic.Verification.MutationPolicy.ReuseEvidence` ["all reuse states", row 2](Trulic.Verification.MutationPolicy.md#/functions/ReuseEvidence/verify/1/row/2), `Trulic.Verification.MutationPolicy.ReuseEvidence` ["all reuse states", row 4](Trulic.Verification.MutationPolicy.md#/functions/ReuseEvidence/verify/1/row/4), `Trulic.Verification.MutationPolicy.ReuseEvidence` ["all reuse states", row 6](Trulic.Verification.MutationPolicy.md#/functions/ReuseEvidence/verify/1/row/6), `Trulic.Verification.MutationPolicy.ReuseEvidence` ["all reuse states", row 8](Trulic.Verification.MutationPolicy.md#/functions/ReuseEvidence/verify/1/row/8)
- `&& -> ||` (occurrence 2) caught by `Trulic.Verification.MutationPolicy.ReuseEvidence` ["all reuse states", row 12](Trulic.Verification.MutationPolicy.md#/functions/ReuseEvidence/verify/1/row/12), `Trulic.Verification.MutationPolicy.ReuseEvidence` ["all reuse states", row 14](Trulic.Verification.MutationPolicy.md#/functions/ReuseEvidence/verify/1/row/14), `Trulic.Verification.MutationPolicy.ReuseEvidence` ["all reuse states", row 4](Trulic.Verification.MutationPolicy.md#/functions/ReuseEvidence/verify/1/row/4), `Trulic.Verification.MutationPolicy.ReuseEvidence` ["all reuse states", row 8](Trulic.Verification.MutationPolicy.md#/functions/ReuseEvidence/verify/1/row/8)
- `&& -> ||` (occurrence 3) caught by `Trulic.Verification.MutationPolicy.ReuseEvidence` ["all reuse states", row 12](Trulic.Verification.MutationPolicy.md#/functions/ReuseEvidence/verify/1/row/12), `Trulic.Verification.MutationPolicy.ReuseEvidence` ["all reuse states", row 8](Trulic.Verification.MutationPolicy.md#/functions/ReuseEvidence/verify/1/row/8)

<a id="/declarations/function/53746f707341726d4d6f766573"></a>

### `pure StopsArmMoves`(outcome: [MutationOutcome](Trulic.Verification.MutationPolicy.md#/declarations/union/4d75746174696f6e4f7574636f6d65), measured: `Boolean`): `Boolean`

A farther move of the same arm asks a second question once a nearer move counts.

**Rule:** cases of `outcome`

| case | result | shown by |
|---|---|---|
| `Equivalent(_)` | `false` | ["only a measured move can stop the search", row 1](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/1), ["only a measured move can stop the search", row 2](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/2) |
| `Distinguished(channel)` | `measured && channel != DistinguishedBy.ByAnalysis` | ["only a measured move can stop the search", row 3](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/3), ["only a measured move can stop the search", row 4](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/4), ["only a measured move can stop the search", row 5](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/5), ["only a measured move can stop the search", row 6](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/6), ["only a measured move can stop the search", row 7](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/7) |
| `_` | `measured` | ["only a measured move can stop the search", row 10](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/10), ["only a measured move can stop the search", row 11](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/11), ["only a measured move can stop the search", row 8](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/8), ["only a measured move can stop the search", row 9](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/9) |

**Verified behaviors:**

- **only a measured move can stop the search** _[verified]_ — listed examples checked
  - <a id="/functions/StopsArmMoves/verify/1/row/1"></a>`(MutationOutcome.Equivalent(EquivalenceEvidence.Proved), true)` == false _[verified]_ — returned `false`
  - <a id="/functions/StopsArmMoves/verify/1/row/2"></a>`(MutationOutcome.Equivalent(EquivalenceEvidence.Exhaustive), true)` == false _[verified]_ — returned `false`
  - <a id="/functions/StopsArmMoves/verify/1/row/3"></a>`(MutationOutcome.Distinguished(DistinguishedBy.ByAnalysis), true)` == false _[verified]_ — returned `false`
  - <a id="/functions/StopsArmMoves/verify/1/row/4"></a>`(MutationOutcome.Distinguished(DistinguishedBy.ByProof), true)` == true _[verified]_ — returned a value
  - <a id="/functions/StopsArmMoves/verify/1/row/5"></a>`(MutationOutcome.Distinguished(DistinguishedBy.ByDefect), true)` == true _[verified]_ — returned a value
  - <a id="/functions/StopsArmMoves/verify/1/row/6"></a>`(MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure), true)` == true _[verified]_ — returned a value
  - <a id="/functions/StopsArmMoves/verify/1/row/7"></a>`(MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure), false)` == false _[verified]_ — returned `false`
  - <a id="/functions/StopsArmMoves/verify/1/row/8"></a>`(MutationOutcome.Indistinguishable, true)` == true _[verified]_ — returned a value
  - <a id="/functions/StopsArmMoves/verify/1/row/9"></a>`(MutationOutcome.Indistinguishable, false)` == false _[verified]_ — returned `false`
  - <a id="/functions/StopsArmMoves/verify/1/row/10"></a>`(MutationOutcome.NoIndependentOracle, true)` == true _[verified]_ — returned a value
  - <a id="/functions/StopsArmMoves/verify/1/row/11"></a>`(MutationOutcome.Unassessed, true)` == true _[verified]_ — returned a value

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 4 changes · 4 caught by examples

- `false -> true` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.StopsArmMoves` ["only a measured move can stop the search", row 1](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/1), `Trulic.Verification.MutationPolicy.StopsArmMoves` ["only a measured move can stop the search", row 2](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/2)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.StopsArmMoves` ["only a measured move can stop the search", row 3](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/3), `Trulic.Verification.MutationPolicy.StopsArmMoves` ["only a measured move can stop the search", row 7](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/7)
- `!= -> ==` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.StopsArmMoves` ["only a measured move can stop the search", row 3](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/3), `Trulic.Verification.MutationPolicy.StopsArmMoves` ["only a measured move can stop the search", row 4](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/4), `Trulic.Verification.MutationPolicy.StopsArmMoves` ["only a measured move can stop the search", row 5](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/5), `Trulic.Verification.MutationPolicy.StopsArmMoves` ["only a measured move can stop the search", row 6](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/6)
- `DistinguishedBy.ByAnalysis -> DistinguishedBy.ByProof` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.StopsArmMoves` ["only a measured move can stop the search", row 3](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/3), `Trulic.Verification.MutationPolicy.StopsArmMoves` ["only a measured move can stop the search", row 4](Trulic.Verification.MutationPolicy.md#/functions/StopsArmMoves/verify/1/row/4)

<a id="/declarations/function/4f70656e45786368616e6765"></a>

### `pure OpenExchange`(refused: `Boolean`, hasReason: `Boolean`, disagreement: `Boolean`): `Boolean`

A refusal with a cause or a disagreement must remain visible.

**Rule:** `refused && !hasReason && !disagreement`

**Verified behaviors:**

- **only an unexplained refusal leaves the exchange open** _[verified]_ — listed examples checked
  - <a id="/functions/OpenExchange/verify/1/row/1"></a>`(refused: true, hasReason: false, disagreement: false)` == true _[verified]_ — returned a value
  - <a id="/functions/OpenExchange/verify/1/row/2"></a>`(refused: false, hasReason: false, disagreement: false)` == false _[verified]_ — returned a value
  - <a id="/functions/OpenExchange/verify/1/row/3"></a>`(refused: true, hasReason: true, disagreement: false)` == false _[verified]_ — returned a value
  - <a id="/functions/OpenExchange/verify/1/row/4"></a>`(refused: true, hasReason: false, disagreement: true)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 6 changes · 5 caught by examples · 1 proved equivalent

- `(refused: Boolean, hasReason: Boolean) -> (hasReason: Boolean, refused: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.OpenExchange` ["only an unexplained refusal leaves the exchange open", row 1](Trulic.Verification.MutationPolicy.md#/functions/OpenExchange/verify/1/row/1)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.OpenExchange` ["only an unexplained refusal leaves the exchange open", row 2](Trulic.Verification.MutationPolicy.md#/functions/OpenExchange/verify/1/row/2), `Trulic.Verification.MutationPolicy.OpenExchange` ["only an unexplained refusal leaves the exchange open", row 3](Trulic.Verification.MutationPolicy.md#/functions/OpenExchange/verify/1/row/3), `Trulic.Verification.MutationPolicy.OpenExchange` ["only an unexplained refusal leaves the exchange open", row 4](Trulic.Verification.MutationPolicy.md#/functions/OpenExchange/verify/1/row/4)
- `&& -> ||` (occurrence 2) caught by `Trulic.Verification.MutationPolicy.OpenExchange` ["only an unexplained refusal leaves the exchange open", row 2](Trulic.Verification.MutationPolicy.md#/functions/OpenExchange/verify/1/row/2), `Trulic.Verification.MutationPolicy.OpenExchange` ["only an unexplained refusal leaves the exchange open", row 3](Trulic.Verification.MutationPolicy.md#/functions/OpenExchange/verify/1/row/3)
- `!hasReason -> hasReason` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.OpenExchange` ["only an unexplained refusal leaves the exchange open", row 1](Trulic.Verification.MutationPolicy.md#/functions/OpenExchange/verify/1/row/1), `Trulic.Verification.MutationPolicy.OpenExchange` ["only an unexplained refusal leaves the exchange open", row 3](Trulic.Verification.MutationPolicy.md#/functions/OpenExchange/verify/1/row/3)
- `!disagreement -> disagreement` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.OpenExchange` ["only an unexplained refusal leaves the exchange open", row 1](Trulic.Verification.MutationPolicy.md#/functions/OpenExchange/verify/1/row/1), `Trulic.Verification.MutationPolicy.OpenExchange` ["only an unexplained refusal leaves the exchange open", row 4](Trulic.Verification.MutationPolicy.md#/functions/OpenExchange/verify/1/row/4)

<a id="/declarations/function/4d65617375726573"></a>

### `pure Measures`(exchange: [Exchange](Trulic.Verification.MutationPolicy.md#/declarations/enum/45786368616e6765), outcome: [MutationOutcome](Trulic.Verification.MutationPolicy.md#/declarations/union/4d75746174696f6e4f7574636f6d65), inputFound: `Boolean`, leftOpen: `Boolean`): `Boolean`

Omit an open exchange without an input that the order decides.

**Rule:** decision table

| `exchange` | `outcome` | result | shown by |
|---|---|---|---|
| `Other` | `_` | `true` | ["only an open exchange without an input is left out", row 3](Trulic.Verification.MutationPolicy.md#/functions/Measures/verify/1/row/3) |
| `_` | `Indistinguishable` | `inputFound \|\| !leftOpen` | ["only an open exchange without an input is left out", row 1](Trulic.Verification.MutationPolicy.md#/functions/Measures/verify/1/row/1), ["only an open exchange without an input is left out", row 2](Trulic.Verification.MutationPolicy.md#/functions/Measures/verify/1/row/2), ["only an open exchange without an input is left out", row 4](Trulic.Verification.MutationPolicy.md#/functions/Measures/verify/1/row/4), ["only an open exchange without an input is left out", row 5](Trulic.Verification.MutationPolicy.md#/functions/Measures/verify/1/row/5) |
| `_` | `_` | `true` | ["only an open exchange without an input is left out", row 6](Trulic.Verification.MutationPolicy.md#/functions/Measures/verify/1/row/6) |

**Verified behaviors:**

- **only an open exchange without an input is left out** _[verified]_ — listed examples checked
  - <a id="/functions/Measures/verify/1/row/1"></a>`(Exchange.Arm, MutationOutcome.Indistinguishable, inputFound: false, leftOpen: true)` == false _[verified]_ — returned a value
  - <a id="/functions/Measures/verify/1/row/2"></a>`(Exchange.Check, MutationOutcome.Indistinguishable, inputFound: false, leftOpen: true)` == false _[verified]_ — returned a value
  - <a id="/functions/Measures/verify/1/row/3"></a>`(Exchange.Other, MutationOutcome.Indistinguishable, inputFound: false, leftOpen: true)` == true _[verified]_ — returned `true`
  - <a id="/functions/Measures/verify/1/row/4"></a>`(Exchange.Check, MutationOutcome.Indistinguishable, inputFound: true, leftOpen: true)` == true _[verified]_ — returned `true`
  - <a id="/functions/Measures/verify/1/row/5"></a>`(Exchange.Arm, MutationOutcome.Indistinguishable, inputFound: false, leftOpen: false)` == true _[verified]_ — returned `true`
  - <a id="/functions/Measures/verify/1/row/6"></a>`(Exchange.Arm, MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure), inputFound: false, leftOpen: true)` == true _[verified]_ — returned `true`

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 6 changes · 6 caught by examples

- `(inputFound: Boolean, leftOpen: Boolean) -> (leftOpen: Boolean, inputFound: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Measures` ["only an open exchange without an input is left out", row 1](Trulic.Verification.MutationPolicy.md#/functions/Measures/verify/1/row/1), `Trulic.Verification.MutationPolicy.Measures` ["only an open exchange without an input is left out", row 2](Trulic.Verification.MutationPolicy.md#/functions/Measures/verify/1/row/2)
- `(Other, _); (_, Indistinguishable) -> (_, Indistinguishable); (Other, _)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Measures` ["only an open exchange without an input is left out", row 3](Trulic.Verification.MutationPolicy.md#/functions/Measures/verify/1/row/3)
- `true -> false` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Measures` ["only an open exchange without an input is left out", row 3](Trulic.Verification.MutationPolicy.md#/functions/Measures/verify/1/row/3)
- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Measures` ["only an open exchange without an input is left out", row 4](Trulic.Verification.MutationPolicy.md#/functions/Measures/verify/1/row/4), `Trulic.Verification.MutationPolicy.Measures` ["only an open exchange without an input is left out", row 5](Trulic.Verification.MutationPolicy.md#/functions/Measures/verify/1/row/5)
- `!leftOpen -> leftOpen` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Measures` ["only an open exchange without an input is left out", row 1](Trulic.Verification.MutationPolicy.md#/functions/Measures/verify/1/row/1), `Trulic.Verification.MutationPolicy.Measures` ["only an open exchange without an input is left out", row 2](Trulic.Verification.MutationPolicy.md#/functions/Measures/verify/1/row/2), `Trulic.Verification.MutationPolicy.Measures` ["only an open exchange without an input is left out", row 5](Trulic.Verification.MutationPolicy.md#/functions/Measures/verify/1/row/5)
- `true -> false` (occurrence 2) caught by `Trulic.Verification.MutationPolicy.Measures` ["only an open exchange without an input is left out", row 6](Trulic.Verification.MutationPolicy.md#/functions/Measures/verify/1/row/6)

<a id="/declarations/function/50726f677265737354616c6c794f66"></a>

### `pure ProgressTallyOf`(outcome: [MutationOutcome](Trulic.Verification.MutationPolicy.md#/declarations/union/4d75746174696f6e4f7574636f6d65)): [ProgressTally](Trulic.Verification.MutationPolicy.md#/declarations/union/50726f677265737354616c6c79)

The tally column of a variant's result, for the progress a build shows.

**Rule:** cases of `outcome`

| case | result | shown by |
|---|---|---|
| `Distinguished(channel)` | `match channel { ByAnalysis => ProgressTally.Other, _ => ProgressTally.Killed }` | ["every outcome's column", row 1](Trulic.Verification.MutationPolicy.md#/functions/ProgressTallyOf/verify/1/row/1), ["every outcome's column", row 2](Trulic.Verification.MutationPolicy.md#/functions/ProgressTallyOf/verify/1/row/2), ["every outcome's column", row 3](Trulic.Verification.MutationPolicy.md#/functions/ProgressTallyOf/verify/1/row/3), ["every outcome's column", row 4](Trulic.Verification.MutationPolicy.md#/functions/ProgressTallyOf/verify/1/row/4) |
| `Indistinguishable` | `ProgressTally.Survived` | ["every outcome's column", row 5](Trulic.Verification.MutationPolicy.md#/functions/ProgressTallyOf/verify/1/row/5) |
| `Equivalent(_)` | `ProgressTally.Equivalent` | ["every outcome's column", row 8](Trulic.Verification.MutationPolicy.md#/functions/ProgressTallyOf/verify/1/row/8), ["every outcome's column", row 9](Trulic.Verification.MutationPolicy.md#/functions/ProgressTallyOf/verify/1/row/9) |
| `_` | `ProgressTally.Other` | ["every outcome's column", row 6](Trulic.Verification.MutationPolicy.md#/functions/ProgressTallyOf/verify/1/row/6), ["every outcome's column", row 7](Trulic.Verification.MutationPolicy.md#/functions/ProgressTallyOf/verify/1/row/7) |

**Verified behaviors:**

- **every outcome's column** _[verified]_ — listed examples checked
  - <a id="/functions/ProgressTallyOf/verify/1/row/1"></a>`MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure)` == ProgressTally.Killed _[verified]_ — returned a value
  - <a id="/functions/ProgressTallyOf/verify/1/row/2"></a>`MutationOutcome.Distinguished(DistinguishedBy.ByDefect)` == ProgressTally.Killed _[verified]_ — returned a value
  - <a id="/functions/ProgressTallyOf/verify/1/row/3"></a>`MutationOutcome.Distinguished(DistinguishedBy.ByProof)` == ProgressTally.Killed _[verified]_ — returned a value
  - <a id="/functions/ProgressTallyOf/verify/1/row/4"></a>`MutationOutcome.Distinguished(DistinguishedBy.ByAnalysis)` == ProgressTally.Other _[verified]_ — returned a value
  - <a id="/functions/ProgressTallyOf/verify/1/row/5"></a>`MutationOutcome.Indistinguishable` == ProgressTally.Survived _[verified]_ — returned a value
  - <a id="/functions/ProgressTallyOf/verify/1/row/6"></a>`MutationOutcome.NoIndependentOracle` == ProgressTally.Other _[verified]_ — returned a value
  - <a id="/functions/ProgressTallyOf/verify/1/row/7"></a>`MutationOutcome.Unassessed` == ProgressTally.Other _[verified]_ — returned a value
  - <a id="/functions/ProgressTallyOf/verify/1/row/8"></a>`MutationOutcome.Equivalent(EquivalenceEvidence.Proved)` == ProgressTally.Equivalent _[verified]_ — returned a value
  - <a id="/functions/ProgressTallyOf/verify/1/row/9"></a>`MutationOutcome.Equivalent(EquivalenceEvidence.Exhaustive)` == ProgressTally.Equivalent _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 5

**Mutation:** 5 changes · 5 caught by examples

- `ProgressTally.Other -> ProgressTally.Killed` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ProgressTallyOf` ["every outcome's column", row 4](Trulic.Verification.MutationPolicy.md#/functions/ProgressTallyOf/verify/1/row/4)
- `ProgressTally.Killed -> ProgressTally.Survived` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ProgressTallyOf` ["every outcome's column", row 1](Trulic.Verification.MutationPolicy.md#/functions/ProgressTallyOf/verify/1/row/1), `Trulic.Verification.MutationPolicy.ProgressTallyOf` ["every outcome's column", row 2](Trulic.Verification.MutationPolicy.md#/functions/ProgressTallyOf/verify/1/row/2), `Trulic.Verification.MutationPolicy.ProgressTallyOf` ["every outcome's column", row 3](Trulic.Verification.MutationPolicy.md#/functions/ProgressTallyOf/verify/1/row/3)
- `ProgressTally.Survived -> ProgressTally.Equivalent` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ProgressTallyOf` ["every outcome's column", row 5](Trulic.Verification.MutationPolicy.md#/functions/ProgressTallyOf/verify/1/row/5)
- `ProgressTally.Equivalent -> ProgressTally.Other` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.ProgressTallyOf` ["every outcome's column", row 8](Trulic.Verification.MutationPolicy.md#/functions/ProgressTallyOf/verify/1/row/8), `Trulic.Verification.MutationPolicy.ProgressTallyOf` ["every outcome's column", row 9](Trulic.Verification.MutationPolicy.md#/functions/ProgressTallyOf/verify/1/row/9)
- `ProgressTally.Other -> ProgressTally.Killed` (occurrence 2) caught by `Trulic.Verification.MutationPolicy.ProgressTallyOf` ["every outcome's column", row 6](Trulic.Verification.MutationPolicy.md#/functions/ProgressTallyOf/verify/1/row/6), `Trulic.Verification.MutationPolicy.ProgressTallyOf` ["every outcome's column", row 7](Trulic.Verification.MutationPolicy.md#/functions/ProgressTallyOf/verify/1/row/7)

<a id="/declarations/function/506c616e"></a>

### `pure Plan`(outcome: [MutationOutcome](Trulic.Verification.MutationPolicy.md#/declarations/union/4d75746174696f6e4f7574636f6d65), claims: `Boolean`, compare: `Boolean`): [NextCheck](Trulic.Verification.MutationPolicy.md#/declarations/union/4e657874436865636b)

**Rule:** cases of `outcome`

| case | result | shown by |
|---|---|---|
| `Distinguished(_)` | `NextCheck.StopDistinguished` | ["Each check needs an open question and permission to run", row 1](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/1), ["Each check needs an open question and permission to run", row 2](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/2) |
| `Equivalent(_)` | `NextCheck.StopEquivalent` | ["Each check needs an open question and permission to run", row 3](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/3), ["Each check needs an open question and permission to run", row 4](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/4) |
| `NoIndependentOracle` | `NextCheck.OpenWithoutOracle` | ["Each check needs an open question and permission to run", row 5](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/5) |
| `Unassessed` | `NextCheck.OpenAfterLoss` | ["Each check needs an open question and permission to run", row 6](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/6) |
| `Indistinguishable` | `claims ? NextCheck.CheckClaims : (compare ? NextCheck.CompareResults : NextCheck.OpenOutsideScope)` | ["Each check needs an open question and permission to run", row 10](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/10), ["Each check needs an open question and permission to run", row 7](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/7), ["Each check needs an open question and permission to run", row 8](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/8), ["Each check needs an open question and permission to run", row 9](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/9) |

**Verified behaviors:**

- **Each check needs an open question and permission to run** _[verified]_ — listed examples checked
  - <a id="/functions/Plan/verify/1/row/1"></a>`(MutationOutcome.Distinguished(DistinguishedBy.ByRowFailure), claims: true, compare: true)` == NextCheck.StopDistinguished _[verified]_ — returned a value
  - <a id="/functions/Plan/verify/1/row/2"></a>`(MutationOutcome.Distinguished(DistinguishedBy.ByProof), claims: false, compare: true)` == NextCheck.StopDistinguished _[verified]_ — returned a value
  - <a id="/functions/Plan/verify/1/row/3"></a>`(MutationOutcome.Equivalent(EquivalenceEvidence.Proved), claims: true, compare: true)` == NextCheck.StopEquivalent _[verified]_ — returned a value
  - <a id="/functions/Plan/verify/1/row/4"></a>`(MutationOutcome.Equivalent(EquivalenceEvidence.Exhaustive), claims: false, compare: true)` == NextCheck.StopEquivalent _[verified]_ — returned a value
  - <a id="/functions/Plan/verify/1/row/5"></a>`(MutationOutcome.NoIndependentOracle, claims: true, compare: true)` == NextCheck.OpenWithoutOracle _[verified]_ — returned a value
  - <a id="/functions/Plan/verify/1/row/6"></a>`(MutationOutcome.Unassessed, claims: true, compare: true)` == NextCheck.OpenAfterLoss _[verified]_ — returned a value
  - <a id="/functions/Plan/verify/1/row/7"></a>`(MutationOutcome.Indistinguishable, claims: true, compare: true)` == NextCheck.CheckClaims _[verified]_ — returned a value
  - <a id="/functions/Plan/verify/1/row/8"></a>`(MutationOutcome.Indistinguishable, claims: true, compare: false)` == NextCheck.CheckClaims _[verified]_ — returned a value
  - <a id="/functions/Plan/verify/1/row/9"></a>`(MutationOutcome.Indistinguishable, claims: false, compare: true)` == NextCheck.CompareResults _[verified]_ — returned a value
  - <a id="/functions/Plan/verify/1/row/10"></a>`(MutationOutcome.Indistinguishable, claims: false, compare: false)` == NextCheck.OpenOutsideScope _[verified]_ — returned a value

**Evidence:** 9 outcomes · 9 by rows · CC 7

**Mutation:** 10 changes · 10 caught by examples

- `(claims: Boolean, compare: Boolean) -> (compare: Boolean, claims: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Plan` ["Each check needs an open question and permission to run", row 8](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/8), `Trulic.Verification.MutationPolicy.Plan` ["Each check needs an open question and permission to run", row 9](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/9)
- `NextCheck.StopDistinguished -> NextCheck.StopEquivalent` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Plan` ["Each check needs an open question and permission to run", row 1](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/1), `Trulic.Verification.MutationPolicy.Plan` ["Each check needs an open question and permission to run", row 2](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/2)
- `NextCheck.StopEquivalent -> NextCheck.OpenWithoutOracle` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Plan` ["Each check needs an open question and permission to run", row 3](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/3), `Trulic.Verification.MutationPolicy.Plan` ["Each check needs an open question and permission to run", row 4](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/4)
- `NextCheck.OpenWithoutOracle -> NextCheck.OpenAfterLoss` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Plan` ["Each check needs an open question and permission to run", row 5](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/5)
- `NextCheck.OpenAfterLoss -> NextCheck.OpenOutsideScope` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Plan` ["Each check needs an open question and permission to run", row 6](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/6)
- `claims ? … -> !claims ? …` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Plan` ["Each check needs an open question and permission to run", row 10](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/10), `Trulic.Verification.MutationPolicy.Plan` ["Each check needs an open question and permission to run", row 7](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/7), `Trulic.Verification.MutationPolicy.Plan` ["Each check needs an open question and permission to run", row 8](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/8), `Trulic.Verification.MutationPolicy.Plan` ["Each check needs an open question and permission to run", row 9](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/9)
- `NextCheck.CheckClaims -> NextCheck.CompareResults` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Plan` ["Each check needs an open question and permission to run", row 7](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/7), `Trulic.Verification.MutationPolicy.Plan` ["Each check needs an open question and permission to run", row 8](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/8)
- `compare ? … -> !compare ? …` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Plan` ["Each check needs an open question and permission to run", row 10](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/10), `Trulic.Verification.MutationPolicy.Plan` ["Each check needs an open question and permission to run", row 9](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/9)
- `NextCheck.CompareResults -> NextCheck.StopDistinguished` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Plan` ["Each check needs an open question and permission to run", row 9](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/9)
- `NextCheck.OpenOutsideScope -> NextCheck.CheckClaims` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Plan` ["Each check needs an open question and permission to run", row 10](Trulic.Verification.MutationPolicy.md#/functions/Plan/verify/1/row/10)

## Unions

<a id="/declarations/union/526f775374617465"></a>

### `RowState`

The four-state verification outcome model (ADR-0002) as observed on a
variant run's executed oracle rows.

- **`Verified`**
- **`Failed`**
- **`Unverified`**
- **`Refused`**

<a id="/declarations/union/526f77526561736f6e"></a>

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

<a id="/declarations/union/44697374696e677569736865644279"></a>

### `DistinguishedBy`

Which channel separated a variant from the original.

- **`ByRowFailure`** — A valid oracle row failed on the variant.
- **`ByDefect`** — The variant introduced a runtime defect an oracle row surfaced.
- **`ByAnalysis`** — Semantic analysis rejected the mutated module — evidence about the type system, excluded from the distinguishing-power denominator.
- **`ByProof`** — A baseline-Verified `verify … forall` claim on the mutated declaration flipped under re-discharge (the opt-in forall tier). A proven claim is judged by Z3 and a sampled one by the sampler (#922).

<a id="/declarations/union/4571756976616c656e636545766964656e6365"></a>

### `EquivalenceEvidence`

How a variant was judged equivalent to the original.

- **`Proved`** — The SMT tier proved variant and original compute the same function over the declared input domain, with equal modeled fault behavior and equal successful observations (ADR-0019).
- **`Exhaustive`** — Every input class gave the same result.

<a id="/declarations/union/4d75746174696f6e4f7574636f6d65"></a>

### `MutationOutcome`

The native mutation outcome vocabulary (ADR-0019, CONTEXT.md).

- **`Distinguished`(By: [DistinguishedBy](Trulic.Verification.MutationPolicy.md#/declarations/union/44697374696e677569736865644279))**
- **`Indistinguishable`**
- **`NoIndependentOracle`**
- **`Unassessed`**
- **`Equivalent`(Evidence: [EquivalenceEvidence](Trulic.Verification.MutationPolicy.md#/declarations/union/4571756976616c656e636545766964656e6365))**

<a id="/declarations/union/526f775369676e616c"></a>

### `RowSignal`

The evidence one executed oracle row contributes to a variant's
classification.

- **`Distinguishes`(By: [DistinguishedBy](Trulic.Verification.MutationPolicy.md#/declarations/union/44697374696e677569736865644279))** — The row separated the variant from the original.
- **`NoEvidence`** — The row was lost to the harness; its verdict is unknown.
- **`Agrees`** — The row held on the variant exactly as on the baseline.

<a id="/declarations/union/4571756976616c656e636556657264696374"></a>

### `EquivalenceVerdict`

What the lazy equivalence check concluded about an indistinguishable
candidate.

- **`Proved`** — Variant and original have equal modeled fault domains and observations.
- **`EquivalentByExhaustion`** — All input classes agree.
- **`Disproved`** — The check found a separating input — the variant is distinguishable in principle, just not by the current rows.
- **`RefusedCheck`** — Neither mechanism can compare the variant. The runner records the diagnostic code and cause; the variant stays indistinguishable.

<a id="/declarations/union/436f6d70617269736f6e45766964656e6365"></a>

### `ComparisonEvidence`

Omitted when the run stored no comparison evidence kind.

- **`DistinguishedAtInput`** — The whole subjects differed at an input from a predicate or sampled disproof.
- **`NoDifferenceFound`** — Sampling compared whole-subject outcomes and found agreement.
- **`Inconclusive`** — Whole-subject comparison ran but did not decide equivalence.
- **`OperationalLoss`** — A resource failure stopped comparison, possibly before any input was compared.

<a id="/declarations/union/5375727669766f7247756964616e6365"></a>

### `SurvivorGuidance`

The user action justified by whole-subject comparison evidence.

- **`OfferRowWithDirection`**
- **`OfferRowNeutral`**
- **`AdviseDeletion`**
- **`ExplainInconclusive`**
- **`ExplainOperationalLoss`**

<a id="/declarations/union/4f627365727665644f7574636f6d65"></a>

### `ObservedOutcome`

- **`Returned`**
- **`Rejected`**
- **`Faulted`**
- **`Unknown`**

<a id="/declarations/union/4d75746174696f6e4c6f7373"></a>

### `MutationLoss`

What a run lost, if anything. A property of the RUN, not of the gate:
every output reads this one fact — the console line, the JSON artifact,
the baseline write, the exit code — so no consumer re-derives it and
none of them can disagree.

- **`NoLoss`** — Every variant the run derived reached a verdict.
- **`VariantsLost`** — The harness dropped at least one variant before it reached a verdict.
- **`NothingAssessed`** — No variant entered the distinguishing-power denominator, and entanglement is part of why: the run assessed nothing.
- **`NothingDerived`** — The catalog derived no variant at all, so the run measured its own reach rather than the verify surface (#755).

<a id="/declarations/union/50726f677265737354616c6c79"></a>

### `ProgressTally`

The column of a running mutation tally a variant's result counts in.

- **`Killed`** — A row, a runtime defect or a re-discharged proof told the variant apart.
- **`Survived`** — No row told the variant apart.
- **`Equivalent`** — A proof or an exhaustive comparison established equivalence.
- **`Other`** — Analysis rejected the variant, no row could judge it, or the run lost it. The result says nothing about the rows.

<a id="/declarations/union/4e657874436865636b"></a>

### `NextCheck`

Only a survivor needs another independent check.

- **`CheckClaims`**
- **`CompareResults`**
- **`StopDistinguished`**
- **`StopEquivalent`**
- **`OpenWithoutOracle`**
- **`OpenAfterLoss`**
- **`OpenOutsideScope`**

## Enums

<a id="/declarations/enum/4571756976616c656e636553616d706c696e67"></a>

### `EquivalenceSampling`

Fixed equivalence sampling constants; no project configuration overrides them.

| Member | Value | Wire string |
|---|---|---|
| `Seed` | 1285 | `Seed` |
| `Cases` | 1000 | `Cases` |

<a id="/declarations/enum/45786368616e6765"></a>

### `Exchange`

| Member | Value | Wire string |
|---|---|---|
| `Arm` | 0 | `Arm` |
| `Check` | 1 | `Check` |
| `Other` | 2 | `Other` |

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/436f6d70617269736f6e53746570"></a>

### `private enum ComparisonStep`

| Member | Value | Wire string |
|---|---|---|
| `Sample` | 0 | `Sample` |
| `CheckProof` | 1 | `CheckProof` |
| `CheckDisproof` | 2 | `CheckDisproof` |
| `Complete` | 3 | `Complete` |

<a id="/declarations/enum/50726f766572526f757465"></a>

### `private enum ProverRoute`

| Member | Value | Wire string |
|---|---|---|
| `Order` | 0 | `Order` |
| `Alias` | 1 | `Alias` |
| `RemovedUpdate` | 2 | `RemovedUpdate` |
| `Unsupported` | 3 | `Unsupported` |
| `Function` | 4 | `Function` |

<a id="/declarations/enum/456c69676962696c697479"></a>

### `private enum Eligibility`

| Member | Value | Wire string |
|---|---|---|
| `Extern` | 0 | `Extern` |
| `Events` | 1 | `Events` |
| `Bodyless` | 2 | `Bodyless` |
| `Constant` | 3 | `Constant` |
| `Compare` | 4 | `Compare` |

<a id="/declarations/enum/53616d706c696e675072656d697365"></a>

### `private enum SamplingPremise`

| Member | Value | Wire string |
|---|---|---|
| `Proof` | 0 | `Proof` |
| `Refusal` | 1 | `Refusal` |
| `Disproof` | 2 | `Disproof` |

<a id="/declarations/enum/53616d706c65416374696f6e"></a>

### `private enum SampleAction`

| Member | Value | Wire string |
|---|---|---|
| `KeepProof` | 0 | `KeepProof` |
| `Dispute` | 1 | `Dispute` |
| `UseSample` | 2 | `UseSample` |
| `Unresolved` | 3 | `Unresolved` |
| `Refuse` | 4 | `Refuse` |
| `Loss` | 5 | `Loss` |

<a id="/declarations/enum/4d61736b6564526573756c74"></a>

### `private enum MaskedResult`

| Member | Value | Wire string |
|---|---|---|
| `Loss` | 0 | `Loss` |
| `Difference` | 1 | `Difference` |
| `MissingInput` | 2 | `MissingInput` |
| `Agreement` | 3 | `Agreement` |
| `NoWitness` | 4 | `NoWitness` |
| `Unresolved` | 5 | `Unresolved` |
| `Inconclusive` | 6 | `Inconclusive` |

<a id="/declarations/function/53746f70436f6d70617269736f6e"></a>

### `private pure StopComparison`(loss: `Boolean`, disagreement: `Boolean`): `Boolean`

**Rule:** `loss || disagreement`

**Verified behaviors:**

- **an operational loss or a disagreement ends comparison** _[verified]_ — listed examples checked
  - <a id="/functions/StopComparison/verify/1/row/1"></a>`(loss: true, disagreement: false)` == true _[verified]_ — returned a value
  - <a id="/functions/StopComparison/verify/1/row/2"></a>`(loss: false, disagreement: true)` == true _[verified]_ — returned a value
  - `(loss: false, disagreement: false)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 2 changes · 1 caught by examples · 1 proved equivalent

- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.StopComparison` ["an operational loss or a disagreement ends comparison", row 1](Trulic.Verification.MutationPolicy.md#/functions/StopComparison/verify/1/row/1), `Trulic.Verification.MutationPolicy.StopComparison` ["an operational loss or a disagreement ends comparison", row 2](Trulic.Verification.MutationPolicy.md#/functions/StopComparison/verify/1/row/2)

<a id="/declarations/function/416674657250726f766572"></a>

### `private pure AfterProver`(verdict: [EquivalenceVerdict](Trulic.Verification.MutationPolicy.md#/declarations/union/4571756976616c656e636556657264696374)): [ComparisonStep](Trulic.Verification.MutationPolicy.md#/declarations/enum/436f6d70617269736f6e53746570)

**Rule:** cases of `verdict`

| case | result | shown by |
|---|---|---|
| `Proved` | `ComparisonStep.CheckProof` | ["exhaustion already checked every input class", row 1](Trulic.Verification.MutationPolicy.md#/functions/AfterProver/verify/1/row/1) |
| `Disproved` | `ComparisonStep.CheckDisproof` | ["exhaustion already checked every input class", row 2](Trulic.Verification.MutationPolicy.md#/functions/AfterProver/verify/1/row/2) |
| `RefusedCheck` | `ComparisonStep.Sample` | ["exhaustion already checked every input class", row 3](Trulic.Verification.MutationPolicy.md#/functions/AfterProver/verify/1/row/3) |
| `EquivalentByExhaustion` | `ComparisonStep.Complete` | ["exhaustion already checked every input class", row 4](Trulic.Verification.MutationPolicy.md#/functions/AfterProver/verify/1/row/4) |

**Verified behaviors:**

- **exhaustion already checked every input class** _[verified]_ — listed examples checked
  - <a id="/functions/AfterProver/verify/1/row/1"></a>`EquivalenceVerdict.Proved` == ComparisonStep.CheckProof _[verified]_ — returned a value
  - <a id="/functions/AfterProver/verify/1/row/2"></a>`EquivalenceVerdict.Disproved` == ComparisonStep.CheckDisproof _[verified]_ — returned a value
  - <a id="/functions/AfterProver/verify/1/row/3"></a>`EquivalenceVerdict.RefusedCheck` == ComparisonStep.Sample _[verified]_ — returned a value
  - <a id="/functions/AfterProver/verify/1/row/4"></a>`EquivalenceVerdict.EquivalentByExhaustion` == ComparisonStep.Complete _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** 4 changes · 4 caught by examples

- `ComparisonStep.CheckProof -> ComparisonStep.CheckDisproof` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterProver` ["exhaustion already checked every input class", row 1](Trulic.Verification.MutationPolicy.md#/functions/AfterProver/verify/1/row/1)
- `ComparisonStep.CheckDisproof -> ComparisonStep.Complete` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterProver` ["exhaustion already checked every input class", row 2](Trulic.Verification.MutationPolicy.md#/functions/AfterProver/verify/1/row/2)
- `ComparisonStep.Sample -> ComparisonStep.CheckProof` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterProver` ["exhaustion already checked every input class", row 3](Trulic.Verification.MutationPolicy.md#/functions/AfterProver/verify/1/row/3)
- `ComparisonStep.Complete -> ComparisonStep.Sample` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterProver` ["exhaustion already checked every input class", row 4](Trulic.Verification.MutationPolicy.md#/functions/AfterProver/verify/1/row/4)

<a id="/declarations/function/526f757465"></a>

### `private pure Route`(checkOrder: `Boolean`, alias: `Boolean`, typeSubject: `Boolean`, removedUpdate: `Boolean`): [ProverRoute](Trulic.Verification.MutationPolicy.md#/declarations/enum/50726f766572526f757465)

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (checkOrder) {
        return ProverRoute.Order
    }
    if (alias) {
        return ProverRoute.Alias
    }
    if (typeSubject) {
        return removedUpdate ? ProverRoute.RemovedUpdate : ProverRoute.Unsupported
    }
    return ProverRoute.Function
}
```

</details>

**Verified behaviors:**

- **an exchange compares the order even on a type** _[verified]_ — listed examples checked
  - <a id="/functions/Route/verify/1/row/1"></a>`(checkOrder: true, alias: true, typeSubject: true, removedUpdate: false)` == ProverRoute.Order _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/2"></a>`(checkOrder: false, alias: true, typeSubject: true, removedUpdate: true)` == ProverRoute.Alias _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/3"></a>`(checkOrder: false, alias: false, typeSubject: true, removedUpdate: true)` == ProverRoute.RemovedUpdate _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/4"></a>`(checkOrder: false, alias: false, typeSubject: true, removedUpdate: false)` == ProverRoute.Unsupported _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/5"></a>`(checkOrder: false, alias: false, typeSubject: false, removedUpdate: true)` == ProverRoute.Function _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 5

**Mutation:** 12 changes · 12 caught by examples

- `(checkOrder: Boolean, alias: Boolean) -> (alias: Boolean, checkOrder: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Route` ["an exchange compares the order even on a type", row 2](Trulic.Verification.MutationPolicy.md#/functions/Route/verify/1/row/2)
- `(alias: Boolean, typeSubject: Boolean) -> (typeSubject: Boolean, alias: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Route` ["an exchange compares the order even on a type", row 3](Trulic.Verification.MutationPolicy.md#/functions/Route/verify/1/row/3), `Trulic.Verification.MutationPolicy.Route` ["an exchange compares the order even on a type", row 4](Trulic.Verification.MutationPolicy.md#/functions/Route/verify/1/row/4)
- `(typeSubject: Boolean, removedUpdate: Boolean) -> (removedUpdate: Boolean, typeSubject: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Route` ["an exchange compares the order even on a type", row 4](Trulic.Verification.MutationPolicy.md#/functions/Route/verify/1/row/4), `Trulic.Verification.MutationPolicy.Route` ["an exchange compares the order even on a type", row 5](Trulic.Verification.MutationPolicy.md#/functions/Route/verify/1/row/5)
- `if (checkOrder) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Route` ["an exchange compares the order even on a type", row 1](Trulic.Verification.MutationPolicy.md#/functions/Route/verify/1/row/1)
- `ProverRoute.Order -> ProverRoute.Alias` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Route` ["an exchange compares the order even on a type", row 1](Trulic.Verification.MutationPolicy.md#/functions/Route/verify/1/row/1)
- `if (alias) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Route` ["an exchange compares the order even on a type", row 2](Trulic.Verification.MutationPolicy.md#/functions/Route/verify/1/row/2)
- `ProverRoute.Alias -> ProverRoute.RemovedUpdate` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Route` ["an exchange compares the order even on a type", row 2](Trulic.Verification.MutationPolicy.md#/functions/Route/verify/1/row/2)
- `if (typeSubject) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Route` ["an exchange compares the order even on a type", row 3](Trulic.Verification.MutationPolicy.md#/functions/Route/verify/1/row/3), `Trulic.Verification.MutationPolicy.Route` ["an exchange compares the order even on a type", row 4](Trulic.Verification.MutationPolicy.md#/functions/Route/verify/1/row/4)
- `removedUpdate ? … -> !removedUpdate ? …` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Route` ["an exchange compares the order even on a type", row 3](Trulic.Verification.MutationPolicy.md#/functions/Route/verify/1/row/3), `Trulic.Verification.MutationPolicy.Route` ["an exchange compares the order even on a type", row 4](Trulic.Verification.MutationPolicy.md#/functions/Route/verify/1/row/4)
- `ProverRoute.RemovedUpdate -> ProverRoute.Unsupported` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Route` ["an exchange compares the order even on a type", row 3](Trulic.Verification.MutationPolicy.md#/functions/Route/verify/1/row/3)
- `ProverRoute.Unsupported -> ProverRoute.Function` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Route` ["an exchange compares the order even on a type", row 4](Trulic.Verification.MutationPolicy.md#/functions/Route/verify/1/row/4)
- `ProverRoute.Function -> ProverRoute.Order` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Route` ["an exchange compares the order even on a type", row 5](Trulic.Verification.MutationPolicy.md#/functions/Route/verify/1/row/5)

<a id="/declarations/function/54727941726d4f72646572"></a>

### `private pure TryArmOrder`(moved: `Boolean`, refused: `Boolean`, loss: `Boolean`): `Boolean`

**Rule:** `moved && refused && !loss`

**Verified behaviors:**

- **only retry an unsupported arm exchange** _[verified]_ — listed examples checked
  - <a id="/functions/TryArmOrder/verify/1/row/1"></a>`(moved: true, refused: true, loss: false)` == true _[verified]_ — returned a value
  - <a id="/functions/TryArmOrder/verify/1/row/2"></a>`(moved: false, refused: true, loss: false)` == false _[verified]_ — returned a value
  - <a id="/functions/TryArmOrder/verify/1/row/3"></a>`(moved: true, refused: false, loss: false)` == false _[verified]_ — returned a value
  - <a id="/functions/TryArmOrder/verify/1/row/4"></a>`(moved: true, refused: true, loss: true)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 5 changes · 4 caught by examples · 1 proved equivalent

- `(refused: Boolean, loss: Boolean) -> (loss: Boolean, refused: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.TryArmOrder` ["only retry an unsupported arm exchange", row 1](Trulic.Verification.MutationPolicy.md#/functions/TryArmOrder/verify/1/row/1)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.TryArmOrder` ["only retry an unsupported arm exchange", row 2](Trulic.Verification.MutationPolicy.md#/functions/TryArmOrder/verify/1/row/2), `Trulic.Verification.MutationPolicy.TryArmOrder` ["only retry an unsupported arm exchange", row 3](Trulic.Verification.MutationPolicy.md#/functions/TryArmOrder/verify/1/row/3), `Trulic.Verification.MutationPolicy.TryArmOrder` ["only retry an unsupported arm exchange", row 4](Trulic.Verification.MutationPolicy.md#/functions/TryArmOrder/verify/1/row/4)
- `&& -> ||` (occurrence 2) caught by `Trulic.Verification.MutationPolicy.TryArmOrder` ["only retry an unsupported arm exchange", row 2](Trulic.Verification.MutationPolicy.md#/functions/TryArmOrder/verify/1/row/2), `Trulic.Verification.MutationPolicy.TryArmOrder` ["only retry an unsupported arm exchange", row 3](Trulic.Verification.MutationPolicy.md#/functions/TryArmOrder/verify/1/row/3)
- `!loss -> loss` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.TryArmOrder` ["only retry an unsupported arm exchange", row 1](Trulic.Verification.MutationPolicy.md#/functions/TryArmOrder/verify/1/row/1), `Trulic.Verification.MutationPolicy.TryArmOrder` ["only retry an unsupported arm exchange", row 4](Trulic.Verification.MutationPolicy.md#/functions/TryArmOrder/verify/1/row/4)

<a id="/declarations/function/456c696769626c65"></a>

### `private pure Eligible`(host: `Boolean`, events: `Boolean`, missingBody: `Boolean`, constant: `Boolean`): [Eligibility](Trulic.Verification.MutationPolicy.md#/declarations/enum/456c69676962696c697479)

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (host) {
        return Eligibility.Extern
    }
    if (events) {
        return Eligibility.Events
    }
    if (missingBody) {
        return Eligibility.Bodyless
    }
    return constant ? Eligibility.Constant : Eligibility.Compare
}
```

</details>

**Verified behaviors:**

- **the first obstacle explains the refusal** _[verified]_ — listed examples checked
  - <a id="/functions/Eligible/verify/1/row/1"></a>`(host: true, events: true, missingBody: true, constant: true)` == Eligibility.Extern _[verified]_ — returned a value
  - <a id="/functions/Eligible/verify/1/row/2"></a>`(host: false, events: true, missingBody: true, constant: true)` == Eligibility.Events _[verified]_ — returned a value
  - <a id="/functions/Eligible/verify/1/row/3"></a>`(host: false, events: false, missingBody: true, constant: true)` == Eligibility.Bodyless _[verified]_ — returned a value
  - <a id="/functions/Eligible/verify/1/row/4"></a>`(host: false, events: false, missingBody: false, constant: true)` == Eligibility.Constant _[verified]_ — returned a value
  - <a id="/functions/Eligible/verify/1/row/5"></a>`(host: false, events: false, missingBody: false, constant: false)` == Eligibility.Compare _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 5

**Mutation:** 12 changes · 12 caught by examples

- `(host: Boolean, events: Boolean) -> (events: Boolean, host: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Eligible` ["the first obstacle explains the refusal", row 2](Trulic.Verification.MutationPolicy.md#/functions/Eligible/verify/1/row/2)
- `(events: Boolean, missingBody: Boolean) -> (missingBody: Boolean, events: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Eligible` ["the first obstacle explains the refusal", row 3](Trulic.Verification.MutationPolicy.md#/functions/Eligible/verify/1/row/3)
- `(missingBody: Boolean, constant: Boolean) -> (constant: Boolean, missingBody: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Eligible` ["the first obstacle explains the refusal", row 4](Trulic.Verification.MutationPolicy.md#/functions/Eligible/verify/1/row/4)
- `if (host) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Eligible` ["the first obstacle explains the refusal", row 1](Trulic.Verification.MutationPolicy.md#/functions/Eligible/verify/1/row/1)
- `Eligibility.Extern -> Eligibility.Events` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Eligible` ["the first obstacle explains the refusal", row 1](Trulic.Verification.MutationPolicy.md#/functions/Eligible/verify/1/row/1)
- `if (events) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Eligible` ["the first obstacle explains the refusal", row 2](Trulic.Verification.MutationPolicy.md#/functions/Eligible/verify/1/row/2)
- `Eligibility.Events -> Eligibility.Bodyless` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Eligible` ["the first obstacle explains the refusal", row 2](Trulic.Verification.MutationPolicy.md#/functions/Eligible/verify/1/row/2)
- `if (missingBody) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Eligible` ["the first obstacle explains the refusal", row 3](Trulic.Verification.MutationPolicy.md#/functions/Eligible/verify/1/row/3)
- `Eligibility.Bodyless -> Eligibility.Constant` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Eligible` ["the first obstacle explains the refusal", row 3](Trulic.Verification.MutationPolicy.md#/functions/Eligible/verify/1/row/3)
- `constant ? … -> !constant ? …` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Eligible` ["the first obstacle explains the refusal", row 4](Trulic.Verification.MutationPolicy.md#/functions/Eligible/verify/1/row/4), `Trulic.Verification.MutationPolicy.Eligible` ["the first obstacle explains the refusal", row 5](Trulic.Verification.MutationPolicy.md#/functions/Eligible/verify/1/row/5)
- `Eligibility.Constant -> Eligibility.Compare` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Eligible` ["the first obstacle explains the refusal", row 4](Trulic.Verification.MutationPolicy.md#/functions/Eligible/verify/1/row/4)
- `Eligibility.Compare -> Eligibility.Extern` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.Eligible` ["the first obstacle explains the refusal", row 5](Trulic.Verification.MutationPolicy.md#/functions/Eligible/verify/1/row/5)

<a id="/declarations/function/416674657253616d706c65"></a>

### `private pure AfterSample`(premise: [SamplingPremise](Trulic.Verification.MutationPolicy.md#/declarations/enum/53616d706c696e675072656d697365), difference: `Boolean`, loss: `Boolean`): [SampleAction](Trulic.Verification.MutationPolicy.md#/declarations/enum/53616d706c65416374696f6e)

**Rule:** cases of `premise`

| case | result | shown by |
|---|---|---|
| `Proof` | `loss ? SampleAction.Loss : (difference ? SampleAction.Dispute : SampleAction.KeepProof)` | ["a sample alone cannot prove equivalence", row 1](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/1), ["a sample alone cannot prove equivalence", row 2](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/2), ["a sample alone cannot prove equivalence", row 3](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/3), ["a sample alone cannot prove equivalence", row 4](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/4) |
| `Refusal` | `difference ? SampleAction.UseSample : SampleAction.Unresolved` | ["a sample alone cannot prove equivalence", row 5](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/5), ["a sample alone cannot prove equivalence", row 6](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/6), ["a sample alone cannot prove equivalence", row 7](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/7) |
| `Disproof` | `difference ? SampleAction.UseSample : (loss ? SampleAction.Loss : SampleAction.Refuse)` | ["a sample alone cannot prove equivalence", row 10](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/10), ["a sample alone cannot prove equivalence", row 8](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/8), ["a sample alone cannot prove equivalence", row 9](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/9) |

**Verified behaviors:**

- **a sample alone cannot prove equivalence** _[verified]_ — listed examples checked
  - <a id="/functions/AfterSample/verify/1/row/1"></a>`(SamplingPremise.Proof, difference: false, loss: false)` == SampleAction.KeepProof _[verified]_ — returned a value
  - <a id="/functions/AfterSample/verify/1/row/2"></a>`(SamplingPremise.Proof, difference: true, loss: false)` == SampleAction.Dispute _[verified]_ — returned a value
  - <a id="/functions/AfterSample/verify/1/row/3"></a>`(SamplingPremise.Proof, difference: true, loss: true)` == SampleAction.Loss _[verified]_ — returned a value
  - <a id="/functions/AfterSample/verify/1/row/4"></a>`(SamplingPremise.Proof, difference: false, loss: true)` == SampleAction.Loss _[verified]_ — returned a value
  - <a id="/functions/AfterSample/verify/1/row/5"></a>`(SamplingPremise.Refusal, difference: true, loss: false)` == SampleAction.UseSample _[verified]_ — returned a value
  - <a id="/functions/AfterSample/verify/1/row/6"></a>`(SamplingPremise.Refusal, difference: false, loss: false)` == SampleAction.Unresolved _[verified]_ — returned a value
  - <a id="/functions/AfterSample/verify/1/row/7"></a>`(SamplingPremise.Refusal, difference: false, loss: true)` == SampleAction.Unresolved _[verified]_ — returned a value
  - <a id="/functions/AfterSample/verify/1/row/8"></a>`(SamplingPremise.Disproof, difference: true, loss: false)` == SampleAction.UseSample _[verified]_ — returned a value
  - <a id="/functions/AfterSample/verify/1/row/9"></a>`(SamplingPremise.Disproof, difference: false, loss: true)` == SampleAction.Loss _[verified]_ — returned a value
  - <a id="/functions/AfterSample/verify/1/row/10"></a>`(SamplingPremise.Disproof, difference: false, loss: false)` == SampleAction.Refuse _[verified]_ — returned a value

**Evidence:** 13 outcomes · 13 by rows · CC 8

**Mutation:** 14 changes · 14 caught by examples

- `(difference: Boolean, loss: Boolean) -> (loss: Boolean, difference: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 2](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/2), `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 4](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/4), `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 5](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/5), `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 7](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/7), `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 8](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/8), `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 9](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/9)
- `loss ? … -> !loss ? …` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 1](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/1), `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 2](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/2), `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 3](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/3), `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 4](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/4)
- `SampleAction.Loss -> SampleAction.KeepProof` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 3](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/3), `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 4](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/4)
- `difference ? … -> !difference ? …` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 1](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/1), `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 2](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/2)
- `SampleAction.Dispute -> SampleAction.UseSample` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 2](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/2)
- `SampleAction.KeepProof -> SampleAction.Dispute` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 1](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/1)
- `difference ? … -> !difference ? …` (occurrence 2) caught by `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 5](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/5), `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 6](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/6), `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 7](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/7)
- `SampleAction.UseSample -> SampleAction.Unresolved` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 5](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/5)
- `SampleAction.Unresolved -> SampleAction.Refuse` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 6](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/6), `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 7](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/7)
- `difference ? … -> !difference ? …` (occurrence 3) caught by `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 10](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/10), `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 8](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/8), `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 9](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/9)
- `SampleAction.UseSample -> SampleAction.Unresolved` (occurrence 2) caught by `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 8](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/8)
- `loss ? … -> !loss ? …` (occurrence 2) caught by `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 10](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/10), `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 9](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/9)
- `SampleAction.Loss -> SampleAction.KeepProof` (occurrence 2) caught by `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 9](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/9)
- `SampleAction.Refuse -> SampleAction.Loss` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterSample` ["a sample alone cannot prove equivalence", row 10](Trulic.Verification.MutationPolicy.md#/functions/AfterSample/verify/1/row/10)

<a id="/declarations/function/41667465724d61736b6564496e707574"></a>

### `private pure AfterMaskedInput`(loss: `Boolean`, difference: `Boolean`, input: `Boolean`, agree: `Boolean`, dropped: `Boolean`): [MaskedResult](Trulic.Verification.MutationPolicy.md#/declarations/enum/4d61736b6564526573756c74)

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (loss) {
        return MaskedResult.Loss
    }
    if (difference) {
        return input ? MaskedResult.Difference : MaskedResult.MissingInput
    }
    if (agree) {
        return dropped ? MaskedResult.Agreement : MaskedResult.NoWitness
    }
    return dropped ? MaskedResult.Unresolved : MaskedResult.Inconclusive
}
```

</details>

**Verified behaviors:**

- **a masked edit needs whole-subject evidence** _[verified]_ — listed examples checked
  - <a id="/functions/AfterMaskedInput/verify/1/row/1"></a>`(loss: true, difference: true, input: true, agree: false, dropped: false)` == MaskedResult.Loss _[verified]_ — returned a value
  - <a id="/functions/AfterMaskedInput/verify/1/row/2"></a>`(loss: false, difference: true, input: true, agree: false, dropped: true)` == MaskedResult.Difference _[verified]_ — returned a value
  - <a id="/functions/AfterMaskedInput/verify/1/row/3"></a>`(loss: false, difference: true, input: false, agree: false, dropped: false)` == MaskedResult.MissingInput _[verified]_ — returned a value
  - <a id="/functions/AfterMaskedInput/verify/1/row/4"></a>`(loss: false, difference: false, input: false, agree: true, dropped: true)` == MaskedResult.Agreement _[verified]_ — returned a value
  - <a id="/functions/AfterMaskedInput/verify/1/row/5"></a>`(loss: false, difference: false, input: false, agree: true, dropped: false)` == MaskedResult.NoWitness _[verified]_ — returned a value
  - <a id="/functions/AfterMaskedInput/verify/1/row/6"></a>`(loss: false, difference: false, input: false, agree: false, dropped: true)` == MaskedResult.Unresolved _[verified]_ — returned a value
  - <a id="/functions/AfterMaskedInput/verify/1/row/7"></a>`(loss: false, difference: false, input: false, agree: false, dropped: false)` == MaskedResult.Inconclusive _[verified]_ — returned a value

**Evidence:** 12 outcomes · 12 by rows · CC 7

**Mutation:** 17 changes · 17 caught by examples

- `(loss: Boolean, difference: Boolean) -> (difference: Boolean, loss: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 2](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/2), `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 3](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/3)
- `(difference: Boolean, input: Boolean) -> (input: Boolean, difference: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 3](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/3)
- `(input: Boolean, agree: Boolean) -> (agree: Boolean, input: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 2](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/2), `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 4](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/4), `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 5](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/5)
- `(agree: Boolean, dropped: Boolean) -> (dropped: Boolean, agree: Boolean)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 5](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/5), `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 6](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/6)
- `if (loss) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 1](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/1)
- `MaskedResult.Loss -> MaskedResult.Difference` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 1](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/1)
- `if (difference) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 2](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/2), `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 3](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/3)
- `input ? … -> !input ? …` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 2](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/2), `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 3](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/3)
- `MaskedResult.Difference -> MaskedResult.MissingInput` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 2](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/2)
- `MaskedResult.MissingInput -> MaskedResult.Agreement` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 3](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/3)
- `if (agree) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 4](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/4), `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 5](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/5)
- `dropped ? … -> !dropped ? …` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 4](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/4), `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 5](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/5)
- `MaskedResult.Agreement -> MaskedResult.NoWitness` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 4](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/4)
- `MaskedResult.NoWitness -> MaskedResult.Unresolved` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 5](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/5)
- `dropped ? … -> !dropped ? …` (occurrence 2) caught by `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 6](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/6), `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 7](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/7)
- `MaskedResult.Unresolved -> MaskedResult.Inconclusive` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 6](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/6)
- `MaskedResult.Inconclusive -> MaskedResult.Loss` (occurrence 1) caught by `Trulic.Verification.MutationPolicy.AfterMaskedInput` ["a masked edit needs whole-subject evidence", row 7](Trulic.Verification.MutationPolicy.md#/functions/AfterMaskedInput/verify/1/row/7)

## Verification work

- `Trulic.Verification.MutationPolicy.SignalOf` arguments · routine check · reached the input budget. Population 12 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 10, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.CombineSignals` arguments · routine check · reached the input budget. Population 36 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.Classify` arguments · routine check · reached the input budget. Population 24 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 7, Boundary 2, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.ApplyProofTier` arguments · routine check · reached the input budget. Population 18 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 5, Boundary 5, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.GuidanceForComparison` arguments · routine check · reached the input budget. Population 32 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 7, Boundary 2, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.ApplyEquivalence` arguments · routine check · reached the input budget. Population 36 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 6, Boundary 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.MutateMeasurementLoss` arguments · routine check · reached the input budget. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 7, Boundary 2, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.SurfacesContractDiagnostic` arguments · routine check · reached the input budget. Population 18 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 7, Boundary 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.ExecutedRowReason` arguments · routine check · reached the input budget. Population 16 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 7, Boundary 5, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.ReuseEvidence` arguments · routine check · reached the input budget. Population 16 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 10, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.StopsArmMoves` arguments · routine check · reached the input budget. Population 18 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 10, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.Measures` arguments · routine check · reached the input budget. Population 108 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 6, Boundary 3, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.Plan` arguments · routine check · reached the input budget. Population 36 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.Route` arguments · routine check · reached the input budget. Population 16 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 5, Boundary 5, Draw 2. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.Eligible` arguments · routine check · reached the input budget. Population 16 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 5, Boundary 5, Draw 2. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.AfterSample` arguments · routine check · reached the input budget. Population 12 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 10, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.AfterMaskedInput` arguments · routine check · reached the input budget. Population 32 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 7, Boundary 3, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.ProofFlipDistinguishes` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.ChannelCountsInDenominator` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Trace 1, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.CountsInDenominator` arguments · routine check · checked the full admitted domain. Population 9 before admission. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.OpenExchange` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 4, Enumeration 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.ProgressTallyOf` arguments · routine check · checked the full admitted domain. Population 9 before admission. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.StopComparison` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 3, Enumeration 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.AfterProver` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.MutationPolicy.TryArmOrder` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 4, Enumeration 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 25, failures 0, unresolved 17.
- Inputs from the budget 220. Evaluator calls 220, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 128 outcomes · 128 by rows · CC 97

**Mutation:** 160 changes · 153 caught by examples · 7 proved equivalent

## Trust

No trust entries.

