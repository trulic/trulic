# Module: Trulic.Verification.ProofPolicy

[Source file](../../src/Trulic.Verification/ProofPolicy.trulic)

_Project: `src/Trulic.Verification`_

**Imports:** [Trulic.Verification.VerificationPolicy](Trulic.Verification.VerificationPolicy.md) { CrossCheckFinding }

## Scenarios

- only a complete input can contradict the solver on reachability · `Counterexample` · verified
- a proof needs a reachable assertion · `DomainReplay` · verified
- a landing failure belongs to the landing check · `ProofSample` · verified
- the replay verdict for each explanation · `Verdict` · verified
- a counterexample to emptiness supplies an input · `SearchResult` · verified
- check an unread condition before a fractional witness · `Next` · verified
- preserve operational errors · `RefuseUnread` · verified
- a fractional counterexample needs confirmation · `AfterFraction` · verified
- disagreement takes precedence over missing evidence · `AfterCrossCheck` · verified
- each refusal names its cause · `Reason` · verified
- missing coverage of the assertion differs from an unsupported generator · `MissingEvidence` · verified
- preserve a refusal about a possible defect · `ReportSample` · verified
- a disputed answer precedes a defect · `FindingOf` · verified
- a predicate difference can disappear in the whole result · `ReplayDifference` · verified
- a completed input must reach the assertion · `CompletedDomain` · verified
- do not replace a concrete input that the interpreter cannot judge · `NeedsCompletion` · verified

**Evidence in this build** · source `24082048d634`

- **Build:** passed
- **Examples:** 112 passed ([Counterexample](Trulic.Verification.ProofPolicy.md#/declarations/function/436f756e7465726578616d706c65) 11, [DomainReplay](Trulic.Verification.ProofPolicy.md#/declarations/function/446f6d61696e5265706c6179) 9, [ProofSample](Trulic.Verification.ProofPolicy.md#/declarations/function/50726f6f6653616d706c65) 5, [Verdict](Trulic.Verification.ProofPolicy.md#/declarations/function/56657264696374) 18, [SearchResult](Trulic.Verification.ProofPolicy.md#/declarations/function/536561726368526573756c74) 4, [Next](Trulic.Verification.ProofPolicy.md#/declarations/function/4e657874) 9, [RefuseUnread](Trulic.Verification.ProofPolicy.md#/declarations/function/526566757365556e72656164) 4, [AfterFraction](Trulic.Verification.ProofPolicy.md#/declarations/function/41667465724672616374696f6e) 4, [AfterCrossCheck](Trulic.Verification.ProofPolicy.md#/declarations/function/416674657243726f7373436865636b) 6, [Reason](Trulic.Verification.ProofPolicy.md#/declarations/function/526561736f6e) 9, [MissingEvidence](Trulic.Verification.ProofPolicy.md#/declarations/function/4d697373696e6745766964656e6365) 5, [ReportSample](Trulic.Verification.ProofPolicy.md#/declarations/function/5265706f727453616d706c65) 4, [FindingOf](Trulic.Verification.ProofPolicy.md#/declarations/function/46696e64696e674f66) 4, [ReplayDifference](Trulic.Verification.ProofPolicy.md#/declarations/function/5265706c6179446966666572656e6365) 9, [CompletedDomain](Trulic.Verification.ProofPolicy.md#/declarations/function/436f6d706c65746564446f6d61696e) 6, [NeedsCompletion](Trulic.Verification.ProofPolicy.md#/declarations/function/4e65656473436f6d706c6574696f6e) 5)
- **Claims about all inputs:** none
- **Outcomes:** 112 of 112 with passing evidence (112 by examples: [Counterexample](Trulic.Verification.ProofPolicy.md#/declarations/function/436f756e7465726578616d706c65) 16, [DomainReplay](Trulic.Verification.ProofPolicy.md#/declarations/function/446f6d61696e5265706c6179) 12, [ProofSample](Trulic.Verification.ProofPolicy.md#/declarations/function/50726f6f6653616d706c65) 5, [Verdict](Trulic.Verification.ProofPolicy.md#/declarations/function/56657264696374) 11, [SearchResult](Trulic.Verification.ProofPolicy.md#/declarations/function/536561726368526573756c74) 3, [Next](Trulic.Verification.ProofPolicy.md#/declarations/function/4e657874) 16, [AfterFraction](Trulic.Verification.ProofPolicy.md#/declarations/function/41667465724672616374696f6e) 6, [AfterCrossCheck](Trulic.Verification.ProofPolicy.md#/declarations/function/416674657243726f7373436865636b) 12, [Reason](Trulic.Verification.ProofPolicy.md#/declarations/function/526561736f6e) 8, [ReportSample](Trulic.Verification.ProofPolicy.md#/declarations/function/5265706f727453616d706c65) 6, [FindingOf](Trulic.Verification.ProofPolicy.md#/declarations/function/46696e64696e674f66) 6, [ReplayDifference](Trulic.Verification.ProofPolicy.md#/declarations/function/5265706c6179446966666572656e6365) 8, [CompletedDomain](Trulic.Verification.ProofPolicy.md#/declarations/function/436f6d706c65746564446f6d61696e) 3)
- **Would we notice a change?** [144 changes](Trulic.Verification.ProofPolicy.md#/evidence) · 141 detected · 3 equivalent
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/5265706c61794b696e64"></a>

### `private enum ReplayKind`

| Member | Value | Wire string |
|---|---|---|
| `Falsified` | 0 | `Falsified` |
| `Held` | 1 | `Held` |
| `OutsideDomain` | 2 | `OutsideDomain` |
| `Unreached` | 3 | `Unreached` |
| `LandingThrew` | 4 | `LandingThrew` |
| `Unknown` | 5 | `Unknown` |

<a id="/declarations/enum/5265706c61794465636973696f6e"></a>

### `private enum ReplayDecision`

| Member | Value | Wire string |
|---|---|---|
| `Loss` | 0 | `Loss` |
| `ConfirmFailure` | 1 | `ConfirmFailure` |
| `DisputeFailure` | 2 | `DisputeFailure` |
| `RejectUnread` | 3 | `RejectUnread` |
| `DisputeDomain` | 4 | `DisputeDomain` |
| `DisputeRows` | 5 | `DisputeRows` |
| `FreeOutside` | 6 | `FreeOutside` |
| `FreeRejected` | 7 | `FreeRejected` |
| `Landing` | 8 | `Landing` |
| `CannotRun` | 9 | `CannotRun` |
| `ConfirmInput` | 10 | `ConfirmInput` |
| `DisputeProof` | 11 | `DisputeProof` |
| `DisputeInput` | 12 | `DisputeInput` |
| `DisputeAssertion` | 13 | `DisputeAssertion` |
| `CannotJudge` | 14 | `CannotJudge` |
| `ConfirmSample` | 15 | `ConfirmSample` |
| `DisputeSample` | 16 | `DisputeSample` |
| `NoSample` | 17 | `NoSample` |

<a id="/declarations/enum/53616d706c654f7574636f6d65"></a>

### `private enum SampleOutcome`

| Member | Value | Wire string |
|---|---|---|
| `Verified` | 0 | `Verified` |
| `Failed` | 1 | `Failed` |
| `Unverified` | 2 | `Unverified` |
| `Refused` | 3 | `Refused` |

<a id="/declarations/enum/5265706c617956657264696374"></a>

### `private enum ReplayVerdict`

| Member | Value | Wire string |
|---|---|---|
| `Confirmed` | 0 | `Confirmed` |
| `Disputed` | 1 | `Disputed` |
| `NotRun` | 2 | `NotRun` |

<a id="/declarations/enum/446973636861726765"></a>

### `private enum Discharge`

| Member | Value | Wire string |
|---|---|---|
| `Verified` | 0 | `Verified` |
| `Failed` | 1 | `Failed` |
| `Refused` | 2 | `Refused` |
| `Unverified` | 3 | `Unverified` |

<a id="/declarations/enum/446f6d61696e"></a>

### `private enum Domain`

| Member | Value | Wire string |
|---|---|---|
| `Input` | 0 | `Input` |
| `Empty` | 1 | `Empty` |
| `Unknown` | 2 | `Unknown` |

<a id="/declarations/enum/53746570"></a>

### `private enum Step`

| Member | Value | Wire string |
|---|---|---|
| `Verified` | 0 | `Verified` |
| `Failed` | 1 | `Failed` |
| `Refused` | 2 | `Refused` |
| `Unverified` | 3 | `Unverified` |
| `CheckUnread` | 4 | `CheckUnread` |
| `CheckFraction` | 5 | `CheckFraction` |
| `CheckDefect` | 6 | `CheckDefect` |

<a id="/declarations/enum/4672616374696f6e526573756c74"></a>

### `private enum FractionResult`

| Member | Value | Wire string |
|---|---|---|
| `Confirmed` | 0 | `Confirmed` |
| `UseReason` | 1 | `UseReason` |
| `Disagreement` | 2 | `Disagreement` |
| `Incomplete` | 3 | `Incomplete` |

<a id="/declarations/enum/436f7272656374696f6e"></a>

### `private enum Correction`

| Member | Value | Wire string |
|---|---|---|
| `Keep` | 0 | `Keep` |
| `UnverifiedEmpty` | 1 | `UnverifiedEmpty` |
| `UnverifiedLoss` | 2 | `UnverifiedLoss` |
| `FailDisputedProof` | 3 | `FailDisputedProof` |
| `UnverifiedDispute` | 4 | `UnverifiedDispute` |

<a id="/declarations/enum/4465636c696e65"></a>

### `private enum Decline`

| Member | Value | Wire string |
|---|---|---|
| `Absent` | 0 | `Absent` |
| `ExternTarget` | 1 | `ExternTarget` |
| `BodylessTarget` | 2 | `BodylessTarget` |
| `BindingDomain` | 3 | `BindingDomain` |
| `NoSampleReached` | 4 | `NoSampleReached` |
| `AssertionUnreached` | 5 | `AssertionUnreached` |

<a id="/declarations/enum/53616d706c65526561736f6e"></a>

### `private enum SampleReason`

| Member | Value | Wire string |
|---|---|---|
| `NoFailure` | 0 | `NoFailure` |
| `ProofDisproven` | 1 | `ProofDisproven` |
| `DischargeDeferred` | 2 | `DischargeDeferred` |
| `ExternTaint` | 3 | `ExternTaint` |
| `OutOfModuleCall` | 4 | `OutOfModuleCall` |
| `MissingDecline` | 5 | `MissingDecline` |

<a id="/declarations/enum/53616d706c655265706f7274"></a>

### `private enum SampleReport`

| Member | Value | Wire string |
|---|---|---|
| `Failure` | 0 | `Failure` |
| `FailureWithRefusal` | 1 | `FailureWithRefusal` |
| `Held` | 2 | `Held` |
| `NoAnswer` | 3 | `NoAnswer` |

<a id="/declarations/enum/5769746e657373536f75726365"></a>

### `private enum WitnessSource`

| Member | Value | Wire string |
|---|---|---|
| `Subject` | 0 | `Subject` |
| `Predicate` | 1 | `Predicate` |
| `Order` | 2 | `Order` |

<a id="/declarations/enum/5769746e657373416374696f6e"></a>

### `private enum WitnessAction`

| Member | Value | Wire string |
|---|---|---|
| `Difference` | 0 | `Difference` |
| `DisputeOutside` | 1 | `DisputeOutside` |
| `DisputeAgreement` | 2 | `DisputeAgreement` |
| `Sample` | 3 | `Sample` |
| `Masked` | 4 | `Masked` |

<a id="/declarations/enum/436f6d706c6574696f6e"></a>

### `private enum Completion`

| Member | Value | Wire string |
|---|---|---|
| `Confirm` | 0 | `Confirm` |
| `Dispute` | 1 | `Dispute` |
| `Incomplete` | 2 | `Incomplete` |

<a id="/declarations/function/436f756e7465726578616d706c65"></a>

### `private pure Counterexample`(replay: [ReplayKind](Trulic.Verification.ProofPolicy.md#/declarations/enum/5265706c61794b696e64), complete: `Boolean`, unread: `Boolean`, loss: `Boolean`): [ReplayDecision](Trulic.Verification.ProofPolicy.md#/declarations/enum/5265706c61794465636973696f6e)

**Rule:** conditional

loss is true (`loss`) — shown by ["only a complete input can contradict the solver on reachability", row 2](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/2):

`ReplayDecision.Loss`

loss is false — shown by ["only a complete input can contradict the solver on reachability", row 1](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/1), ["only a complete input can contradict the solver on reachability", row 10](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/10), ["only a complete input can contradict the solver on reachability", row 11](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/11), ["only a complete input can contradict the solver on reachability", row 3](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/3), ["only a complete input can contradict the solver on reachability", row 4](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/4), ["only a complete input can contradict the solver on reachability", row 5](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/5), ["only a complete input can contradict the solver on reachability", row 6](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/6), ["only a complete input can contradict the solver on reachability", row 7](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/7), ["only a complete input can contradict the solver on reachability", row 8](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/8), ["only a complete input can contradict the solver on reachability", row 9](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/9):

```trulic
match replay {
    Falsified => ReplayDecision.ConfirmFailure
    Held => ReplayDecision.DisputeFailure
    OutsideDomain => unread ? ReplayDecision.RejectUnread : (complete ? ReplayDecision.DisputeDomain : ReplayDecision.FreeOutside)
    Unreached => unread ? ReplayDecision.RejectUnread : (complete ? ReplayDecision.DisputeRows : ReplayDecision.FreeRejected)
    LandingThrew => ReplayDecision.Landing
    Unknown => ReplayDecision.CannotRun
}
```

**Verified behaviors:**

- **only a complete input can contradict the solver on reachability** _[verified]_ — listed examples checked
  - <a id="/functions/Counterexample/verify/1/row/1"></a>`(ReplayKind.Falsified, complete: false, unread: true, loss: false)` == ReplayDecision.ConfirmFailure _[verified]_ — returned a value
  - <a id="/functions/Counterexample/verify/1/row/2"></a>`(ReplayKind.Falsified, complete: true, unread: false, loss: true)` == ReplayDecision.Loss _[verified]_ — returned a value
  - <a id="/functions/Counterexample/verify/1/row/3"></a>`(ReplayKind.Held, complete: true, unread: false, loss: false)` == ReplayDecision.DisputeFailure _[verified]_ — returned a value
  - <a id="/functions/Counterexample/verify/1/row/4"></a>`(ReplayKind.OutsideDomain, complete: true, unread: true, loss: false)` == ReplayDecision.RejectUnread _[verified]_ — returned a value
  - <a id="/functions/Counterexample/verify/1/row/5"></a>`(ReplayKind.OutsideDomain, complete: true, unread: false, loss: false)` == ReplayDecision.DisputeDomain _[verified]_ — returned a value
  - <a id="/functions/Counterexample/verify/1/row/6"></a>`(ReplayKind.OutsideDomain, complete: false, unread: false, loss: false)` == ReplayDecision.FreeOutside _[verified]_ — returned a value
  - <a id="/functions/Counterexample/verify/1/row/7"></a>`(ReplayKind.Unreached, complete: true, unread: true, loss: false)` == ReplayDecision.RejectUnread _[verified]_ — returned a value
  - <a id="/functions/Counterexample/verify/1/row/8"></a>`(ReplayKind.Unreached, complete: true, unread: false, loss: false)` == ReplayDecision.DisputeRows _[verified]_ — returned a value
  - <a id="/functions/Counterexample/verify/1/row/9"></a>`(ReplayKind.Unreached, complete: false, unread: false, loss: false)` == ReplayDecision.FreeRejected _[verified]_ — returned a value
  - <a id="/functions/Counterexample/verify/1/row/10"></a>`(ReplayKind.LandingThrew, complete: false, unread: false, loss: false)` == ReplayDecision.Landing _[verified]_ — returned a value
  - <a id="/functions/Counterexample/verify/1/row/11"></a>`(ReplayKind.Unknown, complete: true, unread: false, loss: false)` == ReplayDecision.CannotRun _[verified]_ — returned a value

**Evidence:** 16 outcomes · 16 by rows · CC 11

**Mutation:** 18 changes · 18 caught by examples

- `(complete: Boolean, unread: Boolean) -> (unread: Boolean, complete: Boolean)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 5](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/5), `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 8](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/8)
- `(unread: Boolean, loss: Boolean) -> (loss: Boolean, unread: Boolean)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 1](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/1), `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 2](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/2), `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 4](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/4), `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 7](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/7)
- `if (loss) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 2](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/2)
- `ReplayDecision.Loss -> ReplayDecision.ConfirmFailure` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 2](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/2)
- `ReplayDecision.ConfirmFailure -> ReplayDecision.DisputeFailure` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 1](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/1)
- `ReplayDecision.DisputeFailure -> ReplayDecision.RejectUnread` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 3](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/3)
- `unread ? … -> !unread ? …` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 4](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/4), `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 5](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/5), `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 6](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/6)
- `ReplayDecision.RejectUnread -> ReplayDecision.DisputeDomain` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 4](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/4)
- `complete ? … -> !complete ? …` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 5](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/5), `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 6](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/6)
- `ReplayDecision.DisputeDomain -> ReplayDecision.DisputeRows` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 5](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/5)
- `ReplayDecision.FreeOutside -> ReplayDecision.FreeRejected` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 6](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/6)
- `unread ? … -> !unread ? …` (occurrence 2) caught by `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 7](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/7), `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 8](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/8), `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 9](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/9)
- `ReplayDecision.RejectUnread -> ReplayDecision.DisputeDomain` (occurrence 2) caught by `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 7](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/7)
- `complete ? … -> !complete ? …` (occurrence 2) caught by `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 8](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/8), `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 9](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/9)
- `ReplayDecision.DisputeRows -> ReplayDecision.FreeOutside` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 8](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/8)
- `ReplayDecision.FreeRejected -> ReplayDecision.Landing` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 9](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/9)
- `ReplayDecision.Landing -> ReplayDecision.CannotRun` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 10](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/10)
- `ReplayDecision.CannotRun -> ReplayDecision.ConfirmInput` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Counterexample` ["only a complete input can contradict the solver on reachability", row 11](Trulic.Verification.ProofPolicy.md#/functions/Counterexample/verify/1/row/11)

<a id="/declarations/function/446f6d61696e5265706c6179"></a>

### `private pure DomainReplay`(replay: [ReplayKind](Trulic.Verification.ProofPolicy.md#/declarations/enum/5265706c61794b696e64), complete: `Boolean`, loss: `Boolean`): [ReplayDecision](Trulic.Verification.ProofPolicy.md#/declarations/enum/5265706c61794465636973696f6e)

**Rule:** conditional

loss is true (`loss`) — shown by ["a proof needs a reachable assertion", row 2](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/2):

`ReplayDecision.Loss`

loss is false — shown by ["a proof needs a reachable assertion", row 1](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/1), ["a proof needs a reachable assertion", row 3](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/3), ["a proof needs a reachable assertion", row 4](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/4), ["a proof needs a reachable assertion", row 5](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/5), ["a proof needs a reachable assertion", row 6](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/6), ["a proof needs a reachable assertion", row 7](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/7), ["a proof needs a reachable assertion", row 8](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/8), ["a proof needs a reachable assertion", row 9](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/9):

```trulic
match replay {
    Held => ReplayDecision.ConfirmInput
    Falsified => ReplayDecision.DisputeProof
    OutsideDomain => complete ? ReplayDecision.DisputeInput : ReplayDecision.CannotJudge
    Unreached => complete ? ReplayDecision.DisputeAssertion : ReplayDecision.CannotJudge
    LandingThrew => ReplayDecision.Landing
    Unknown => ReplayDecision.CannotJudge
}
```

**Verified behaviors:**

- **a proof needs a reachable assertion** _[verified]_ — listed examples checked
  - <a id="/functions/DomainReplay/verify/1/row/1"></a>`(ReplayKind.Held, complete: true, loss: false)` == ReplayDecision.ConfirmInput _[verified]_ — returned a value
  - <a id="/functions/DomainReplay/verify/1/row/2"></a>`(ReplayKind.Held, complete: true, loss: true)` == ReplayDecision.Loss _[verified]_ — returned a value
  - <a id="/functions/DomainReplay/verify/1/row/3"></a>`(ReplayKind.Falsified, complete: false, loss: false)` == ReplayDecision.DisputeProof _[verified]_ — returned a value
  - <a id="/functions/DomainReplay/verify/1/row/4"></a>`(ReplayKind.OutsideDomain, complete: true, loss: false)` == ReplayDecision.DisputeInput _[verified]_ — returned a value
  - <a id="/functions/DomainReplay/verify/1/row/5"></a>`(ReplayKind.OutsideDomain, complete: false, loss: false)` == ReplayDecision.CannotJudge _[verified]_ — returned a value
  - <a id="/functions/DomainReplay/verify/1/row/6"></a>`(ReplayKind.Unreached, complete: true, loss: false)` == ReplayDecision.DisputeAssertion _[verified]_ — returned a value
  - <a id="/functions/DomainReplay/verify/1/row/7"></a>`(ReplayKind.Unreached, complete: false, loss: false)` == ReplayDecision.CannotJudge _[verified]_ — returned a value
  - <a id="/functions/DomainReplay/verify/1/row/8"></a>`(ReplayKind.LandingThrew, complete: false, loss: false)` == ReplayDecision.Landing _[verified]_ — returned a value
  - <a id="/functions/DomainReplay/verify/1/row/9"></a>`(ReplayKind.Unknown, complete: true, loss: false)` == ReplayDecision.CannotJudge _[verified]_ — returned a value

**Evidence:** 12 outcomes · 12 by rows · CC 9

**Mutation:** 13 changes · 13 caught by examples

- `(complete: Boolean, loss: Boolean) -> (loss: Boolean, complete: Boolean)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.DomainReplay` ["a proof needs a reachable assertion", row 1](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/1), `Trulic.Verification.ProofPolicy.DomainReplay` ["a proof needs a reachable assertion", row 4](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/4), `Trulic.Verification.ProofPolicy.DomainReplay` ["a proof needs a reachable assertion", row 6](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/6), `Trulic.Verification.ProofPolicy.DomainReplay` ["a proof needs a reachable assertion", row 9](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/9)
- `if (loss) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.DomainReplay` ["a proof needs a reachable assertion", row 2](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/2)
- `ReplayDecision.Loss -> ReplayDecision.ConfirmFailure` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.DomainReplay` ["a proof needs a reachable assertion", row 2](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/2)
- `ReplayDecision.ConfirmInput -> ReplayDecision.DisputeProof` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.DomainReplay` ["a proof needs a reachable assertion", row 1](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/1)
- `ReplayDecision.DisputeProof -> ReplayDecision.DisputeInput` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.DomainReplay` ["a proof needs a reachable assertion", row 3](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/3)
- `complete ? … -> !complete ? …` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.DomainReplay` ["a proof needs a reachable assertion", row 4](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/4), `Trulic.Verification.ProofPolicy.DomainReplay` ["a proof needs a reachable assertion", row 5](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/5)
- `ReplayDecision.DisputeInput -> ReplayDecision.DisputeAssertion` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.DomainReplay` ["a proof needs a reachable assertion", row 4](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/4)
- `ReplayDecision.CannotJudge -> ReplayDecision.ConfirmSample` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.DomainReplay` ["a proof needs a reachable assertion", row 5](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/5)
- `complete ? … -> !complete ? …` (occurrence 2) caught by `Trulic.Verification.ProofPolicy.DomainReplay` ["a proof needs a reachable assertion", row 6](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/6), `Trulic.Verification.ProofPolicy.DomainReplay` ["a proof needs a reachable assertion", row 7](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/7)
- `ReplayDecision.DisputeAssertion -> ReplayDecision.CannotJudge` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.DomainReplay` ["a proof needs a reachable assertion", row 6](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/6)
- `ReplayDecision.CannotJudge -> ReplayDecision.ConfirmSample` (occurrence 2) caught by `Trulic.Verification.ProofPolicy.DomainReplay` ["a proof needs a reachable assertion", row 7](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/7)
- `ReplayDecision.Landing -> ReplayDecision.CannotRun` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.DomainReplay` ["a proof needs a reachable assertion", row 8](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/8)
- `ReplayDecision.CannotJudge -> ReplayDecision.ConfirmSample` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.DomainReplay` ["a proof needs a reachable assertion", row 9](Trulic.Verification.ProofPolicy.md#/functions/DomainReplay/verify/1/row/9)

<a id="/declarations/function/50726f6f6653616d706c65"></a>

### `private pure ProofSample`(outcome: [SampleOutcome](Trulic.Verification.ProofPolicy.md#/declarations/enum/53616d706c654f7574636f6d65), landingThrew: `Boolean`): [ReplayDecision](Trulic.Verification.ProofPolicy.md#/declarations/enum/5265706c61794465636973696f6e)

**Rule:** cases of `outcome`

| case | result | shown by |
|---|---|---|
| `Verified` | `ReplayDecision.ConfirmSample` | ["a landing failure belongs to the landing check", row 1](Trulic.Verification.ProofPolicy.md#/functions/ProofSample/verify/1/row/1) |
| `Failed` | `landingThrew ? ReplayDecision.Landing : ReplayDecision.DisputeSample` | ["a landing failure belongs to the landing check", row 2](Trulic.Verification.ProofPolicy.md#/functions/ProofSample/verify/1/row/2), ["a landing failure belongs to the landing check", row 3](Trulic.Verification.ProofPolicy.md#/functions/ProofSample/verify/1/row/3) |
| `_` | `ReplayDecision.NoSample` | ["a landing failure belongs to the landing check", row 4](Trulic.Verification.ProofPolicy.md#/functions/ProofSample/verify/1/row/4), ["a landing failure belongs to the landing check", row 5](Trulic.Verification.ProofPolicy.md#/functions/ProofSample/verify/1/row/5) |

**Verified behaviors:**

- **a landing failure belongs to the landing check** _[verified]_ — listed examples checked
  - <a id="/functions/ProofSample/verify/1/row/1"></a>`(SampleOutcome.Verified, false)` == ReplayDecision.ConfirmSample _[verified]_ — returned a value
  - <a id="/functions/ProofSample/verify/1/row/2"></a>`(SampleOutcome.Failed, true)` == ReplayDecision.Landing _[verified]_ — returned a value
  - <a id="/functions/ProofSample/verify/1/row/3"></a>`(SampleOutcome.Failed, false)` == ReplayDecision.DisputeSample _[verified]_ — returned a value
  - <a id="/functions/ProofSample/verify/1/row/4"></a>`(SampleOutcome.Unverified, false)` == ReplayDecision.NoSample _[verified]_ — returned a value
  - <a id="/functions/ProofSample/verify/1/row/5"></a>`(SampleOutcome.Refused, false)` == ReplayDecision.NoSample _[verified]_ — returned a value

**Evidence:** 5 outcomes · 5 by rows · CC 4

**Mutation:** 5 changes · 5 caught by examples

- `ReplayDecision.ConfirmSample -> ReplayDecision.DisputeSample` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ProofSample` ["a landing failure belongs to the landing check", row 1](Trulic.Verification.ProofPolicy.md#/functions/ProofSample/verify/1/row/1)
- `landingThrew ? … -> !landingThrew ? …` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ProofSample` ["a landing failure belongs to the landing check", row 2](Trulic.Verification.ProofPolicy.md#/functions/ProofSample/verify/1/row/2), `Trulic.Verification.ProofPolicy.ProofSample` ["a landing failure belongs to the landing check", row 3](Trulic.Verification.ProofPolicy.md#/functions/ProofSample/verify/1/row/3)
- `ReplayDecision.Landing -> ReplayDecision.CannotRun` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ProofSample` ["a landing failure belongs to the landing check", row 2](Trulic.Verification.ProofPolicy.md#/functions/ProofSample/verify/1/row/2)
- `ReplayDecision.DisputeSample -> ReplayDecision.NoSample` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ProofSample` ["a landing failure belongs to the landing check", row 3](Trulic.Verification.ProofPolicy.md#/functions/ProofSample/verify/1/row/3)
- `ReplayDecision.NoSample -> ReplayDecision.Loss` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ProofSample` ["a landing failure belongs to the landing check", row 4](Trulic.Verification.ProofPolicy.md#/functions/ProofSample/verify/1/row/4), `Trulic.Verification.ProofPolicy.ProofSample` ["a landing failure belongs to the landing check", row 5](Trulic.Verification.ProofPolicy.md#/functions/ProofSample/verify/1/row/5)

<a id="/declarations/function/56657264696374"></a>

### `private pure Verdict`(decision: [ReplayDecision](Trulic.Verification.ProofPolicy.md#/declarations/enum/5265706c61794465636973696f6e)): [ReplayVerdict](Trulic.Verification.ProofPolicy.md#/declarations/enum/5265706c617956657264696374)

**Rule:** cases of `decision`

| case | result | shown by |
|---|---|---|
| `ConfirmFailure` | `ReplayVerdict.Confirmed` | ["the replay verdict for each explanation", row 2](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/2) |
| `ConfirmInput` | `ReplayVerdict.Confirmed` | ["the replay verdict for each explanation", row 11](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/11) |
| `ConfirmSample` | `ReplayVerdict.Confirmed` | ["the replay verdict for each explanation", row 16](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/16) |
| `DisputeFailure` | `ReplayVerdict.Disputed` | ["the replay verdict for each explanation", row 3](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/3) |
| `DisputeDomain` | `ReplayVerdict.Disputed` | ["the replay verdict for each explanation", row 5](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/5) |
| `DisputeRows` | `ReplayVerdict.Disputed` | ["the replay verdict for each explanation", row 6](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/6) |
| `DisputeProof` | `ReplayVerdict.Disputed` | ["the replay verdict for each explanation", row 12](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/12) |
| `DisputeInput` | `ReplayVerdict.Disputed` | ["the replay verdict for each explanation", row 13](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/13) |
| `DisputeAssertion` | `ReplayVerdict.Disputed` | ["the replay verdict for each explanation", row 14](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/14) |
| `DisputeSample` | `ReplayVerdict.Disputed` | ["the replay verdict for each explanation", row 17](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/17) |
| `_` | `ReplayVerdict.NotRun` | ["the replay verdict for each explanation", row 1](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/1), ["the replay verdict for each explanation", row 10](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/10), ["the replay verdict for each explanation", row 15](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/15), ["the replay verdict for each explanation", row 18](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/18), ["the replay verdict for each explanation", row 4](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/4), ["the replay verdict for each explanation", row 7](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/7), ["the replay verdict for each explanation", row 8](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/8), ["the replay verdict for each explanation", row 9](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/9) |

**Verified behaviors:**

- **the replay verdict for each explanation** _[verified]_ — listed examples checked
  - <a id="/functions/Verdict/verify/1/row/1"></a>`ReplayDecision.Loss` == ReplayVerdict.NotRun _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/2"></a>`ReplayDecision.ConfirmFailure` == ReplayVerdict.Confirmed _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/3"></a>`ReplayDecision.DisputeFailure` == ReplayVerdict.Disputed _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/4"></a>`ReplayDecision.RejectUnread` == ReplayVerdict.NotRun _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/5"></a>`ReplayDecision.DisputeDomain` == ReplayVerdict.Disputed _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/6"></a>`ReplayDecision.DisputeRows` == ReplayVerdict.Disputed _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/7"></a>`ReplayDecision.FreeOutside` == ReplayVerdict.NotRun _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/8"></a>`ReplayDecision.FreeRejected` == ReplayVerdict.NotRun _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/9"></a>`ReplayDecision.Landing` == ReplayVerdict.NotRun _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/10"></a>`ReplayDecision.CannotRun` == ReplayVerdict.NotRun _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/11"></a>`ReplayDecision.ConfirmInput` == ReplayVerdict.Confirmed _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/12"></a>`ReplayDecision.DisputeProof` == ReplayVerdict.Disputed _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/13"></a>`ReplayDecision.DisputeInput` == ReplayVerdict.Disputed _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/14"></a>`ReplayDecision.DisputeAssertion` == ReplayVerdict.Disputed _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/15"></a>`ReplayDecision.CannotJudge` == ReplayVerdict.NotRun _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/16"></a>`ReplayDecision.ConfirmSample` == ReplayVerdict.Confirmed _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/17"></a>`ReplayDecision.DisputeSample` == ReplayVerdict.Disputed _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/18"></a>`ReplayDecision.NoSample` == ReplayVerdict.NotRun _[verified]_ — returned a value

**Evidence:** 11 outcomes · 11 by rows · CC 11

**Mutation:** 11 changes · 11 caught by examples

- `ReplayVerdict.Confirmed -> ReplayVerdict.Disputed` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Verdict` ["the replay verdict for each explanation", row 2](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/2)
- `ReplayVerdict.Confirmed -> ReplayVerdict.Disputed` (occurrence 2) caught by `Trulic.Verification.ProofPolicy.Verdict` ["the replay verdict for each explanation", row 11](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/11)
- `ReplayVerdict.Confirmed -> ReplayVerdict.Disputed` (occurrence 3) caught by `Trulic.Verification.ProofPolicy.Verdict` ["the replay verdict for each explanation", row 16](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/16)
- `ReplayVerdict.Disputed -> ReplayVerdict.NotRun` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Verdict` ["the replay verdict for each explanation", row 3](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/3)
- `ReplayVerdict.Disputed -> ReplayVerdict.NotRun` (occurrence 2) caught by `Trulic.Verification.ProofPolicy.Verdict` ["the replay verdict for each explanation", row 5](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/5)
- `ReplayVerdict.Disputed -> ReplayVerdict.NotRun` (occurrence 3) caught by `Trulic.Verification.ProofPolicy.Verdict` ["the replay verdict for each explanation", row 6](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/6)
- `ReplayVerdict.Disputed -> ReplayVerdict.NotRun` (occurrence 4) caught by `Trulic.Verification.ProofPolicy.Verdict` ["the replay verdict for each explanation", row 12](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/12)
- `ReplayVerdict.Disputed -> ReplayVerdict.NotRun` (occurrence 5) caught by `Trulic.Verification.ProofPolicy.Verdict` ["the replay verdict for each explanation", row 13](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/13)
- `ReplayVerdict.Disputed -> ReplayVerdict.NotRun` (occurrence 6) caught by `Trulic.Verification.ProofPolicy.Verdict` ["the replay verdict for each explanation", row 14](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/14)
- `ReplayVerdict.Disputed -> ReplayVerdict.NotRun` (occurrence 7) caught by `Trulic.Verification.ProofPolicy.Verdict` ["the replay verdict for each explanation", row 17](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/17)
- `ReplayVerdict.NotRun -> ReplayVerdict.Confirmed` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Verdict` ["the replay verdict for each explanation", row 1](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/1), `Trulic.Verification.ProofPolicy.Verdict` ["the replay verdict for each explanation", row 10](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/10), `Trulic.Verification.ProofPolicy.Verdict` ["the replay verdict for each explanation", row 15](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/15), `Trulic.Verification.ProofPolicy.Verdict` ["the replay verdict for each explanation", row 18](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/18), `Trulic.Verification.ProofPolicy.Verdict` ["the replay verdict for each explanation", row 4](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/4), `Trulic.Verification.ProofPolicy.Verdict` ["the replay verdict for each explanation", row 7](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/7), `Trulic.Verification.ProofPolicy.Verdict` ["the replay verdict for each explanation", row 8](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/8), `Trulic.Verification.ProofPolicy.Verdict` ["the replay verdict for each explanation", row 9](Trulic.Verification.ProofPolicy.md#/functions/Verdict/verify/1/row/9)

<a id="/declarations/function/536561726368526573756c74"></a>

### `private pure SearchResult`(status: [Discharge](Trulic.Verification.ProofPolicy.md#/declarations/enum/446973636861726765)): [Domain](Trulic.Verification.ProofPolicy.md#/declarations/enum/446f6d61696e)

**Rule:** cases of `status`

| case | result | shown by |
|---|---|---|
| `Failed` | `Domain.Input` | ["a counterexample to emptiness supplies an input", row 2](Trulic.Verification.ProofPolicy.md#/functions/SearchResult/verify/1/row/2) |
| `Verified` | `Domain.Empty` | ["a counterexample to emptiness supplies an input", row 1](Trulic.Verification.ProofPolicy.md#/functions/SearchResult/verify/1/row/1) |
| `_` | `Domain.Unknown` | ["a counterexample to emptiness supplies an input", row 3](Trulic.Verification.ProofPolicy.md#/functions/SearchResult/verify/1/row/3), ["a counterexample to emptiness supplies an input", row 4](Trulic.Verification.ProofPolicy.md#/functions/SearchResult/verify/1/row/4) |

**Verified behaviors:**

- **a counterexample to emptiness supplies an input** _[verified]_ — listed examples checked
  - <a id="/functions/SearchResult/verify/1/row/1"></a>`Discharge.Verified` == Domain.Empty _[verified]_ — returned a value
  - <a id="/functions/SearchResult/verify/1/row/2"></a>`Discharge.Failed` == Domain.Input _[verified]_ — returned a value
  - <a id="/functions/SearchResult/verify/1/row/3"></a>`Discharge.Refused` == Domain.Unknown _[verified]_ — returned a value
  - <a id="/functions/SearchResult/verify/1/row/4"></a>`Discharge.Unverified` == Domain.Unknown _[verified]_ — returned a value

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 3 changes · 3 caught by examples

- `Domain.Input -> Domain.Empty` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.SearchResult` ["a counterexample to emptiness supplies an input", row 2](Trulic.Verification.ProofPolicy.md#/functions/SearchResult/verify/1/row/2)
- `Domain.Empty -> Domain.Unknown` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.SearchResult` ["a counterexample to emptiness supplies an input", row 1](Trulic.Verification.ProofPolicy.md#/functions/SearchResult/verify/1/row/1)
- `Domain.Unknown -> Domain.Input` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.SearchResult` ["a counterexample to emptiness supplies an input", row 3](Trulic.Verification.ProofPolicy.md#/functions/SearchResult/verify/1/row/3), `Trulic.Verification.ProofPolicy.SearchResult` ["a counterexample to emptiness supplies an input", row 4](Trulic.Verification.ProofPolicy.md#/functions/SearchResult/verify/1/row/4)

<a id="/declarations/function/4e657874"></a>

### `private pure Next`(status: [Discharge](Trulic.Verification.ProofPolicy.md#/declarations/enum/446973636861726765), comparing: `Boolean`, unread: `Boolean`, fractional: `Boolean`, defect: `Boolean`): [Step](Trulic.Verification.ProofPolicy.md#/declarations/enum/53746570)

**Rule:** cases of `status`

| case | result | shown by |
|---|---|---|
| `Verified` | `Step.Verified` | ["check an unread condition before a fractional witness", row 1](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/1) |
| `Failed` | `comparing ? Step.Failed : (unread ? Step.CheckUnread : (fractional ? Step.CheckFraction : Step.Failed))` | ["check an unread condition before a fractional witness", row 2](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/2), ["check an unread condition before a fractional witness", row 3](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/3), ["check an unread condition before a fractional witness", row 4](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/4), ["check an unread condition before a fractional witness", row 5](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/5) |
| `Refused` | `!comparing && defect ? Step.CheckDefect : Step.Refused` | ["check an unread condition before a fractional witness", row 6](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/6), ["check an unread condition before a fractional witness", row 7](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/7), ["check an unread condition before a fractional witness", row 8](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/8) |
| `Unverified` | `Step.Unverified` | ["check an unread condition before a fractional witness", row 9](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/9) |

**Verified behaviors:**

- **check an unread condition before a fractional witness** _[verified]_ — listed examples checked
  - <a id="/functions/Next/verify/1/row/1"></a>`(Discharge.Verified, comparing: false, unread: false, fractional: false, defect: false)` == Step.Verified _[verified]_ — returned a value
  - <a id="/functions/Next/verify/1/row/2"></a>`(Discharge.Failed, comparing: true, unread: true, fractional: true, defect: true)` == Step.Failed _[verified]_ — returned a value
  - <a id="/functions/Next/verify/1/row/3"></a>`(Discharge.Failed, comparing: false, unread: true, fractional: true, defect: false)` == Step.CheckUnread _[verified]_ — returned a value
  - <a id="/functions/Next/verify/1/row/4"></a>`(Discharge.Failed, comparing: false, unread: false, fractional: true, defect: false)` == Step.CheckFraction _[verified]_ — returned a value
  - <a id="/functions/Next/verify/1/row/5"></a>`(Discharge.Failed, comparing: false, unread: false, fractional: false, defect: false)` == Step.Failed _[verified]_ — returned a value
  - <a id="/functions/Next/verify/1/row/6"></a>`(Discharge.Refused, comparing: false, unread: false, fractional: false, defect: true)` == Step.CheckDefect _[verified]_ — returned a value
  - <a id="/functions/Next/verify/1/row/7"></a>`(Discharge.Refused, comparing: true, unread: false, fractional: false, defect: true)` == Step.Refused _[verified]_ — returned a value
  - <a id="/functions/Next/verify/1/row/8"></a>`(Discharge.Refused, comparing: false, unread: false, fractional: false, defect: false)` == Step.Refused _[verified]_ — returned a value
  - <a id="/functions/Next/verify/1/row/9"></a>`(Discharge.Unverified, comparing: false, unread: true, fractional: true, defect: true)` == Step.Unverified _[verified]_ — returned a value

**Evidence:** 16 outcomes · 16 by rows · CC 9

**Mutation:** 16 changes · 16 caught by examples

- `(comparing: Boolean, unread: Boolean) -> (unread: Boolean, comparing: Boolean)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 3](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/3), `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 7](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/7)
- `(unread: Boolean, fractional: Boolean) -> (fractional: Boolean, unread: Boolean)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 4](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/4)
- `(fractional: Boolean, defect: Boolean) -> (defect: Boolean, fractional: Boolean)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 4](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/4), `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 6](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/6)
- `Step.Verified -> Step.Failed` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 1](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/1)
- `comparing ? … -> !comparing ? …` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 2](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/2), `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 3](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/3), `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 4](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/4)
- `Step.Failed -> Step.Refused` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 2](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/2)
- `unread ? … -> !unread ? …` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 3](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/3), `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 4](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/4), `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 5](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/5)
- `Step.CheckUnread -> Step.CheckFraction` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 3](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/3)
- `fractional ? … -> !fractional ? …` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 4](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/4), `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 5](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/5)
- `Step.CheckFraction -> Step.CheckDefect` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 4](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/4)
- `Step.Failed -> Step.Refused` (occurrence 2) caught by `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 5](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/5)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 7](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/7), `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 8](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/8)
- `!comparing -> comparing` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 6](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/6), `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 7](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/7)
- `Step.CheckDefect -> Step.Verified` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 6](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/6)
- `Step.Refused -> Step.Unverified` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 7](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/7), `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 8](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/8)
- `Step.Unverified -> Step.CheckUnread` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Next` ["check an unread condition before a fractional witness", row 9](Trulic.Verification.ProofPolicy.md#/functions/Next/verify/1/row/9)

<a id="/declarations/function/526566757365556e72656164"></a>

### `private pure RefuseUnread`(notRun: `Boolean`, noReason: `Boolean`, incomplete: `Boolean`): `Boolean`

**Rule:** `notRun && (noReason || incomplete)`

**Verified behaviors:**

- **preserve operational errors** _[verified]_ — listed examples checked
  - <a id="/functions/RefuseUnread/verify/1/row/1"></a>`(notRun: true, noReason: true, incomplete: false)` == true _[verified]_ — returned a value
  - <a id="/functions/RefuseUnread/verify/1/row/2"></a>`(notRun: true, noReason: false, incomplete: true)` == true _[verified]_ — returned a value
  - <a id="/functions/RefuseUnread/verify/1/row/3"></a>`(notRun: true, noReason: false, incomplete: false)` == false _[verified]_ — returned a value
  - <a id="/functions/RefuseUnread/verify/1/row/4"></a>`(notRun: false, noReason: true, incomplete: false)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 4 changes · 3 caught by examples · 1 proved equivalent

- `(notRun: Boolean, noReason: Boolean) -> (noReason: Boolean, notRun: Boolean)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.RefuseUnread` ["preserve operational errors", row 2](Trulic.Verification.ProofPolicy.md#/functions/RefuseUnread/verify/1/row/2)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.RefuseUnread` ["preserve operational errors", row 3](Trulic.Verification.ProofPolicy.md#/functions/RefuseUnread/verify/1/row/3), `Trulic.Verification.ProofPolicy.RefuseUnread` ["preserve operational errors", row 4](Trulic.Verification.ProofPolicy.md#/functions/RefuseUnread/verify/1/row/4)
- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.RefuseUnread` ["preserve operational errors", row 1](Trulic.Verification.ProofPolicy.md#/functions/RefuseUnread/verify/1/row/1), `Trulic.Verification.ProofPolicy.RefuseUnread` ["preserve operational errors", row 2](Trulic.Verification.ProofPolicy.md#/functions/RefuseUnread/verify/1/row/2)

<a id="/declarations/function/41667465724672616374696f6e"></a>

### `private pure AfterFraction`(confirmed: `Boolean`, reason: `Boolean`, disputed: `Boolean`): [FractionResult](Trulic.Verification.ProofPolicy.md#/declarations/enum/4672616374696f6e526573756c74)

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (confirmed) {
        return FractionResult.Confirmed
    }
    if (reason) {
        return FractionResult.UseReason
    }
    return disputed ? FractionResult.Disagreement : FractionResult.Incomplete
}
```

</details>

**Verified behaviors:**

- **a fractional counterexample needs confirmation** _[verified]_ — listed examples checked
  - <a id="/functions/AfterFraction/verify/1/row/1"></a>`(confirmed: true, reason: false, disputed: false)` == FractionResult.Confirmed _[verified]_ — returned a value
  - <a id="/functions/AfterFraction/verify/1/row/2"></a>`(confirmed: false, reason: true, disputed: true)` == FractionResult.UseReason _[verified]_ — returned a value
  - <a id="/functions/AfterFraction/verify/1/row/3"></a>`(confirmed: false, reason: false, disputed: true)` == FractionResult.Disagreement _[verified]_ — returned a value
  - <a id="/functions/AfterFraction/verify/1/row/4"></a>`(confirmed: false, reason: false, disputed: false)` == FractionResult.Incomplete _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 4

**Mutation:** 9 changes · 9 caught by examples

- `(confirmed: Boolean, reason: Boolean) -> (reason: Boolean, confirmed: Boolean)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterFraction` ["a fractional counterexample needs confirmation", row 1](Trulic.Verification.ProofPolicy.md#/functions/AfterFraction/verify/1/row/1), `Trulic.Verification.ProofPolicy.AfterFraction` ["a fractional counterexample needs confirmation", row 2](Trulic.Verification.ProofPolicy.md#/functions/AfterFraction/verify/1/row/2)
- `(reason: Boolean, disputed: Boolean) -> (disputed: Boolean, reason: Boolean)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterFraction` ["a fractional counterexample needs confirmation", row 3](Trulic.Verification.ProofPolicy.md#/functions/AfterFraction/verify/1/row/3)
- `if (confirmed) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterFraction` ["a fractional counterexample needs confirmation", row 1](Trulic.Verification.ProofPolicy.md#/functions/AfterFraction/verify/1/row/1)
- `FractionResult.Confirmed -> FractionResult.UseReason` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterFraction` ["a fractional counterexample needs confirmation", row 1](Trulic.Verification.ProofPolicy.md#/functions/AfterFraction/verify/1/row/1)
- `if (reason) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterFraction` ["a fractional counterexample needs confirmation", row 2](Trulic.Verification.ProofPolicy.md#/functions/AfterFraction/verify/1/row/2)
- `FractionResult.UseReason -> FractionResult.Disagreement` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterFraction` ["a fractional counterexample needs confirmation", row 2](Trulic.Verification.ProofPolicy.md#/functions/AfterFraction/verify/1/row/2)
- `disputed ? … -> !disputed ? …` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterFraction` ["a fractional counterexample needs confirmation", row 3](Trulic.Verification.ProofPolicy.md#/functions/AfterFraction/verify/1/row/3), `Trulic.Verification.ProofPolicy.AfterFraction` ["a fractional counterexample needs confirmation", row 4](Trulic.Verification.ProofPolicy.md#/functions/AfterFraction/verify/1/row/4)
- `FractionResult.Disagreement -> FractionResult.Incomplete` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterFraction` ["a fractional counterexample needs confirmation", row 3](Trulic.Verification.ProofPolicy.md#/functions/AfterFraction/verify/1/row/3)
- `FractionResult.Incomplete -> FractionResult.Confirmed` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterFraction` ["a fractional counterexample needs confirmation", row 4](Trulic.Verification.ProofPolicy.md#/functions/AfterFraction/verify/1/row/4)

<a id="/declarations/function/416674657243726f7373436865636b"></a>

### `private pure AfterCrossCheck`(proved: `Boolean`, empty: `Boolean`, loss: `Boolean`, disputed: `Boolean`): [Correction](Trulic.Verification.ProofPolicy.md#/declarations/enum/436f7272656374696f6e)

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (disputed) {
        return proved ? Correction.FailDisputedProof : Correction.UnverifiedDispute
    }
    if (loss) {
        return Correction.UnverifiedLoss
    }
    return proved && empty ? Correction.UnverifiedEmpty : Correction.Keep
}
```

</details>

**Verified behaviors:**

- **disagreement takes precedence over missing evidence** _[verified]_ — listed examples checked
  - <a id="/functions/AfterCrossCheck/verify/1/row/1"></a>`(proved: true, empty: false, loss: true, disputed: true)` == Correction.FailDisputedProof _[verified]_ — returned a value
  - <a id="/functions/AfterCrossCheck/verify/1/row/2"></a>`(proved: false, empty: false, loss: false, disputed: true)` == Correction.UnverifiedDispute _[verified]_ — returned a value
  - <a id="/functions/AfterCrossCheck/verify/1/row/3"></a>`(proved: true, empty: true, loss: true, disputed: false)` == Correction.UnverifiedLoss _[verified]_ — returned a value
  - <a id="/functions/AfterCrossCheck/verify/1/row/4"></a>`(proved: true, empty: true, loss: false, disputed: false)` == Correction.UnverifiedEmpty _[verified]_ — returned a value
  - <a id="/functions/AfterCrossCheck/verify/1/row/5"></a>`(proved: false, empty: true, loss: false, disputed: false)` == Correction.Keep _[verified]_ — returned a value
  - <a id="/functions/AfterCrossCheck/verify/1/row/6"></a>`(proved: true, empty: false, loss: false, disputed: false)` == Correction.Keep _[verified]_ — returned a value

**Evidence:** 12 outcomes · 12 by rows · CC 6

**Mutation:** 12 changes · 12 caught by examples

- `(proved: Boolean, empty: Boolean) -> (empty: Boolean, proved: Boolean)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterCrossCheck` ["disagreement takes precedence over missing evidence", row 1](Trulic.Verification.ProofPolicy.md#/functions/AfterCrossCheck/verify/1/row/1)
- `(empty: Boolean, loss: Boolean) -> (loss: Boolean, empty: Boolean)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterCrossCheck` ["disagreement takes precedence over missing evidence", row 4](Trulic.Verification.ProofPolicy.md#/functions/AfterCrossCheck/verify/1/row/4), `Trulic.Verification.ProofPolicy.AfterCrossCheck` ["disagreement takes precedence over missing evidence", row 5](Trulic.Verification.ProofPolicy.md#/functions/AfterCrossCheck/verify/1/row/5)
- `(loss: Boolean, disputed: Boolean) -> (disputed: Boolean, loss: Boolean)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterCrossCheck` ["disagreement takes precedence over missing evidence", row 2](Trulic.Verification.ProofPolicy.md#/functions/AfterCrossCheck/verify/1/row/2), `Trulic.Verification.ProofPolicy.AfterCrossCheck` ["disagreement takes precedence over missing evidence", row 3](Trulic.Verification.ProofPolicy.md#/functions/AfterCrossCheck/verify/1/row/3)
- `if (disputed) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterCrossCheck` ["disagreement takes precedence over missing evidence", row 1](Trulic.Verification.ProofPolicy.md#/functions/AfterCrossCheck/verify/1/row/1), `Trulic.Verification.ProofPolicy.AfterCrossCheck` ["disagreement takes precedence over missing evidence", row 2](Trulic.Verification.ProofPolicy.md#/functions/AfterCrossCheck/verify/1/row/2)
- `proved ? … -> !proved ? …` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterCrossCheck` ["disagreement takes precedence over missing evidence", row 1](Trulic.Verification.ProofPolicy.md#/functions/AfterCrossCheck/verify/1/row/1), `Trulic.Verification.ProofPolicy.AfterCrossCheck` ["disagreement takes precedence over missing evidence", row 2](Trulic.Verification.ProofPolicy.md#/functions/AfterCrossCheck/verify/1/row/2)
- `Correction.FailDisputedProof -> Correction.UnverifiedDispute` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterCrossCheck` ["disagreement takes precedence over missing evidence", row 1](Trulic.Verification.ProofPolicy.md#/functions/AfterCrossCheck/verify/1/row/1)
- `Correction.UnverifiedDispute -> Correction.Keep` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterCrossCheck` ["disagreement takes precedence over missing evidence", row 2](Trulic.Verification.ProofPolicy.md#/functions/AfterCrossCheck/verify/1/row/2)
- `if (loss) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterCrossCheck` ["disagreement takes precedence over missing evidence", row 3](Trulic.Verification.ProofPolicy.md#/functions/AfterCrossCheck/verify/1/row/3)
- `Correction.UnverifiedLoss -> Correction.FailDisputedProof` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterCrossCheck` ["disagreement takes precedence over missing evidence", row 3](Trulic.Verification.ProofPolicy.md#/functions/AfterCrossCheck/verify/1/row/3)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterCrossCheck` ["disagreement takes precedence over missing evidence", row 5](Trulic.Verification.ProofPolicy.md#/functions/AfterCrossCheck/verify/1/row/5), `Trulic.Verification.ProofPolicy.AfterCrossCheck` ["disagreement takes precedence over missing evidence", row 6](Trulic.Verification.ProofPolicy.md#/functions/AfterCrossCheck/verify/1/row/6)
- `Correction.UnverifiedEmpty -> Correction.UnverifiedLoss` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterCrossCheck` ["disagreement takes precedence over missing evidence", row 4](Trulic.Verification.ProofPolicy.md#/functions/AfterCrossCheck/verify/1/row/4)
- `Correction.Keep -> Correction.UnverifiedEmpty` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.AfterCrossCheck` ["disagreement takes precedence over missing evidence", row 5](Trulic.Verification.ProofPolicy.md#/functions/AfterCrossCheck/verify/1/row/5), `Trulic.Verification.ProofPolicy.AfterCrossCheck` ["disagreement takes precedence over missing evidence", row 6](Trulic.Verification.ProofPolicy.md#/functions/AfterCrossCheck/verify/1/row/6)

<a id="/declarations/function/526561736f6e"></a>

### `private pure Reason`(outcome: [SampleOutcome](Trulic.Verification.ProofPolicy.md#/declarations/enum/53616d706c654f7574636f6d65), declined: [Decline](Trulic.Verification.ProofPolicy.md#/declarations/enum/4465636c696e65)): [SampleReason](Trulic.Verification.ProofPolicy.md#/declarations/enum/53616d706c65526561736f6e)

**Rule:** cases of `outcome`

| case | result | shown by |
|---|---|---|
| `Verified` | `SampleReason.NoFailure` | ["each refusal names its cause", row 1](Trulic.Verification.ProofPolicy.md#/functions/Reason/verify/1/row/1) |
| `Failed` | `SampleReason.ProofDisproven` | ["each refusal names its cause", row 2](Trulic.Verification.ProofPolicy.md#/functions/Reason/verify/1/row/2) |
| `Unverified` | `SampleReason.DischargeDeferred` | ["each refusal names its cause", row 3](Trulic.Verification.ProofPolicy.md#/functions/Reason/verify/1/row/3) |
| `Refused` | `match declined { ExternTarget => SampleReason.ExternTaint, BodylessTarget => SampleReason.OutOfModuleCall, Absent => SampleReason.MissingDecline, _ => SampleReason.DischargeDeferred }` | ["each refusal names its cause", row 4](Trulic.Verification.ProofPolicy.md#/functions/Reason/verify/1/row/4), ["each refusal names its cause", row 5](Trulic.Verification.ProofPolicy.md#/functions/Reason/verify/1/row/5), ["each refusal names its cause", row 6](Trulic.Verification.ProofPolicy.md#/functions/Reason/verify/1/row/6), ["each refusal names its cause", row 7](Trulic.Verification.ProofPolicy.md#/functions/Reason/verify/1/row/7), ["each refusal names its cause", row 8](Trulic.Verification.ProofPolicy.md#/functions/Reason/verify/1/row/8), ["each refusal names its cause", row 9](Trulic.Verification.ProofPolicy.md#/functions/Reason/verify/1/row/9) |

**Verified behaviors:**

- **each refusal names its cause** _[verified]_ — listed examples checked
  - <a id="/functions/Reason/verify/1/row/1"></a>`(SampleOutcome.Verified, Decline.Absent)` == SampleReason.NoFailure _[verified]_ — returned a value
  - <a id="/functions/Reason/verify/1/row/2"></a>`(SampleOutcome.Failed, Decline.Absent)` == SampleReason.ProofDisproven _[verified]_ — returned a value
  - <a id="/functions/Reason/verify/1/row/3"></a>`(SampleOutcome.Unverified, Decline.Absent)` == SampleReason.DischargeDeferred _[verified]_ — returned a value
  - <a id="/functions/Reason/verify/1/row/4"></a>`(SampleOutcome.Refused, Decline.ExternTarget)` == SampleReason.ExternTaint _[verified]_ — returned a value
  - <a id="/functions/Reason/verify/1/row/5"></a>`(SampleOutcome.Refused, Decline.BodylessTarget)` == SampleReason.OutOfModuleCall _[verified]_ — returned a value
  - <a id="/functions/Reason/verify/1/row/6"></a>`(SampleOutcome.Refused, Decline.BindingDomain)` == SampleReason.DischargeDeferred _[verified]_ — returned a value
  - <a id="/functions/Reason/verify/1/row/7"></a>`(SampleOutcome.Refused, Decline.NoSampleReached)` == SampleReason.DischargeDeferred _[verified]_ — returned a value
  - <a id="/functions/Reason/verify/1/row/8"></a>`(SampleOutcome.Refused, Decline.AssertionUnreached)` == SampleReason.DischargeDeferred _[verified]_ — returned a value
  - <a id="/functions/Reason/verify/1/row/9"></a>`(SampleOutcome.Refused, Decline.Absent)` == SampleReason.MissingDecline _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 7

**Mutation:** 7 changes · 7 caught by examples

- `SampleReason.NoFailure -> SampleReason.ProofDisproven` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Reason` ["each refusal names its cause", row 1](Trulic.Verification.ProofPolicy.md#/functions/Reason/verify/1/row/1)
- `SampleReason.ProofDisproven -> SampleReason.DischargeDeferred` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Reason` ["each refusal names its cause", row 2](Trulic.Verification.ProofPolicy.md#/functions/Reason/verify/1/row/2)
- `SampleReason.DischargeDeferred -> SampleReason.ExternTaint` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Reason` ["each refusal names its cause", row 3](Trulic.Verification.ProofPolicy.md#/functions/Reason/verify/1/row/3)
- `SampleReason.ExternTaint -> SampleReason.OutOfModuleCall` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Reason` ["each refusal names its cause", row 4](Trulic.Verification.ProofPolicy.md#/functions/Reason/verify/1/row/4)
- `SampleReason.OutOfModuleCall -> SampleReason.MissingDecline` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Reason` ["each refusal names its cause", row 5](Trulic.Verification.ProofPolicy.md#/functions/Reason/verify/1/row/5)
- `SampleReason.MissingDecline -> SampleReason.NoFailure` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.Reason` ["each refusal names its cause", row 9](Trulic.Verification.ProofPolicy.md#/functions/Reason/verify/1/row/9)
- `SampleReason.DischargeDeferred -> SampleReason.ExternTaint` (occurrence 2) caught by `Trulic.Verification.ProofPolicy.Reason` ["each refusal names its cause", row 6](Trulic.Verification.ProofPolicy.md#/functions/Reason/verify/1/row/6), `Trulic.Verification.ProofPolicy.Reason` ["each refusal names its cause", row 7](Trulic.Verification.ProofPolicy.md#/functions/Reason/verify/1/row/7), `Trulic.Verification.ProofPolicy.Reason` ["each refusal names its cause", row 8](Trulic.Verification.ProofPolicy.md#/functions/Reason/verify/1/row/8)

<a id="/declarations/function/4d697373696e6745766964656e6365"></a>

### `private pure MissingEvidence`(declined: [Decline](Trulic.Verification.ProofPolicy.md#/declarations/enum/4465636c696e65), incomplete: `Boolean`, unread: `Boolean`): `Boolean`

**Rule:** `declined == Decline.NoSampleReached || declined == Decline.AssertionUnreached || incomplete || unread`

**Verified behaviors:**

- **missing coverage of the assertion differs from an unsupported generator** _[verified]_ — listed examples checked
  - <a id="/functions/MissingEvidence/verify/1/row/1"></a>`(Decline.NoSampleReached, incomplete: false, unread: false)` == true _[verified]_ — returned a value
  - <a id="/functions/MissingEvidence/verify/1/row/2"></a>`(Decline.AssertionUnreached, incomplete: false, unread: false)` == true _[verified]_ — returned a value
  - <a id="/functions/MissingEvidence/verify/1/row/3"></a>`(Decline.Absent, incomplete: true, unread: false)` == true _[verified]_ — returned a value
  - <a id="/functions/MissingEvidence/verify/1/row/4"></a>`(Decline.Absent, incomplete: false, unread: true)` == true _[verified]_ — returned a value
  - <a id="/functions/MissingEvidence/verify/1/row/5"></a>`(Decline.BindingDomain, incomplete: false, unread: false)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 8 changes · 7 caught by examples · 1 proved equivalent

- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.MissingEvidence` ["missing coverage of the assertion differs from an unsupported generator", row 1](Trulic.Verification.ProofPolicy.md#/functions/MissingEvidence/verify/1/row/1), `Trulic.Verification.ProofPolicy.MissingEvidence` ["missing coverage of the assertion differs from an unsupported generator", row 2](Trulic.Verification.ProofPolicy.md#/functions/MissingEvidence/verify/1/row/2), `Trulic.Verification.ProofPolicy.MissingEvidence` ["missing coverage of the assertion differs from an unsupported generator", row 3](Trulic.Verification.ProofPolicy.md#/functions/MissingEvidence/verify/1/row/3), `Trulic.Verification.ProofPolicy.MissingEvidence` ["missing coverage of the assertion differs from an unsupported generator", row 4](Trulic.Verification.ProofPolicy.md#/functions/MissingEvidence/verify/1/row/4)
- `|| -> &&` (occurrence 2) caught by `Trulic.Verification.ProofPolicy.MissingEvidence` ["missing coverage of the assertion differs from an unsupported generator", row 1](Trulic.Verification.ProofPolicy.md#/functions/MissingEvidence/verify/1/row/1), `Trulic.Verification.ProofPolicy.MissingEvidence` ["missing coverage of the assertion differs from an unsupported generator", row 2](Trulic.Verification.ProofPolicy.md#/functions/MissingEvidence/verify/1/row/2), `Trulic.Verification.ProofPolicy.MissingEvidence` ["missing coverage of the assertion differs from an unsupported generator", row 3](Trulic.Verification.ProofPolicy.md#/functions/MissingEvidence/verify/1/row/3)
- `|| -> &&` (occurrence 3) caught by `Trulic.Verification.ProofPolicy.MissingEvidence` ["missing coverage of the assertion differs from an unsupported generator", row 1](Trulic.Verification.ProofPolicy.md#/functions/MissingEvidence/verify/1/row/1), `Trulic.Verification.ProofPolicy.MissingEvidence` ["missing coverage of the assertion differs from an unsupported generator", row 2](Trulic.Verification.ProofPolicy.md#/functions/MissingEvidence/verify/1/row/2)
- `== -> !=` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.MissingEvidence` ["missing coverage of the assertion differs from an unsupported generator", row 1](Trulic.Verification.ProofPolicy.md#/functions/MissingEvidence/verify/1/row/1), `Trulic.Verification.ProofPolicy.MissingEvidence` ["missing coverage of the assertion differs from an unsupported generator", row 5](Trulic.Verification.ProofPolicy.md#/functions/MissingEvidence/verify/1/row/5)
- `Decline.NoSampleReached -> Decline.AssertionUnreached` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.MissingEvidence` ["missing coverage of the assertion differs from an unsupported generator", row 1](Trulic.Verification.ProofPolicy.md#/functions/MissingEvidence/verify/1/row/1)
- `== -> !=` (occurrence 2) caught by `Trulic.Verification.ProofPolicy.MissingEvidence` ["missing coverage of the assertion differs from an unsupported generator", row 2](Trulic.Verification.ProofPolicy.md#/functions/MissingEvidence/verify/1/row/2), `Trulic.Verification.ProofPolicy.MissingEvidence` ["missing coverage of the assertion differs from an unsupported generator", row 5](Trulic.Verification.ProofPolicy.md#/functions/MissingEvidence/verify/1/row/5)
- `Decline.AssertionUnreached -> Decline.Absent` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.MissingEvidence` ["missing coverage of the assertion differs from an unsupported generator", row 2](Trulic.Verification.ProofPolicy.md#/functions/MissingEvidence/verify/1/row/2)

<a id="/declarations/function/5265706f727453616d706c65"></a>

### `private pure ReportSample`(failed: `Boolean`, verified: `Boolean`, defectUnproven: `Boolean`): [SampleReport](Trulic.Verification.ProofPolicy.md#/declarations/enum/53616d706c655265706f7274)

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| failed is true (`failed`) | `defectUnproven ? SampleReport.FailureWithRefusal : SampleReport.Failure` | ["preserve a refusal about a possible defect", row 1](Trulic.Verification.ProofPolicy.md#/functions/ReportSample/verify/1/row/1), ["preserve a refusal about a possible defect", row 2](Trulic.Verification.ProofPolicy.md#/functions/ReportSample/verify/1/row/2) |
| failed is false | `verified ? SampleReport.Held : SampleReport.NoAnswer` | ["preserve a refusal about a possible defect", row 3](Trulic.Verification.ProofPolicy.md#/functions/ReportSample/verify/1/row/3), ["preserve a refusal about a possible defect", row 4](Trulic.Verification.ProofPolicy.md#/functions/ReportSample/verify/1/row/4) |

**Verified behaviors:**

- **preserve a refusal about a possible defect** _[verified]_ — listed examples checked
  - <a id="/functions/ReportSample/verify/1/row/1"></a>`(failed: true, verified: false, defectUnproven: true)` == SampleReport.FailureWithRefusal _[verified]_ — returned a value
  - <a id="/functions/ReportSample/verify/1/row/2"></a>`(failed: true, verified: false, defectUnproven: false)` == SampleReport.Failure _[verified]_ — returned a value
  - <a id="/functions/ReportSample/verify/1/row/3"></a>`(failed: false, verified: true, defectUnproven: false)` == SampleReport.Held _[verified]_ — returned a value
  - <a id="/functions/ReportSample/verify/1/row/4"></a>`(failed: false, verified: false, defectUnproven: false)` == SampleReport.NoAnswer _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 4

**Mutation:** 9 changes · 9 caught by examples

- `(failed: Boolean, verified: Boolean) -> (verified: Boolean, failed: Boolean)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ReportSample` ["preserve a refusal about a possible defect", row 1](Trulic.Verification.ProofPolicy.md#/functions/ReportSample/verify/1/row/1), `Trulic.Verification.ProofPolicy.ReportSample` ["preserve a refusal about a possible defect", row 2](Trulic.Verification.ProofPolicy.md#/functions/ReportSample/verify/1/row/2), `Trulic.Verification.ProofPolicy.ReportSample` ["preserve a refusal about a possible defect", row 3](Trulic.Verification.ProofPolicy.md#/functions/ReportSample/verify/1/row/3)
- `(verified: Boolean, defectUnproven: Boolean) -> (defectUnproven: Boolean, verified: Boolean)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ReportSample` ["preserve a refusal about a possible defect", row 1](Trulic.Verification.ProofPolicy.md#/functions/ReportSample/verify/1/row/1), `Trulic.Verification.ProofPolicy.ReportSample` ["preserve a refusal about a possible defect", row 3](Trulic.Verification.ProofPolicy.md#/functions/ReportSample/verify/1/row/3)
- `if (failed) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ReportSample` ["preserve a refusal about a possible defect", row 1](Trulic.Verification.ProofPolicy.md#/functions/ReportSample/verify/1/row/1), `Trulic.Verification.ProofPolicy.ReportSample` ["preserve a refusal about a possible defect", row 2](Trulic.Verification.ProofPolicy.md#/functions/ReportSample/verify/1/row/2)
- `defectUnproven ? … -> !defectUnproven ? …` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ReportSample` ["preserve a refusal about a possible defect", row 1](Trulic.Verification.ProofPolicy.md#/functions/ReportSample/verify/1/row/1), `Trulic.Verification.ProofPolicy.ReportSample` ["preserve a refusal about a possible defect", row 2](Trulic.Verification.ProofPolicy.md#/functions/ReportSample/verify/1/row/2)
- `SampleReport.FailureWithRefusal -> SampleReport.Held` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ReportSample` ["preserve a refusal about a possible defect", row 1](Trulic.Verification.ProofPolicy.md#/functions/ReportSample/verify/1/row/1)
- `SampleReport.Failure -> SampleReport.FailureWithRefusal` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ReportSample` ["preserve a refusal about a possible defect", row 2](Trulic.Verification.ProofPolicy.md#/functions/ReportSample/verify/1/row/2)
- `verified ? … -> !verified ? …` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ReportSample` ["preserve a refusal about a possible defect", row 3](Trulic.Verification.ProofPolicy.md#/functions/ReportSample/verify/1/row/3), `Trulic.Verification.ProofPolicy.ReportSample` ["preserve a refusal about a possible defect", row 4](Trulic.Verification.ProofPolicy.md#/functions/ReportSample/verify/1/row/4)
- `SampleReport.Held -> SampleReport.NoAnswer` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ReportSample` ["preserve a refusal about a possible defect", row 3](Trulic.Verification.ProofPolicy.md#/functions/ReportSample/verify/1/row/3)
- `SampleReport.NoAnswer -> SampleReport.Failure` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ReportSample` ["preserve a refusal about a possible defect", row 4](Trulic.Verification.ProofPolicy.md#/functions/ReportSample/verify/1/row/4)

<a id="/declarations/function/46696e64696e674f66"></a>

### `private pure FindingOf`(disputed: `Boolean`, empty: `Boolean`, defect: `Boolean`): [CrossCheckFinding](Trulic.Verification.VerificationPolicy.md#/declarations/union/43726f7373436865636b46696e64696e67)

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (disputed) {
        return CrossCheckFinding.Disputed
    }
    if (empty) {
        return CrossCheckFinding.EmptyDomain
    }
    return defect ? CrossCheckFinding.ConfirmedDefect : CrossCheckFinding.NoFinding
}
```

</details>

**Verified behaviors:**

- **a disputed answer precedes a defect** _[verified]_ — listed examples checked
  - <a id="/functions/FindingOf/verify/1/row/1"></a>`(disputed: true, empty: false, defect: true)` == CrossCheckFinding.Disputed _[verified]_ — returned a value
  - <a id="/functions/FindingOf/verify/1/row/2"></a>`(disputed: false, empty: true, defect: true)` == CrossCheckFinding.EmptyDomain _[verified]_ — returned a value
  - <a id="/functions/FindingOf/verify/1/row/3"></a>`(disputed: false, empty: false, defect: true)` == CrossCheckFinding.ConfirmedDefect _[verified]_ — returned a value
  - <a id="/functions/FindingOf/verify/1/row/4"></a>`(disputed: false, empty: false, defect: false)` == CrossCheckFinding.NoFinding _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 4

**Mutation:** 9 changes · 9 caught by examples

- `(disputed: Boolean, empty: Boolean) -> (empty: Boolean, disputed: Boolean)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.FindingOf` ["a disputed answer precedes a defect", row 1](Trulic.Verification.ProofPolicy.md#/functions/FindingOf/verify/1/row/1), `Trulic.Verification.ProofPolicy.FindingOf` ["a disputed answer precedes a defect", row 2](Trulic.Verification.ProofPolicy.md#/functions/FindingOf/verify/1/row/2)
- `(empty: Boolean, defect: Boolean) -> (defect: Boolean, empty: Boolean)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.FindingOf` ["a disputed answer precedes a defect", row 3](Trulic.Verification.ProofPolicy.md#/functions/FindingOf/verify/1/row/3)
- `if (disputed) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.FindingOf` ["a disputed answer precedes a defect", row 1](Trulic.Verification.ProofPolicy.md#/functions/FindingOf/verify/1/row/1)
- `CrossCheckFinding.Disputed -> CrossCheckFinding.EmptyDomain` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.FindingOf` ["a disputed answer precedes a defect", row 1](Trulic.Verification.ProofPolicy.md#/functions/FindingOf/verify/1/row/1)
- `if (empty) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.FindingOf` ["a disputed answer precedes a defect", row 2](Trulic.Verification.ProofPolicy.md#/functions/FindingOf/verify/1/row/2)
- `CrossCheckFinding.EmptyDomain -> CrossCheckFinding.ConfirmedDefect` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.FindingOf` ["a disputed answer precedes a defect", row 2](Trulic.Verification.ProofPolicy.md#/functions/FindingOf/verify/1/row/2)
- `defect ? … -> !defect ? …` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.FindingOf` ["a disputed answer precedes a defect", row 3](Trulic.Verification.ProofPolicy.md#/functions/FindingOf/verify/1/row/3), `Trulic.Verification.ProofPolicy.FindingOf` ["a disputed answer precedes a defect", row 4](Trulic.Verification.ProofPolicy.md#/functions/FindingOf/verify/1/row/4)
- `CrossCheckFinding.ConfirmedDefect -> CrossCheckFinding.NoFinding` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.FindingOf` ["a disputed answer precedes a defect", row 3](Trulic.Verification.ProofPolicy.md#/functions/FindingOf/verify/1/row/3)
- `CrossCheckFinding.NoFinding -> CrossCheckFinding.Disputed` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.FindingOf` ["a disputed answer precedes a defect", row 4](Trulic.Verification.ProofPolicy.md#/functions/FindingOf/verify/1/row/4)

<a id="/declarations/function/5265706c6179446966666572656e6365"></a>

### `private pure ReplayDifference`(replay: [ReplayKind](Trulic.Verification.ProofPolicy.md#/declarations/enum/5265706c61794b696e64), complete: `Boolean`, source: [WitnessSource](Trulic.Verification.ProofPolicy.md#/declarations/enum/5769746e657373536f75726365)): [WitnessAction](Trulic.Verification.ProofPolicy.md#/declarations/enum/5769746e657373416374696f6e)

**Rule:** cases of `replay`

| case | result | shown by |
|---|---|---|
| `Falsified` | `WitnessAction.Difference` | ["a predicate difference can disappear in the whole result", row 1](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/1) |
| `OutsideDomain` | `complete ? WitnessAction.DisputeOutside : WitnessAction.Sample` | ["a predicate difference can disappear in the whole result", row 2](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/2), ["a predicate difference can disappear in the whole result", row 3](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/3) |
| `Held` | `source != WitnessSource.Subject ? WitnessAction.Masked : WitnessAction.DisputeAgreement` | ["a predicate difference can disappear in the whole result", row 4](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/4), ["a predicate difference can disappear in the whole result", row 5](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/5), ["a predicate difference can disappear in the whole result", row 6](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/6) |
| `_` | `WitnessAction.Sample` | ["a predicate difference can disappear in the whole result", row 7](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/7), ["a predicate difference can disappear in the whole result", row 8](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/8), ["a predicate difference can disappear in the whole result", row 9](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/9) |

**Verified behaviors:**

- **a predicate difference can disappear in the whole result** _[verified]_ — listed examples checked
  - <a id="/functions/ReplayDifference/verify/1/row/1"></a>`(ReplayKind.Falsified, false, WitnessSource.Subject)` == WitnessAction.Difference _[verified]_ — returned a value
  - <a id="/functions/ReplayDifference/verify/1/row/2"></a>`(ReplayKind.OutsideDomain, true, WitnessSource.Predicate)` == WitnessAction.DisputeOutside _[verified]_ — returned a value
  - <a id="/functions/ReplayDifference/verify/1/row/3"></a>`(ReplayKind.OutsideDomain, false, WitnessSource.Subject)` == WitnessAction.Sample _[verified]_ — returned a value
  - <a id="/functions/ReplayDifference/verify/1/row/4"></a>`(ReplayKind.Held, true, WitnessSource.Subject)` == WitnessAction.DisputeAgreement _[verified]_ — returned a value
  - <a id="/functions/ReplayDifference/verify/1/row/5"></a>`(ReplayKind.Held, true, WitnessSource.Predicate)` == WitnessAction.Masked _[verified]_ — returned a value
  - <a id="/functions/ReplayDifference/verify/1/row/6"></a>`(ReplayKind.Held, false, WitnessSource.Order)` == WitnessAction.Masked _[verified]_ — returned a value
  - <a id="/functions/ReplayDifference/verify/1/row/7"></a>`(ReplayKind.Unknown, true, WitnessSource.Subject)` == WitnessAction.Sample _[verified]_ — returned a value
  - <a id="/functions/ReplayDifference/verify/1/row/8"></a>`(ReplayKind.LandingThrew, false, WitnessSource.Subject)` == WitnessAction.Sample _[verified]_ — returned a value
  - <a id="/functions/ReplayDifference/verify/1/row/9"></a>`(ReplayKind.Unreached, true, WitnessSource.Subject)` == WitnessAction.Sample _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 6

**Mutation:** 9 changes · 9 caught by examples

- `WitnessAction.Difference -> WitnessAction.DisputeOutside` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ReplayDifference` ["a predicate difference can disappear in the whole result", row 1](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/1)
- `complete ? … -> !complete ? …` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ReplayDifference` ["a predicate difference can disappear in the whole result", row 2](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/2), `Trulic.Verification.ProofPolicy.ReplayDifference` ["a predicate difference can disappear in the whole result", row 3](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/3)
- `WitnessAction.DisputeOutside -> WitnessAction.DisputeAgreement` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ReplayDifference` ["a predicate difference can disappear in the whole result", row 2](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/2)
- `WitnessAction.Sample -> WitnessAction.Masked` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ReplayDifference` ["a predicate difference can disappear in the whole result", row 3](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/3)
- `!= -> ==` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ReplayDifference` ["a predicate difference can disappear in the whole result", row 4](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/4), `Trulic.Verification.ProofPolicy.ReplayDifference` ["a predicate difference can disappear in the whole result", row 5](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/5), `Trulic.Verification.ProofPolicy.ReplayDifference` ["a predicate difference can disappear in the whole result", row 6](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/6)
- `WitnessSource.Subject -> WitnessSource.Predicate` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ReplayDifference` ["a predicate difference can disappear in the whole result", row 4](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/4), `Trulic.Verification.ProofPolicy.ReplayDifference` ["a predicate difference can disappear in the whole result", row 5](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/5)
- `WitnessAction.Masked -> WitnessAction.Difference` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ReplayDifference` ["a predicate difference can disappear in the whole result", row 5](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/5), `Trulic.Verification.ProofPolicy.ReplayDifference` ["a predicate difference can disappear in the whole result", row 6](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/6)
- `WitnessAction.DisputeAgreement -> WitnessAction.Sample` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ReplayDifference` ["a predicate difference can disappear in the whole result", row 4](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/4)
- `WitnessAction.Sample -> WitnessAction.Masked` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.ReplayDifference` ["a predicate difference can disappear in the whole result", row 7](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/7), `Trulic.Verification.ProofPolicy.ReplayDifference` ["a predicate difference can disappear in the whole result", row 8](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/8), `Trulic.Verification.ProofPolicy.ReplayDifference` ["a predicate difference can disappear in the whole result", row 9](Trulic.Verification.ProofPolicy.md#/functions/ReplayDifference/verify/1/row/9)

<a id="/declarations/function/436f6d706c65746564446f6d61696e"></a>

### `private pure CompletedDomain`(replay: [ReplayKind](Trulic.Verification.ProofPolicy.md#/declarations/enum/5265706c61794b696e64)): [Completion](Trulic.Verification.ProofPolicy.md#/declarations/enum/436f6d706c6574696f6e)

**Rule:** cases of `replay`

| case | result | shown by |
|---|---|---|
| `Held` | `Completion.Confirm` | ["a completed input must reach the assertion", row 2](Trulic.Verification.ProofPolicy.md#/functions/CompletedDomain/verify/1/row/2) |
| `Falsified` | `Completion.Dispute` | ["a completed input must reach the assertion", row 1](Trulic.Verification.ProofPolicy.md#/functions/CompletedDomain/verify/1/row/1) |
| `_` | `Completion.Incomplete` | ["a completed input must reach the assertion", row 3](Trulic.Verification.ProofPolicy.md#/functions/CompletedDomain/verify/1/row/3), ["a completed input must reach the assertion", row 4](Trulic.Verification.ProofPolicy.md#/functions/CompletedDomain/verify/1/row/4), ["a completed input must reach the assertion", row 5](Trulic.Verification.ProofPolicy.md#/functions/CompletedDomain/verify/1/row/5), ["a completed input must reach the assertion", row 6](Trulic.Verification.ProofPolicy.md#/functions/CompletedDomain/verify/1/row/6) |

**Verified behaviors:**

- **a completed input must reach the assertion** _[verified]_ — listed examples checked
  - <a id="/functions/CompletedDomain/verify/1/row/1"></a>`ReplayKind.Falsified` == Completion.Dispute _[verified]_ — returned a value
  - <a id="/functions/CompletedDomain/verify/1/row/2"></a>`ReplayKind.Held` == Completion.Confirm _[verified]_ — returned a value
  - <a id="/functions/CompletedDomain/verify/1/row/3"></a>`ReplayKind.OutsideDomain` == Completion.Incomplete _[verified]_ — returned a value
  - <a id="/functions/CompletedDomain/verify/1/row/4"></a>`ReplayKind.Unreached` == Completion.Incomplete _[verified]_ — returned a value
  - <a id="/functions/CompletedDomain/verify/1/row/5"></a>`ReplayKind.LandingThrew` == Completion.Incomplete _[verified]_ — returned a value
  - <a id="/functions/CompletedDomain/verify/1/row/6"></a>`ReplayKind.Unknown` == Completion.Incomplete _[verified]_ — returned a value

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 3 changes · 3 caught by examples

- `Completion.Confirm -> Completion.Dispute` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.CompletedDomain` ["a completed input must reach the assertion", row 2](Trulic.Verification.ProofPolicy.md#/functions/CompletedDomain/verify/1/row/2)
- `Completion.Dispute -> Completion.Incomplete` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.CompletedDomain` ["a completed input must reach the assertion", row 1](Trulic.Verification.ProofPolicy.md#/functions/CompletedDomain/verify/1/row/1)
- `Completion.Incomplete -> Completion.Confirm` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.CompletedDomain` ["a completed input must reach the assertion", row 3](Trulic.Verification.ProofPolicy.md#/functions/CompletedDomain/verify/1/row/3), `Trulic.Verification.ProofPolicy.CompletedDomain` ["a completed input must reach the assertion", row 4](Trulic.Verification.ProofPolicy.md#/functions/CompletedDomain/verify/1/row/4), `Trulic.Verification.ProofPolicy.CompletedDomain` ["a completed input must reach the assertion", row 5](Trulic.Verification.ProofPolicy.md#/functions/CompletedDomain/verify/1/row/5), `Trulic.Verification.ProofPolicy.CompletedDomain` ["a completed input must reach the assertion", row 6](Trulic.Verification.ProofPolicy.md#/functions/CompletedDomain/verify/1/row/6)

<a id="/declarations/function/4e65656473436f6d706c6574696f6e"></a>

### `private pure NeedsCompletion`(notRun: `Boolean`, reason: `Boolean`, concrete: `Boolean`, unknown: `Boolean`): `Boolean`

**Rule:** `notRun && !reason && !(concrete && unknown)`

**Verified behaviors:**

- **do not replace a concrete input that the interpreter cannot judge** _[verified]_ — listed examples checked
  - <a id="/functions/NeedsCompletion/verify/1/row/1"></a>`(notRun: true, reason: false, concrete: false, unknown: true)` == true _[verified]_ — returned a value
  - <a id="/functions/NeedsCompletion/verify/1/row/2"></a>`(notRun: true, reason: false, concrete: true, unknown: false)` == true _[verified]_ — returned a value
  - <a id="/functions/NeedsCompletion/verify/1/row/3"></a>`(notRun: true, reason: false, concrete: true, unknown: true)` == false _[verified]_ — returned a value
  - <a id="/functions/NeedsCompletion/verify/1/row/4"></a>`(notRun: true, reason: true, concrete: false, unknown: false)` == false _[verified]_ — returned a value
  - <a id="/functions/NeedsCompletion/verify/1/row/5"></a>`(notRun: false, reason: false, concrete: false, unknown: false)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 8 changes · 7 caught by examples · 1 proved equivalent

- `(notRun: Boolean, reason: Boolean) -> (reason: Boolean, notRun: Boolean)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.NeedsCompletion` ["do not replace a concrete input that the interpreter cannot judge", row 1](Trulic.Verification.ProofPolicy.md#/functions/NeedsCompletion/verify/1/row/1), `Trulic.Verification.ProofPolicy.NeedsCompletion` ["do not replace a concrete input that the interpreter cannot judge", row 2](Trulic.Verification.ProofPolicy.md#/functions/NeedsCompletion/verify/1/row/2)
- `(reason: Boolean, concrete: Boolean) -> (concrete: Boolean, reason: Boolean)` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.NeedsCompletion` ["do not replace a concrete input that the interpreter cannot judge", row 2](Trulic.Verification.ProofPolicy.md#/functions/NeedsCompletion/verify/1/row/2), `Trulic.Verification.ProofPolicy.NeedsCompletion` ["do not replace a concrete input that the interpreter cannot judge", row 4](Trulic.Verification.ProofPolicy.md#/functions/NeedsCompletion/verify/1/row/4)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.NeedsCompletion` ["do not replace a concrete input that the interpreter cannot judge", row 3](Trulic.Verification.ProofPolicy.md#/functions/NeedsCompletion/verify/1/row/3), `Trulic.Verification.ProofPolicy.NeedsCompletion` ["do not replace a concrete input that the interpreter cannot judge", row 4](Trulic.Verification.ProofPolicy.md#/functions/NeedsCompletion/verify/1/row/4), `Trulic.Verification.ProofPolicy.NeedsCompletion` ["do not replace a concrete input that the interpreter cannot judge", row 5](Trulic.Verification.ProofPolicy.md#/functions/NeedsCompletion/verify/1/row/5)
- `&& -> ||` (occurrence 2) caught by `Trulic.Verification.ProofPolicy.NeedsCompletion` ["do not replace a concrete input that the interpreter cannot judge", row 4](Trulic.Verification.ProofPolicy.md#/functions/NeedsCompletion/verify/1/row/4), `Trulic.Verification.ProofPolicy.NeedsCompletion` ["do not replace a concrete input that the interpreter cannot judge", row 5](Trulic.Verification.ProofPolicy.md#/functions/NeedsCompletion/verify/1/row/5)
- `!reason -> reason` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.NeedsCompletion` ["do not replace a concrete input that the interpreter cannot judge", row 1](Trulic.Verification.ProofPolicy.md#/functions/NeedsCompletion/verify/1/row/1), `Trulic.Verification.ProofPolicy.NeedsCompletion` ["do not replace a concrete input that the interpreter cannot judge", row 2](Trulic.Verification.ProofPolicy.md#/functions/NeedsCompletion/verify/1/row/2), `Trulic.Verification.ProofPolicy.NeedsCompletion` ["do not replace a concrete input that the interpreter cannot judge", row 4](Trulic.Verification.ProofPolicy.md#/functions/NeedsCompletion/verify/1/row/4)
- `!(concrete && unknown) -> concrete && unknown` (occurrence 1) caught by `Trulic.Verification.ProofPolicy.NeedsCompletion` ["do not replace a concrete input that the interpreter cannot judge", row 1](Trulic.Verification.ProofPolicy.md#/functions/NeedsCompletion/verify/1/row/1), `Trulic.Verification.ProofPolicy.NeedsCompletion` ["do not replace a concrete input that the interpreter cannot judge", row 2](Trulic.Verification.ProofPolicy.md#/functions/NeedsCompletion/verify/1/row/2), `Trulic.Verification.ProofPolicy.NeedsCompletion` ["do not replace a concrete input that the interpreter cannot judge", row 3](Trulic.Verification.ProofPolicy.md#/functions/NeedsCompletion/verify/1/row/3)
- `&& -> ||` (occurrence 3) caught by `Trulic.Verification.ProofPolicy.NeedsCompletion` ["do not replace a concrete input that the interpreter cannot judge", row 1](Trulic.Verification.ProofPolicy.md#/functions/NeedsCompletion/verify/1/row/1), `Trulic.Verification.ProofPolicy.NeedsCompletion` ["do not replace a concrete input that the interpreter cannot judge", row 2](Trulic.Verification.ProofPolicy.md#/functions/NeedsCompletion/verify/1/row/2)

## Verification work

- `Trulic.Verification.ProofPolicy.Counterexample` arguments · routine check · reached the input budget. Population 48 before admission. Distinct inputs 10 of 10, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ProofPolicy.DomainReplay` arguments · routine check · reached the input budget. Population 24 before admission. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ProofPolicy.Verdict` arguments · routine check · reached the input budget. Population 18 before admission. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ProofPolicy.Next` arguments · routine check · reached the input budget. Population 64 before admission. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ProofPolicy.AfterCrossCheck` arguments · routine check · reached the input budget. Population 16 before admission. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 6, Boundary 2, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ProofPolicy.Reason` arguments · routine check · reached the input budget. Population 24 before admission. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ProofPolicy.MissingEvidence` arguments · routine check · reached the input budget. Population 24 before admission. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 5, Boundary 3, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ProofPolicy.ReplayDifference` arguments · routine check · reached the input budget. Population 36 before admission. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ProofPolicy.NeedsCompletion` arguments · routine check · reached the input budget. Population 16 before admission. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 5, Boundary 5, Draw 4. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ProofPolicy.ProofSample` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 5, Enumeration 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ProofPolicy.SearchResult` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ProofPolicy.RefuseUnread` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 4, Enumeration 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ProofPolicy.AfterFraction` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 4, Enumeration 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ProofPolicy.ReportSample` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 4, Enumeration 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ProofPolicy.FindingOf` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 4, Enumeration 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ProofPolicy.CompletedDomain` arguments · routine check · checked the full admitted domain. Population 6 before admission. Distinct inputs 6 of 6, checked 6, excluded 0, lost 0. Evaluator calls 6. Evaluator only. Sources Example 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 16, failures 0, unresolved 9.
- Inputs from the budget 132. Evaluator calls 132, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 112 outcomes · 112 by rows · CC 84

**Mutation:** 144 changes · 141 caught by examples · 3 proved equivalent

## Trust

No trust entries.

