# Module: Trulic.Verification.VerificationPolicy

[Source file](../../src/Trulic.Verification.Execution/VerificationPolicy.trulic)

_Project: `src/Trulic.Verification.Execution`_

**Used by (imports):** [Trulic.Cli.BuildPolicy](Trulic.Cli.BuildPolicy.md), [Trulic.Cli.OutputPolicy](Trulic.Cli.OutputPolicy.md), [Trulic.Cli.ReportPolicy](Trulic.Cli.ReportPolicy.md), [Trulic.Verification.ProofPolicy](Trulic.Verification.ProofPolicy.md)

## Rationale

> Single source of truth for how the four-state verification outcome model
> (ADR-0002) is folded, exported, and rendered by the toolchain: TRX and
> JUnit export outcomes, documentation badges, worst-outcome precedence,
> proof-engine outcome classification, diagnostic selection, proof-cache
> eligibility, and the CLI exit-code decision. The exporters, converters,
> and commands call the functions generated from this module instead of
> re-implementing the policy — the toolchain is its own first adopter.

## Scenarios

- Refusal classification · `RefusalOutcome` · verified
- the phrase per defect kind · `DefectLabel` · verified
- TRX outcome per state · `TrxOutcome` · verified
- JUnit outcome per state · `JUnitOutcome` · verified
- Test node outcome per state · `TestNodeOutcome` · verified
- Failure counting per state · `CountsAsFailure` · verified
- Skip counting per state · `CountsAsSkipped` · verified
- Doc badge per state · `DocBadge` · verified
- Forall badge per state · `ForallDocBadge` · verified
- Precedence ranks · `SeverityRank` · verified
- Worst outcome wins · `WorstOf` · verified
- Unanswered claim contributes Unverified · `FoldWithUnanswered` · verified
- Engine outcome classification · `ProofOutcomeState` · verified
- Sampler outcome after a Z3 refusal · `SampledForallState` · verified
- Reported state · `StateAfterResourceLoss` · verified
- Cache eligibility per state · `IsCacheable` · verified
- Diagnostic selection · `DiagnosticFor` · verified
- Precedence where two rows apply · `DiagnosticFor` · verified
- Rejection discharge tiers · `RejectionVerdict` · verified
- Rejection discharge state · `RejectionState` · verified
- all four counts fit in the sum · `FailingCount` · verified
- Fail-on selection · `FailingCount` · verified
- Exit code decision · `VerifyExitCode` · verified
- Each build result has the same effect in both reports · `BuildOutcome` · verified
- a refusal can satisfy an example without a move · `RouteEvidence` · verified
- the build and the editor agree · `LandingDiagnostic` · verified
- limits of a result count · `ResultCount` · verified

**Evidence in this build** · source `ae7f33a8fe28`

- **Build:** passed
- **Examples:** 167 passed ([RefusalOutcome](Trulic.Verification.VerificationPolicy.md#/declarations/function/5265667573616c4f7574636f6d65) 3, [DefectLabel](Trulic.Verification.VerificationPolicy.md#/declarations/function/4465666563744c6162656c) 4, [TrxOutcome](Trulic.Verification.VerificationPolicy.md#/declarations/function/5472784f7574636f6d65) 4, [JUnitOutcome](Trulic.Verification.VerificationPolicy.md#/declarations/function/4a556e69744f7574636f6d65) 4, [TestNodeOutcome](Trulic.Verification.VerificationPolicy.md#/declarations/function/546573744e6f64654f7574636f6d65) 4, [CountsAsFailure](Trulic.Verification.VerificationPolicy.md#/declarations/function/436f756e747341734661696c757265) 4, [CountsAsSkipped](Trulic.Verification.VerificationPolicy.md#/declarations/function/436f756e74734173536b6970706564) 4, [DocBadge](Trulic.Verification.VerificationPolicy.md#/declarations/function/446f634261646765) 4, [ForallDocBadge](Trulic.Verification.VerificationPolicy.md#/declarations/function/466f72616c6c446f634261646765) 8, [SeverityRank](Trulic.Verification.VerificationPolicy.md#/declarations/function/536576657269747952616e6b) 4, [WorstOf](Trulic.Verification.VerificationPolicy.md#/declarations/function/576f7273744f66) 4, [FoldWithUnanswered](Trulic.Verification.VerificationPolicy.md#/declarations/function/466f6c6457697468556e616e737765726564) 8, [ProofOutcomeState](Trulic.Verification.VerificationPolicy.md#/declarations/function/50726f6f664f7574636f6d655374617465) 5, [SampledForallState](Trulic.Verification.VerificationPolicy.md#/declarations/function/53616d706c6564466f72616c6c5374617465) 6, [StateAfterResourceLoss](Trulic.Verification.VerificationPolicy.md#/declarations/function/537461746541667465725265736f757263654c6f7373) 8, [IsCacheable](Trulic.Verification.VerificationPolicy.md#/declarations/function/4973436163686561626c65) 4, [DiagnosticFor](Trulic.Verification.VerificationPolicy.md#/declarations/function/446961676e6f73746963466f72) 25, [RejectionVerdict](Trulic.Verification.VerificationPolicy.md#/declarations/function/52656a656374696f6e56657264696374) 10, [RejectionState](Trulic.Verification.VerificationPolicy.md#/declarations/function/52656a656374696f6e5374617465) 6, [FailingCount](Trulic.Verification.VerificationPolicy.md#/declarations/function/4661696c696e67436f756e74) 9, [VerifyExitCode](Trulic.Verification.VerificationPolicy.md#/declarations/function/56657269667945786974436f6465) 8, [BuildOutcome](Trulic.Verification.VerificationPolicy.md#/declarations/function/4275696c644f7574636f6d65) 4, [RouteEvidence](Trulic.Verification.VerificationPolicy.md#/declarations/function/526f75746545766964656e6365) 16, [LandingDiagnostic](Trulic.Verification.VerificationPolicy.md#/declarations/function/4c616e64696e67446961676e6f73746963) 6, [ResultCount](Trulic.Verification.VerificationPolicy.md#/declarations/alias/526573756c74436f756e74) 5)
- **Claims about all inputs:** none
- **Outcomes:** 106 of 106 with passing evidence (106 by examples: [RefusalOutcome](Trulic.Verification.VerificationPolicy.md#/declarations/function/5265667573616c4f7574636f6d65) 2, [DefectLabel](Trulic.Verification.VerificationPolicy.md#/declarations/function/4465666563744c6162656c) 4, [TrxOutcome](Trulic.Verification.VerificationPolicy.md#/declarations/function/5472784f7574636f6d65) 4, [JUnitOutcome](Trulic.Verification.VerificationPolicy.md#/declarations/function/4a556e69744f7574636f6d65) 4, [TestNodeOutcome](Trulic.Verification.VerificationPolicy.md#/declarations/function/546573744e6f64654f7574636f6d65) 4, [CountsAsFailure](Trulic.Verification.VerificationPolicy.md#/declarations/function/436f756e747341734661696c757265) 3, [CountsAsSkipped](Trulic.Verification.VerificationPolicy.md#/declarations/function/436f756e74734173536b6970706564) 2, [DocBadge](Trulic.Verification.VerificationPolicy.md#/declarations/function/446f634261646765) 4, [ForallDocBadge](Trulic.Verification.VerificationPolicy.md#/declarations/function/466f72616c6c446f634261646765) 3, [SeverityRank](Trulic.Verification.VerificationPolicy.md#/declarations/function/536576657269747952616e6b) 4, [WorstOf](Trulic.Verification.VerificationPolicy.md#/declarations/function/576f7273744f66) 2, [FoldWithUnanswered](Trulic.Verification.VerificationPolicy.md#/declarations/function/466f6c6457697468556e616e737765726564) 2, [ProofOutcomeState](Trulic.Verification.VerificationPolicy.md#/declarations/function/50726f6f664f7574636f6d655374617465) 5, [SampledForallState](Trulic.Verification.VerificationPolicy.md#/declarations/function/53616d706c6564466f72616c6c5374617465) 5, [StateAfterResourceLoss](Trulic.Verification.VerificationPolicy.md#/declarations/function/537461746541667465725265736f757263654c6f7373) 2, [IsCacheable](Trulic.Verification.VerificationPolicy.md#/declarations/function/4973436163686561626c65) 2, [DiagnosticFor](Trulic.Verification.VerificationPolicy.md#/declarations/function/446961676e6f73746963466f72) 16, [RejectionVerdict](Trulic.Verification.VerificationPolicy.md#/declarations/function/52656a656374696f6e56657264696374) 6, [RejectionState](Trulic.Verification.VerificationPolicy.md#/declarations/function/52656a656374696f6e5374617465) 6, [ResultCount](Trulic.Verification.VerificationPolicy.md#/declarations/alias/526573756c74436f756e74) 4, [FailingCount](Trulic.Verification.VerificationPolicy.md#/declarations/function/4661696c696e67436f756e74) 8, [VerifyExitCode](Trulic.Verification.VerificationPolicy.md#/declarations/function/56657269667945786974436f6465) 2, [BuildOutcome](Trulic.Verification.VerificationPolicy.md#/declarations/function/4275696c644f7574636f6d65) 4, [RouteEvidence](Trulic.Verification.VerificationPolicy.md#/declarations/function/526f75746545766964656e6365) 5, [LandingDiagnostic](Trulic.Verification.VerificationPolicy.md#/declarations/function/4c616e64696e67446961676e6f73746963) 3)
- **Would we notice a change?** [111 changes](Trulic.Verification.VerificationPolicy.md#/evidence) · 108 detected · 3 equivalent
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/5265667573616c4f7574636f6d65"></a>

### `pure RefusalOutcome`(kind: [RefusalKind](Trulic.Verification.VerificationPolicy.md#/declarations/union/5265667573616c4b696e64)): [ProofEngineOutcome](Trulic.Verification.VerificationPolicy.md#/declarations/union/50726f6f66456e67696e654f7574636f6d65)

Engine outcome for a refused proof: extern taint is permanently
undischargeable and must not be masked as an ordinary refusal, so it
keeps its own outcome (surfaced downstream as Unverified/TRULIC3013);
every widenable refusal reports the documented encoder boundary.

**Rule:** cases of `kind`

| case | result | shown by |
|---|---|---|
| `ExternTaint` | `ProofEngineOutcome.ExternTainted` | ["Refusal classification", row 3](Trulic.Verification.VerificationPolicy.md#/functions/RefusalOutcome/verify/1/row/3) |
| `_` | `ProofEngineOutcome.Refused` | ["Refusal classification", row 1](Trulic.Verification.VerificationPolicy.md#/functions/RefusalOutcome/verify/1/row/1), ["Refusal classification", row 2](Trulic.Verification.VerificationPolicy.md#/functions/RefusalOutcome/verify/1/row/2) |

**Verified behaviors:**

- **Refusal classification** _[verified]_ — listed examples checked
  - <a id="/functions/RefusalOutcome/verify/1/row/1"></a>`RefusalKind.Operator` == ProofEngineOutcome.Refused _[verified]_ — returned a value
  - <a id="/functions/RefusalOutcome/verify/1/row/2"></a>`RefusalKind.OutOfModule` == ProofEngineOutcome.Refused _[verified]_ — returned a value
  - <a id="/functions/RefusalOutcome/verify/1/row/3"></a>`RefusalKind.ExternTaint` == ProofEngineOutcome.ExternTainted _[verified]_ — returned a value

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 changes · 2 caught by examples

- `ProofEngineOutcome.ExternTainted -> ProofEngineOutcome.Verified` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.RefusalOutcome` ["Refusal classification", row 3](Trulic.Verification.VerificationPolicy.md#/functions/RefusalOutcome/verify/1/row/3)
- `ProofEngineOutcome.Refused -> ProofEngineOutcome.Unverified` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.RefusalOutcome` ["Refusal classification", row 1](Trulic.Verification.VerificationPolicy.md#/functions/RefusalOutcome/verify/1/row/1), `Trulic.Verification.VerificationPolicy.RefusalOutcome` ["Refusal classification", row 2](Trulic.Verification.VerificationPolicy.md#/functions/RefusalOutcome/verify/1/row/2)

<a id="/declarations/function/4465666563744c6162656c"></a>

### `pure DefectLabel`(kind: [DefectKind](Trulic.Verification.VerificationPolicy.md#/declarations/union/4465666563744b696e64)): `String`

The name a verdict prints for a defect (ADR-0009). One phrase per kind, so
a reader of a row learns which partial operation the run reached, and every
tier that names a defect reads the same phrase: the sampler's failed row
and the Z3 tier's refusal both render from here.

**Rule:** cases of `kind`

| case | result | shown by |
|---|---|---|
| `ArithmeticOverflow` | `"arithmetic overflow"` | ["the phrase per defect kind", row 1](Trulic.Verification.VerificationPolicy.md#/functions/DefectLabel/verify/1/row/1) |
| `DivisionByZero` | `"division by zero"` | ["the phrase per defect kind", row 2](Trulic.Verification.VerificationPolicy.md#/functions/DefectLabel/verify/1/row/2) |
| `OutOfBoundsIndex` | `"out-of-bounds indexing"` | ["the phrase per defect kind", row 3](Trulic.Verification.VerificationPolicy.md#/functions/DefectLabel/verify/1/row/3) |
| `NonRepresentableConversion` | `"non-representable conversion"` | ["the phrase per defect kind", row 4](Trulic.Verification.VerificationPolicy.md#/functions/DefectLabel/verify/1/row/4) |

**Verified behaviors:**

- **the phrase per defect kind** _[verified]_ — listed examples checked
  - <a id="/functions/DefectLabel/verify/1/row/1"></a>`DefectKind.ArithmeticOverflow` == "arithmetic overflow" _[verified]_ — returned `"arithmetic overflow"`
  - <a id="/functions/DefectLabel/verify/1/row/2"></a>`DefectKind.DivisionByZero` == "division by zero" _[verified]_ — returned `"division by zero"`
  - <a id="/functions/DefectLabel/verify/1/row/3"></a>`DefectKind.OutOfBoundsIndex` == "out-of-bounds indexing" _[verified]_ — returned `"out-of-bounds indexing"`
  - <a id="/functions/DefectLabel/verify/1/row/4"></a>`DefectKind.NonRepresentableConversion` == "non-representable conversion" _[verified]_ — returned `"non-representable conversion"`

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** No changes tested

<a id="/declarations/function/5472784f7574636f6d65"></a>

### `pure TrxOutcome`(state: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465)): `String`

TRX counts a failed or unverified example as a failure.
A mandatory obligation can fail even if all examples pass.
The build reserves `Error` for infrastructure failures.

**Rule:** cases of `state`

| case | result | shown by |
|---|---|---|
| `Verified` | `"Passed"` | ["TRX outcome per state", row 1](Trulic.Verification.VerificationPolicy.md#/functions/TrxOutcome/verify/1/row/1) |
| `Failed` | `"Failed"` | ["TRX outcome per state", row 2](Trulic.Verification.VerificationPolicy.md#/functions/TrxOutcome/verify/1/row/2) |
| `Unverified` | `"Failed"` | ["TRX outcome per state", row 3](Trulic.Verification.VerificationPolicy.md#/functions/TrxOutcome/verify/1/row/3) |
| `Refused` | `"NotExecuted"` | ["TRX outcome per state", row 4](Trulic.Verification.VerificationPolicy.md#/functions/TrxOutcome/verify/1/row/4) |

**Verified behaviors:**

- **TRX outcome per state** _[verified]_ — listed examples checked
  - <a id="/functions/TrxOutcome/verify/1/row/1"></a>`VerificationState.Verified` == "Passed" _[verified]_ — returned `"Passed"`
  - <a id="/functions/TrxOutcome/verify/1/row/2"></a>`VerificationState.Failed` == "Failed" _[verified]_ — returned `"Failed"`
  - <a id="/functions/TrxOutcome/verify/1/row/3"></a>`VerificationState.Unverified` == "Failed" _[verified]_ — returned `"Failed"`
  - <a id="/functions/TrxOutcome/verify/1/row/4"></a>`VerificationState.Refused` == "NotExecuted" _[verified]_ — returned `"NotExecuted"`

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** No changes tested

<a id="/declarations/function/4a556e69744f7574636f6d65"></a>

### `pure JUnitOutcome`(state: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465)): `String`

JUnit counts a failed or unverified example as a failure.
An optional refusal appears as a skipped claim.

**Rule:** cases of `state`

| case | result | shown by |
|---|---|---|
| `Verified` | `"passed"` | ["JUnit outcome per state", row 1](Trulic.Verification.VerificationPolicy.md#/functions/JUnitOutcome/verify/1/row/1) |
| `Failed` | `"failure"` | ["JUnit outcome per state", row 2](Trulic.Verification.VerificationPolicy.md#/functions/JUnitOutcome/verify/1/row/2) |
| `Unverified` | `"failure"` | ["JUnit outcome per state", row 3](Trulic.Verification.VerificationPolicy.md#/functions/JUnitOutcome/verify/1/row/3) |
| `Refused` | `"skipped"` | ["JUnit outcome per state", row 4](Trulic.Verification.VerificationPolicy.md#/functions/JUnitOutcome/verify/1/row/4) |

**Verified behaviors:**

- **JUnit outcome per state** _[verified]_ — listed examples checked
  - <a id="/functions/JUnitOutcome/verify/1/row/1"></a>`VerificationState.Verified` == "passed" _[verified]_ — returned `"passed"`
  - <a id="/functions/JUnitOutcome/verify/1/row/2"></a>`VerificationState.Failed` == "failure" _[verified]_ — returned `"failure"`
  - <a id="/functions/JUnitOutcome/verify/1/row/3"></a>`VerificationState.Unverified` == "failure" _[verified]_ — returned `"failure"`
  - <a id="/functions/JUnitOutcome/verify/1/row/4"></a>`VerificationState.Refused` == "skipped" _[verified]_ — returned `"skipped"`

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** No changes tested

<a id="/declarations/function/546573744e6f64654f7574636f6d65"></a>

### `pure TestNodeOutcome`(state: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465)): `String`

Test Explorer distinguishes an unverified example from a failed assertion (ADR-0025).

**Rule:** cases of `state`

| case | result | shown by |
|---|---|---|
| `Verified` | `"Passed"` | ["Test node outcome per state", row 1](Trulic.Verification.VerificationPolicy.md#/functions/TestNodeOutcome/verify/1/row/1) |
| `Failed` | `"Failed"` | ["Test node outcome per state", row 2](Trulic.Verification.VerificationPolicy.md#/functions/TestNodeOutcome/verify/1/row/2) |
| `Unverified` | `"Error"` | ["Test node outcome per state", row 3](Trulic.Verification.VerificationPolicy.md#/functions/TestNodeOutcome/verify/1/row/3) |
| `Refused` | `"Skipped"` | ["Test node outcome per state", row 4](Trulic.Verification.VerificationPolicy.md#/functions/TestNodeOutcome/verify/1/row/4) |

**Verified behaviors:**

- **Test node outcome per state** _[verified]_ — listed examples checked
  - <a id="/functions/TestNodeOutcome/verify/1/row/1"></a>`VerificationState.Verified` == "Passed" _[verified]_ — returned `"Passed"`
  - <a id="/functions/TestNodeOutcome/verify/1/row/2"></a>`VerificationState.Failed` == "Failed" _[verified]_ — returned `"Failed"`
  - <a id="/functions/TestNodeOutcome/verify/1/row/3"></a>`VerificationState.Unverified` == "Error" _[verified]_ — returned `"Error"`
  - <a id="/functions/TestNodeOutcome/verify/1/row/4"></a>`VerificationState.Refused` == "Skipped" _[verified]_ — returned `"Skipped"`

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** No changes tested

<a id="/declarations/function/436f756e747341734661696c757265"></a>

### `pure CountsAsFailure`(state: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465)): `Boolean`

Whether a state counts as a failure in export counters and summary
outcomes (TRX failed counter, JUnit failures attribute).

**Rule:** cases of `state`

| case | result | shown by |
|---|---|---|
| `Failed` | `true` | ["Failure counting per state", row 2](Trulic.Verification.VerificationPolicy.md#/functions/CountsAsFailure/verify/1/row/2) |
| `Unverified` | `true` | ["Failure counting per state", row 3](Trulic.Verification.VerificationPolicy.md#/functions/CountsAsFailure/verify/1/row/3) |
| `_` | `false` | ["Failure counting per state", row 1](Trulic.Verification.VerificationPolicy.md#/functions/CountsAsFailure/verify/1/row/1), ["Failure counting per state", row 4](Trulic.Verification.VerificationPolicy.md#/functions/CountsAsFailure/verify/1/row/4) |

**Used by:** [Trulic.Cli.ReportPolicy](Trulic.Cli.ReportPolicy.md)

**Called by Trulic functions:** [Trulic.Cli.ReportPolicy.Route](Trulic.Cli.ReportPolicy.md#/declarations/function/526f757465), [Trulic.Cli.ReportPolicy.Severity](Trulic.Cli.ReportPolicy.md#/declarations/function/5365766572697479)

**Verified behaviors:**

- **Failure counting per state** _[verified]_ — listed examples checked
  - <a id="/functions/CountsAsFailure/verify/1/row/1"></a>`VerificationState.Verified` == false _[verified]_ — returned `false`
  - <a id="/functions/CountsAsFailure/verify/1/row/2"></a>`VerificationState.Failed` == true _[verified]_ — returned `true`
  - <a id="/functions/CountsAsFailure/verify/1/row/3"></a>`VerificationState.Unverified` == true _[verified]_ — returned `true`
  - <a id="/functions/CountsAsFailure/verify/1/row/4"></a>`VerificationState.Refused` == false _[verified]_ — returned `false`

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 3 changes · 3 caught by examples

- `true -> false` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.CountsAsFailure` ["Failure counting per state", row 2](Trulic.Verification.VerificationPolicy.md#/functions/CountsAsFailure/verify/1/row/2)
- `true -> false` (occurrence 2) caught by `Trulic.Verification.VerificationPolicy.CountsAsFailure` ["Failure counting per state", row 3](Trulic.Verification.VerificationPolicy.md#/functions/CountsAsFailure/verify/1/row/3)
- `false -> true` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.CountsAsFailure` ["Failure counting per state", row 1](Trulic.Verification.VerificationPolicy.md#/functions/CountsAsFailure/verify/1/row/1), `Trulic.Verification.VerificationPolicy.CountsAsFailure` ["Failure counting per state", row 4](Trulic.Verification.VerificationPolicy.md#/functions/CountsAsFailure/verify/1/row/4)

<a id="/declarations/function/436f756e74734173536b6970706564"></a>

### `pure CountsAsSkipped`(state: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465)): `Boolean`

Whether a state counts as skipped in export counters (TRX notExecuted,
JUnit skipped).

**Rule:** cases of `state`

| case | result | shown by |
|---|---|---|
| `Refused` | `true` | ["Skip counting per state", row 4](Trulic.Verification.VerificationPolicy.md#/functions/CountsAsSkipped/verify/1/row/4) |
| `_` | `false` | ["Skip counting per state", row 1](Trulic.Verification.VerificationPolicy.md#/functions/CountsAsSkipped/verify/1/row/1), ["Skip counting per state", row 2](Trulic.Verification.VerificationPolicy.md#/functions/CountsAsSkipped/verify/1/row/2), ["Skip counting per state", row 3](Trulic.Verification.VerificationPolicy.md#/functions/CountsAsSkipped/verify/1/row/3) |

**Verified behaviors:**

- **Skip counting per state** _[verified]_ — listed examples checked
  - <a id="/functions/CountsAsSkipped/verify/1/row/1"></a>`VerificationState.Verified` == false _[verified]_ — returned `false`
  - <a id="/functions/CountsAsSkipped/verify/1/row/2"></a>`VerificationState.Failed` == false _[verified]_ — returned `false`
  - <a id="/functions/CountsAsSkipped/verify/1/row/3"></a>`VerificationState.Unverified` == false _[verified]_ — returned `false`
  - <a id="/functions/CountsAsSkipped/verify/1/row/4"></a>`VerificationState.Refused` == true _[verified]_ — returned `true`

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 changes · 2 caught by examples

- `true -> false` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.CountsAsSkipped` ["Skip counting per state", row 4](Trulic.Verification.VerificationPolicy.md#/functions/CountsAsSkipped/verify/1/row/4)
- `false -> true` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.CountsAsSkipped` ["Skip counting per state", row 1](Trulic.Verification.VerificationPolicy.md#/functions/CountsAsSkipped/verify/1/row/1), `Trulic.Verification.VerificationPolicy.CountsAsSkipped` ["Skip counting per state", row 2](Trulic.Verification.VerificationPolicy.md#/functions/CountsAsSkipped/verify/1/row/2), `Trulic.Verification.VerificationPolicy.CountsAsSkipped` ["Skip counting per state", row 3](Trulic.Verification.VerificationPolicy.md#/functions/CountsAsSkipped/verify/1/row/3)

<a id="/declarations/function/446f634261646765"></a>

### `pure DocBadge`(state: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465)): [ClaimBadge](Trulic.Verification.VerificationPolicy.md#/declarations/union/436c61696d4261646765)

The badge of a verify block's outcome in the docs (#407).

**Rule:** cases of `state`

| case | result | shown by |
|---|---|---|
| `Verified` | `ClaimBadge.Verified` | ["Doc badge per state", row 1](Trulic.Verification.VerificationPolicy.md#/functions/DocBadge/verify/1/row/1) |
| `Failed` | `ClaimBadge.Failed` | ["Doc badge per state", row 2](Trulic.Verification.VerificationPolicy.md#/functions/DocBadge/verify/1/row/2), ["Forall badge per state", row 3](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/3), ["Forall badge per state", row 4](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/4) |
| `Unverified` | `ClaimBadge.Unverified` | ["Doc badge per state", row 3](Trulic.Verification.VerificationPolicy.md#/functions/DocBadge/verify/1/row/3), ["Forall badge per state", row 5](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/5), ["Forall badge per state", row 6](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/6) |
| `Refused` | `ClaimBadge.Refused` | ["Doc badge per state", row 4](Trulic.Verification.VerificationPolicy.md#/functions/DocBadge/verify/1/row/4), ["Forall badge per state", row 7](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/7), ["Forall badge per state", row 8](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/8) |

**Called by Trulic functions:** [Trulic.Verification.VerificationPolicy.ForallDocBadge](Trulic.Verification.VerificationPolicy.md#/declarations/function/466f72616c6c446f634261646765)

**Verified behaviors:**

- **Doc badge per state** _[verified]_ — listed examples checked
  - <a id="/functions/DocBadge/verify/1/row/1"></a>`VerificationState.Verified` == ClaimBadge.Verified _[verified]_ — returned a value
  - <a id="/functions/DocBadge/verify/1/row/2"></a>`VerificationState.Failed` == ClaimBadge.Failed _[verified]_ — returned a value
  - <a id="/functions/DocBadge/verify/1/row/3"></a>`VerificationState.Unverified` == ClaimBadge.Unverified _[verified]_ — returned a value
  - <a id="/functions/DocBadge/verify/1/row/4"></a>`VerificationState.Refused` == ClaimBadge.Refused _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** 4 changes · 4 caught by examples

- `ClaimBadge.Verified -> ClaimBadge.Proven` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.DocBadge` ["Doc badge per state", row 1](Trulic.Verification.VerificationPolicy.md#/functions/DocBadge/verify/1/row/1)
- `ClaimBadge.Failed -> ClaimBadge.Verified` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.DocBadge` ["Doc badge per state", row 2](Trulic.Verification.VerificationPolicy.md#/functions/DocBadge/verify/1/row/2), `Trulic.Verification.VerificationPolicy.ForallDocBadge` ["Forall badge per state", row 3](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/3), `Trulic.Verification.VerificationPolicy.ForallDocBadge` ["Forall badge per state", row 4](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/4)
- `ClaimBadge.Unverified -> ClaimBadge.Failed` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.DocBadge` ["Doc badge per state", row 3](Trulic.Verification.VerificationPolicy.md#/functions/DocBadge/verify/1/row/3), `Trulic.Verification.VerificationPolicy.ForallDocBadge` ["Forall badge per state", row 5](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/5), `Trulic.Verification.VerificationPolicy.ForallDocBadge` ["Forall badge per state", row 6](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/6)
- `ClaimBadge.Refused -> ClaimBadge.Unverified` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.DocBadge` ["Doc badge per state", row 4](Trulic.Verification.VerificationPolicy.md#/functions/DocBadge/verify/1/row/4), `Trulic.Verification.VerificationPolicy.ForallDocBadge` ["Forall badge per state", row 7](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/7), `Trulic.Verification.VerificationPolicy.ForallDocBadge` ["Forall badge per state", row 8](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/8)

<a id="/declarations/function/466f72616c6c446f634261646765"></a>

### `pure ForallDocBadge`(state: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465), sampled: `Boolean`): [ClaimBadge](Trulic.Verification.VerificationPolicy.md#/declarations/union/436c61696d4261646765)

The badge of a forall claim's outcome in the docs. A Verified claim is
Proven when Z3 proved it and Sampled when Z3 refused and the sampler
held; the doc model carries the case count beside Sampled.

**Rule:** decision table

| `state` | `sampled` | result | shown by |
|---|---|---|---|
| `Verified` | `false` | `ClaimBadge.Proven` | ["Forall badge per state", row 1](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/1) |
| `Verified` | `true` | `ClaimBadge.Sampled` | ["Forall badge per state", row 2](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/2) |
| `_` | `_` | `DocBadge(state)` | ["Forall badge per state", row 3](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/3), ["Forall badge per state", row 4](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/4), ["Forall badge per state", row 5](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/5), ["Forall badge per state", row 6](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/6), ["Forall badge per state", row 7](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/7), ["Forall badge per state", row 8](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/8) |

**Calls:** [Trulic.Verification.VerificationPolicy.DocBadge](Trulic.Verification.VerificationPolicy.md#/declarations/function/446f634261646765)

**Verified behaviors:**

- **Forall badge per state** _[verified]_ — listed examples checked
  - <a id="/functions/ForallDocBadge/verify/1/row/1"></a>`(VerificationState.Verified, false)` == ClaimBadge.Proven _[verified]_ — returned a value
  - <a id="/functions/ForallDocBadge/verify/1/row/2"></a>`(VerificationState.Verified, true)` == ClaimBadge.Sampled _[verified]_ — returned a value
  - <a id="/functions/ForallDocBadge/verify/1/row/3"></a>`(VerificationState.Failed, false)` == ClaimBadge.Failed _[verified]_ — returned a value
  - <a id="/functions/ForallDocBadge/verify/1/row/4"></a>`(VerificationState.Failed, true)` == ClaimBadge.Failed _[verified]_ — returned a value
  - <a id="/functions/ForallDocBadge/verify/1/row/5"></a>`(VerificationState.Unverified, false)` == ClaimBadge.Unverified _[verified]_ — returned a value
  - <a id="/functions/ForallDocBadge/verify/1/row/6"></a>`(VerificationState.Unverified, true)` == ClaimBadge.Unverified _[verified]_ — returned a value
  - <a id="/functions/ForallDocBadge/verify/1/row/7"></a>`(VerificationState.Refused, false)` == ClaimBadge.Refused _[verified]_ — returned a value
  - <a id="/functions/ForallDocBadge/verify/1/row/8"></a>`(VerificationState.Refused, true)` == ClaimBadge.Refused _[verified]_ — returned a value

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 2 changes · 2 caught by examples

- `ClaimBadge.Proven -> ClaimBadge.Sampled` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.ForallDocBadge` ["Forall badge per state", row 1](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/1)
- `ClaimBadge.Sampled -> ClaimBadge.Refused` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.ForallDocBadge` ["Forall badge per state", row 2](Trulic.Verification.VerificationPolicy.md#/functions/ForallDocBadge/verify/1/row/2)

<a id="/declarations/function/536576657269747952616e6b"></a>

### `pure SeverityRank`(state: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465)): `Integer`

Badge precedence when folding several assertion outcomes into one
block-level status: failed > unverified > refused > verified.

**Rule:** cases of `state`

| case | result | shown by |
|---|---|---|
| `Failed` | `3` | ["Unanswered claim contributes Unverified", row 8](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/8), ["Precedence ranks", row 1](Trulic.Verification.VerificationPolicy.md#/functions/SeverityRank/verify/1/row/1), ["Worst outcome wins", row 1](Trulic.Verification.VerificationPolicy.md#/functions/WorstOf/verify/1/row/1) |
| `Unverified` | `2` | ["Unanswered claim contributes Unverified", row 5](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/5), ["Unanswered claim contributes Unverified", row 6](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/6), ["Unanswered claim contributes Unverified", row 7](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/7), ["Unanswered claim contributes Unverified", row 8](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/8), ["Precedence ranks", row 2](Trulic.Verification.VerificationPolicy.md#/functions/SeverityRank/verify/1/row/2), ["Worst outcome wins", row 2](Trulic.Verification.VerificationPolicy.md#/functions/WorstOf/verify/1/row/2) |
| `Refused` | `1` | ["Unanswered claim contributes Unverified", row 6](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/6), ["Precedence ranks", row 3](Trulic.Verification.VerificationPolicy.md#/functions/SeverityRank/verify/1/row/3), ["Worst outcome wins", row 2](Trulic.Verification.VerificationPolicy.md#/functions/WorstOf/verify/1/row/2), ["Worst outcome wins", row 3](Trulic.Verification.VerificationPolicy.md#/functions/WorstOf/verify/1/row/3) |
| `Verified` | `0` | ["Unanswered claim contributes Unverified", row 5](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/5), ["Precedence ranks", row 4](Trulic.Verification.VerificationPolicy.md#/functions/SeverityRank/verify/1/row/4), ["Worst outcome wins", row 1](Trulic.Verification.VerificationPolicy.md#/functions/WorstOf/verify/1/row/1), ["Worst outcome wins", row 3](Trulic.Verification.VerificationPolicy.md#/functions/WorstOf/verify/1/row/3), ["Worst outcome wins", row 4](Trulic.Verification.VerificationPolicy.md#/functions/WorstOf/verify/1/row/4) |

**Called by Trulic functions:** [Trulic.Verification.VerificationPolicy.WorstOf](Trulic.Verification.VerificationPolicy.md#/declarations/function/576f7273744f66)

**Verified behaviors:**

- **Precedence ranks** _[verified]_ — listed examples checked
  - <a id="/functions/SeverityRank/verify/1/row/1"></a>`VerificationState.Failed` == 3 _[verified]_ — returned `3`
  - <a id="/functions/SeverityRank/verify/1/row/2"></a>`VerificationState.Unverified` == 2 _[verified]_ — returned `2`
  - <a id="/functions/SeverityRank/verify/1/row/3"></a>`VerificationState.Refused` == 1 _[verified]_ — returned `1`
  - <a id="/functions/SeverityRank/verify/1/row/4"></a>`VerificationState.Verified` == 0 _[verified]_ — returned `0`

**Discovered limits**

Trulic found these limits in the current code. The author does not require them.

- Every result is at most 3.
- Every result is at least 0.

_Proven for every input that the rule accepts, and checked by running 200 inputs. This does not show that any input reaches 3 or 0._

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** No changes tested

<a id="/declarations/function/576f7273744f66"></a>

### `pure WorstOf`(a: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465), b: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465)): [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465)

Fold two outcomes into the one that dominates the block badge.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| `SeverityRank(a) >= SeverityRank(b)` | `a` | ["Unanswered claim contributes Unverified", row 7](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/7), ["Unanswered claim contributes Unverified", row 8](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/8), ["Worst outcome wins", row 2](Trulic.Verification.VerificationPolicy.md#/functions/WorstOf/verify/1/row/2), ["Worst outcome wins", row 3](Trulic.Verification.VerificationPolicy.md#/functions/WorstOf/verify/1/row/3), ["Worst outcome wins", row 4](Trulic.Verification.VerificationPolicy.md#/functions/WorstOf/verify/1/row/4) |
| _otherwise_ | `b` | ["Unanswered claim contributes Unverified", row 5](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/5), ["Unanswered claim contributes Unverified", row 6](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/6), ["Worst outcome wins", row 1](Trulic.Verification.VerificationPolicy.md#/functions/WorstOf/verify/1/row/1) |

**Calls:** [Trulic.Verification.VerificationPolicy.SeverityRank](Trulic.Verification.VerificationPolicy.md#/declarations/function/536576657269747952616e6b)

**Called by Trulic functions:** [Trulic.Verification.VerificationPolicy.FoldWithUnanswered](Trulic.Verification.VerificationPolicy.md#/declarations/function/466f6c6457697468556e616e737765726564)

**Verified behaviors:**

- **Worst outcome wins** _[verified]_ — listed examples checked
  - <a id="/functions/WorstOf/verify/1/row/1"></a>`(a: VerificationState.Verified, b: VerificationState.Failed)` == VerificationState.Failed _[verified]_ — returned a value
  - <a id="/functions/WorstOf/verify/1/row/2"></a>`(a: VerificationState.Unverified, b: VerificationState.Refused)` == VerificationState.Unverified _[verified]_ — returned a value
  - <a id="/functions/WorstOf/verify/1/row/3"></a>`(a: VerificationState.Refused, b: VerificationState.Verified)` == VerificationState.Refused _[verified]_ — returned a value
  - <a id="/functions/WorstOf/verify/1/row/4"></a>`(a: VerificationState.Verified, b: VerificationState.Verified)` == VerificationState.Verified _[verified]_ — returned a value

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 changes · 2 proved equivalent

<a id="/declarations/function/466f6c6457697468556e616e737765726564"></a>

### `pure FoldWithUnanswered`(answered: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465), hasUnanswered: `Boolean`): [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465)

Fold a module's answered worst outcome with whether the module also
declares a claim the run never answered (ADR-0002, #930, #940). An
unanswered claim contributes Unverified, so Failed still dominates while
Verified and Refused cannot hide an unanswered claim.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| hasUnanswered is true (`hasUnanswered`) | `WorstOf(answered, VerificationState.Unverified)` | ["Unanswered claim contributes Unverified", row 5](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/5), ["Unanswered claim contributes Unverified", row 6](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/6), ["Unanswered claim contributes Unverified", row 7](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/7), ["Unanswered claim contributes Unverified", row 8](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/8) |
| hasUnanswered is false | `answered` | ["Unanswered claim contributes Unverified", row 1](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/1), ["Unanswered claim contributes Unverified", row 2](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/2), ["Unanswered claim contributes Unverified", row 3](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/3), ["Unanswered claim contributes Unverified", row 4](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/4) |

**Calls:** [Trulic.Verification.VerificationPolicy.WorstOf](Trulic.Verification.VerificationPolicy.md#/declarations/function/576f7273744f66)

**Verified behaviors:**

- **Unanswered claim contributes Unverified** _[verified]_ — listed examples checked
  - <a id="/functions/FoldWithUnanswered/verify/1/row/1"></a>`(answered: VerificationState.Verified, hasUnanswered: false)` == VerificationState.Verified _[verified]_ — returned a value
  - <a id="/functions/FoldWithUnanswered/verify/1/row/2"></a>`(answered: VerificationState.Refused, hasUnanswered: false)` == VerificationState.Refused _[verified]_ — returned a value
  - <a id="/functions/FoldWithUnanswered/verify/1/row/3"></a>`(answered: VerificationState.Unverified, hasUnanswered: false)` == VerificationState.Unverified _[verified]_ — returned a value
  - <a id="/functions/FoldWithUnanswered/verify/1/row/4"></a>`(answered: VerificationState.Failed, hasUnanswered: false)` == VerificationState.Failed _[verified]_ — returned a value
  - <a id="/functions/FoldWithUnanswered/verify/1/row/5"></a>`(answered: VerificationState.Verified, hasUnanswered: true)` == VerificationState.Unverified _[verified]_ — returned a value
  - <a id="/functions/FoldWithUnanswered/verify/1/row/6"></a>`(answered: VerificationState.Refused, hasUnanswered: true)` == VerificationState.Unverified _[verified]_ — returned a value
  - <a id="/functions/FoldWithUnanswered/verify/1/row/7"></a>`(answered: VerificationState.Unverified, hasUnanswered: true)` == VerificationState.Unverified _[verified]_ — returned a value
  - <a id="/functions/FoldWithUnanswered/verify/1/row/8"></a>`(answered: VerificationState.Failed, hasUnanswered: true)` == VerificationState.Failed _[verified]_ — returned a value

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 3 changes · 2 caught by examples · 1 proved equivalent

- `hasUnanswered ? … -> !hasUnanswered ? …` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.FoldWithUnanswered` ["Unanswered claim contributes Unverified", row 1](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/1), `Trulic.Verification.VerificationPolicy.FoldWithUnanswered` ["Unanswered claim contributes Unverified", row 2](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/2), `Trulic.Verification.VerificationPolicy.FoldWithUnanswered` ["Unanswered claim contributes Unverified", row 5](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/5), `Trulic.Verification.VerificationPolicy.FoldWithUnanswered` ["Unanswered claim contributes Unverified", row 6](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/6)
- `VerificationState.Unverified -> VerificationState.Refused` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.FoldWithUnanswered` ["Unanswered claim contributes Unverified", row 5](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/5), `Trulic.Verification.VerificationPolicy.FoldWithUnanswered` ["Unanswered claim contributes Unverified", row 6](Trulic.Verification.VerificationPolicy.md#/functions/FoldWithUnanswered/verify/1/row/6)

<a id="/declarations/function/50726f6f664f7574636f6d655374617465"></a>

### `pure ProofOutcomeState`(outcome: [ProofEngineOutcome](Trulic.Verification.VerificationPolicy.md#/declarations/union/50726f6f66456e67696e654f7574636f6d65)): [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465)

Map a proof-discharge engine outcome onto the four-state model.
ExternTainted is exactly Unverified's documented meaning (ADR-0002):
the claim is not discharged and never will be by this route.

**Rule:** cases of `outcome`

| case | result | shown by |
|---|---|---|
| `Verified` | `VerificationState.Verified` | ["Engine outcome classification", row 1](Trulic.Verification.VerificationPolicy.md#/functions/ProofOutcomeState/verify/1/row/1) |
| `Failed` | `VerificationState.Failed` | ["Engine outcome classification", row 2](Trulic.Verification.VerificationPolicy.md#/functions/ProofOutcomeState/verify/1/row/2) |
| `Refused` | `VerificationState.Refused` | ["Engine outcome classification", row 3](Trulic.Verification.VerificationPolicy.md#/functions/ProofOutcomeState/verify/1/row/3) |
| `Unverified` | `VerificationState.Unverified` | ["Engine outcome classification", row 4](Trulic.Verification.VerificationPolicy.md#/functions/ProofOutcomeState/verify/1/row/4) |
| `ExternTainted` | `VerificationState.Unverified` | ["Engine outcome classification", row 5](Trulic.Verification.VerificationPolicy.md#/functions/ProofOutcomeState/verify/1/row/5) |

**Verified behaviors:**

- **Engine outcome classification** _[verified]_ — listed examples checked
  - <a id="/functions/ProofOutcomeState/verify/1/row/1"></a>`ProofEngineOutcome.Verified` == VerificationState.Verified _[verified]_ — returned a value
  - <a id="/functions/ProofOutcomeState/verify/1/row/2"></a>`ProofEngineOutcome.Failed` == VerificationState.Failed _[verified]_ — returned a value
  - <a id="/functions/ProofOutcomeState/verify/1/row/3"></a>`ProofEngineOutcome.Refused` == VerificationState.Refused _[verified]_ — returned a value
  - <a id="/functions/ProofOutcomeState/verify/1/row/4"></a>`ProofEngineOutcome.Unverified` == VerificationState.Unverified _[verified]_ — returned a value
  - <a id="/functions/ProofOutcomeState/verify/1/row/5"></a>`ProofEngineOutcome.ExternTainted` == VerificationState.Unverified _[verified]_ — returned a value

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 5 changes · 5 caught by examples

- `VerificationState.Verified -> VerificationState.Failed` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.ProofOutcomeState` ["Engine outcome classification", row 1](Trulic.Verification.VerificationPolicy.md#/functions/ProofOutcomeState/verify/1/row/1)
- `VerificationState.Failed -> VerificationState.Unverified` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.ProofOutcomeState` ["Engine outcome classification", row 2](Trulic.Verification.VerificationPolicy.md#/functions/ProofOutcomeState/verify/1/row/2)
- `VerificationState.Refused -> VerificationState.Verified` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.ProofOutcomeState` ["Engine outcome classification", row 3](Trulic.Verification.VerificationPolicy.md#/functions/ProofOutcomeState/verify/1/row/3)
- `VerificationState.Unverified -> VerificationState.Refused` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.ProofOutcomeState` ["Engine outcome classification", row 4](Trulic.Verification.VerificationPolicy.md#/functions/ProofOutcomeState/verify/1/row/4)
- `VerificationState.Unverified -> VerificationState.Refused` (occurrence 2) caught by `Trulic.Verification.VerificationPolicy.ProofOutcomeState` ["Engine outcome classification", row 5](Trulic.Verification.VerificationPolicy.md#/functions/ProofOutcomeState/verify/1/row/5)

<a id="/declarations/function/53616d706c6564466f72616c6c5374617465"></a>

### `pure SampledForallState`(sampled: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465), missingEvidence: `Boolean`): [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465)

The state of a forall claim Z3 refused, from the sampler's state (#922).
A rejected filter or a completed sample that misses an assertion leaves the claim unverified.
An unsupported generator leaves the proof refusal in place.

**Rule:** cases of `sampled`

| case | result | shown by |
|---|---|---|
| `Verified` | `VerificationState.Verified` | ["Sampler outcome after a Z3 refusal", row 1](Trulic.Verification.VerificationPolicy.md#/functions/SampledForallState/verify/1/row/1) |
| `Failed` | `VerificationState.Failed` | ["Sampler outcome after a Z3 refusal", row 2](Trulic.Verification.VerificationPolicy.md#/functions/SampledForallState/verify/1/row/2) |
| `_` | `missingEvidence ? VerificationState.Unverified : VerificationState.Refused` | ["Sampler outcome after a Z3 refusal", row 3](Trulic.Verification.VerificationPolicy.md#/functions/SampledForallState/verify/1/row/3), ["Sampler outcome after a Z3 refusal", row 4](Trulic.Verification.VerificationPolicy.md#/functions/SampledForallState/verify/1/row/4), ["Sampler outcome after a Z3 refusal", row 5](Trulic.Verification.VerificationPolicy.md#/functions/SampledForallState/verify/1/row/5), ["Sampler outcome after a Z3 refusal", row 6](Trulic.Verification.VerificationPolicy.md#/functions/SampledForallState/verify/1/row/6) |

**Verified behaviors:**

- **Sampler outcome after a Z3 refusal** _[verified]_ — listed examples checked
  - <a id="/functions/SampledForallState/verify/1/row/1"></a>`(VerificationState.Verified, false)` == VerificationState.Verified _[verified]_ — returned a value
  - <a id="/functions/SampledForallState/verify/1/row/2"></a>`(VerificationState.Failed, false)` == VerificationState.Failed _[verified]_ — returned a value
  - <a id="/functions/SampledForallState/verify/1/row/3"></a>`(VerificationState.Refused, false)` == VerificationState.Refused _[verified]_ — returned a value
  - <a id="/functions/SampledForallState/verify/1/row/4"></a>`(VerificationState.Refused, true)` == VerificationState.Unverified _[verified]_ — returned a value
  - <a id="/functions/SampledForallState/verify/1/row/5"></a>`(VerificationState.Unverified, false)` == VerificationState.Refused _[verified]_ — returned a value
  - <a id="/functions/SampledForallState/verify/1/row/6"></a>`(VerificationState.Unverified, true)` == VerificationState.Unverified _[verified]_ — returned a value

**Evidence:** 5 outcomes · 5 by rows · CC 4

**Mutation:** 5 changes · 5 caught by examples

- `VerificationState.Verified -> VerificationState.Failed` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.SampledForallState` ["Sampler outcome after a Z3 refusal", row 1](Trulic.Verification.VerificationPolicy.md#/functions/SampledForallState/verify/1/row/1)
- `VerificationState.Failed -> VerificationState.Unverified` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.SampledForallState` ["Sampler outcome after a Z3 refusal", row 2](Trulic.Verification.VerificationPolicy.md#/functions/SampledForallState/verify/1/row/2)
- `missingEvidence ? … -> !missingEvidence ? …` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.SampledForallState` ["Sampler outcome after a Z3 refusal", row 3](Trulic.Verification.VerificationPolicy.md#/functions/SampledForallState/verify/1/row/3), `Trulic.Verification.VerificationPolicy.SampledForallState` ["Sampler outcome after a Z3 refusal", row 4](Trulic.Verification.VerificationPolicy.md#/functions/SampledForallState/verify/1/row/4), `Trulic.Verification.VerificationPolicy.SampledForallState` ["Sampler outcome after a Z3 refusal", row 5](Trulic.Verification.VerificationPolicy.md#/functions/SampledForallState/verify/1/row/5), `Trulic.Verification.VerificationPolicy.SampledForallState` ["Sampler outcome after a Z3 refusal", row 6](Trulic.Verification.VerificationPolicy.md#/functions/SampledForallState/verify/1/row/6)
- `VerificationState.Unverified -> VerificationState.Refused` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.SampledForallState` ["Sampler outcome after a Z3 refusal", row 4](Trulic.Verification.VerificationPolicy.md#/functions/SampledForallState/verify/1/row/4), `Trulic.Verification.VerificationPolicy.SampledForallState` ["Sampler outcome after a Z3 refusal", row 6](Trulic.Verification.VerificationPolicy.md#/functions/SampledForallState/verify/1/row/6)
- `VerificationState.Refused -> VerificationState.Verified` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.SampledForallState` ["Sampler outcome after a Z3 refusal", row 3](Trulic.Verification.VerificationPolicy.md#/functions/SampledForallState/verify/1/row/3), `Trulic.Verification.VerificationPolicy.SampledForallState` ["Sampler outcome after a Z3 refusal", row 5](Trulic.Verification.VerificationPolicy.md#/functions/SampledForallState/verify/1/row/5)

<a id="/declarations/function/537461746541667465725265736f757263654c6f7373"></a>

### `pure StateAfterResourceLoss`(state: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465), resourceLoss: `Boolean`): [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465)

Resource loss leaves no completed verification outcome.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| resourceLoss is true (`resourceLoss`) | `VerificationState.Unverified` | ["Reported state", row 5](Trulic.Verification.VerificationPolicy.md#/functions/StateAfterResourceLoss/verify/1/row/5), ["Reported state", row 6](Trulic.Verification.VerificationPolicy.md#/functions/StateAfterResourceLoss/verify/1/row/6), ["Reported state", row 7](Trulic.Verification.VerificationPolicy.md#/functions/StateAfterResourceLoss/verify/1/row/7), ["Reported state", row 8](Trulic.Verification.VerificationPolicy.md#/functions/StateAfterResourceLoss/verify/1/row/8) |
| resourceLoss is false | `state` | ["Reported state", row 1](Trulic.Verification.VerificationPolicy.md#/functions/StateAfterResourceLoss/verify/1/row/1), ["Reported state", row 2](Trulic.Verification.VerificationPolicy.md#/functions/StateAfterResourceLoss/verify/1/row/2), ["Reported state", row 3](Trulic.Verification.VerificationPolicy.md#/functions/StateAfterResourceLoss/verify/1/row/3), ["Reported state", row 4](Trulic.Verification.VerificationPolicy.md#/functions/StateAfterResourceLoss/verify/1/row/4) |

**Verified behaviors:**

- **Reported state** _[verified]_ — listed examples checked
  - <a id="/functions/StateAfterResourceLoss/verify/1/row/1"></a>`(VerificationState.Verified, false)` == VerificationState.Verified _[verified]_ — returned a value
  - <a id="/functions/StateAfterResourceLoss/verify/1/row/2"></a>`(VerificationState.Failed, false)` == VerificationState.Failed _[verified]_ — returned a value
  - <a id="/functions/StateAfterResourceLoss/verify/1/row/3"></a>`(VerificationState.Refused, false)` == VerificationState.Refused _[verified]_ — returned a value
  - <a id="/functions/StateAfterResourceLoss/verify/1/row/4"></a>`(VerificationState.Unverified, false)` == VerificationState.Unverified _[verified]_ — returned a value
  - <a id="/functions/StateAfterResourceLoss/verify/1/row/5"></a>`(VerificationState.Verified, true)` == VerificationState.Unverified _[verified]_ — returned a value
  - <a id="/functions/StateAfterResourceLoss/verify/1/row/6"></a>`(VerificationState.Failed, true)` == VerificationState.Unverified _[verified]_ — returned a value
  - <a id="/functions/StateAfterResourceLoss/verify/1/row/7"></a>`(VerificationState.Refused, true)` == VerificationState.Unverified _[verified]_ — returned a value
  - <a id="/functions/StateAfterResourceLoss/verify/1/row/8"></a>`(VerificationState.Unverified, true)` == VerificationState.Unverified _[verified]_ — returned a value

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 changes · 2 caught by examples

- `resourceLoss ? … -> !resourceLoss ? …` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.StateAfterResourceLoss` ["Reported state", row 1](Trulic.Verification.VerificationPolicy.md#/functions/StateAfterResourceLoss/verify/1/row/1), `Trulic.Verification.VerificationPolicy.StateAfterResourceLoss` ["Reported state", row 2](Trulic.Verification.VerificationPolicy.md#/functions/StateAfterResourceLoss/verify/1/row/2), `Trulic.Verification.VerificationPolicy.StateAfterResourceLoss` ["Reported state", row 3](Trulic.Verification.VerificationPolicy.md#/functions/StateAfterResourceLoss/verify/1/row/3), `Trulic.Verification.VerificationPolicy.StateAfterResourceLoss` ["Reported state", row 5](Trulic.Verification.VerificationPolicy.md#/functions/StateAfterResourceLoss/verify/1/row/5), `Trulic.Verification.VerificationPolicy.StateAfterResourceLoss` ["Reported state", row 6](Trulic.Verification.VerificationPolicy.md#/functions/StateAfterResourceLoss/verify/1/row/6), `Trulic.Verification.VerificationPolicy.StateAfterResourceLoss` ["Reported state", row 7](Trulic.Verification.VerificationPolicy.md#/functions/StateAfterResourceLoss/verify/1/row/7)
- `VerificationState.Unverified -> VerificationState.Refused` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.StateAfterResourceLoss` ["Reported state", row 5](Trulic.Verification.VerificationPolicy.md#/functions/StateAfterResourceLoss/verify/1/row/5), `Trulic.Verification.VerificationPolicy.StateAfterResourceLoss` ["Reported state", row 6](Trulic.Verification.VerificationPolicy.md#/functions/StateAfterResourceLoss/verify/1/row/6), `Trulic.Verification.VerificationPolicy.StateAfterResourceLoss` ["Reported state", row 7](Trulic.Verification.VerificationPolicy.md#/functions/StateAfterResourceLoss/verify/1/row/7), `Trulic.Verification.VerificationPolicy.StateAfterResourceLoss` ["Reported state", row 8](Trulic.Verification.VerificationPolicy.md#/functions/StateAfterResourceLoss/verify/1/row/8)

<a id="/declarations/function/4973436163686561626c65"></a>

### `pure IsCacheable`(state: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465)): `Boolean`

Whether a claim outcome may enter the proof cache. Unverified is
excluded: it can be transient (a Z3 timeout under load), and freezing
it under the logic-hash key would stop an idle machine ever retrying
until the logic changes (#392).

**Rule:** cases of `state`

| case | result | shown by |
|---|---|---|
| `Unverified` | `false` | ["Cache eligibility per state", row 4](Trulic.Verification.VerificationPolicy.md#/functions/IsCacheable/verify/1/row/4) |
| `_` | `true` | ["Cache eligibility per state", row 1](Trulic.Verification.VerificationPolicy.md#/functions/IsCacheable/verify/1/row/1), ["Cache eligibility per state", row 2](Trulic.Verification.VerificationPolicy.md#/functions/IsCacheable/verify/1/row/2), ["Cache eligibility per state", row 3](Trulic.Verification.VerificationPolicy.md#/functions/IsCacheable/verify/1/row/3) |

**Verified behaviors:**

- **Cache eligibility per state** _[verified]_ — listed examples checked
  - <a id="/functions/IsCacheable/verify/1/row/1"></a>`VerificationState.Verified` == true _[verified]_ — returned `true`
  - <a id="/functions/IsCacheable/verify/1/row/2"></a>`VerificationState.Failed` == true _[verified]_ — returned `true`
  - <a id="/functions/IsCacheable/verify/1/row/3"></a>`VerificationState.Refused` == true _[verified]_ — returned `true`
  - <a id="/functions/IsCacheable/verify/1/row/4"></a>`VerificationState.Unverified` == false _[verified]_ — returned `false`

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 changes · 2 caught by examples

- `false -> true` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.IsCacheable` ["Cache eligibility per state", row 4](Trulic.Verification.VerificationPolicy.md#/functions/IsCacheable/verify/1/row/4)
- `true -> false` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.IsCacheable` ["Cache eligibility per state", row 1](Trulic.Verification.VerificationPolicy.md#/functions/IsCacheable/verify/1/row/1), `Trulic.Verification.VerificationPolicy.IsCacheable` ["Cache eligibility per state", row 2](Trulic.Verification.VerificationPolicy.md#/functions/IsCacheable/verify/1/row/2), `Trulic.Verification.VerificationPolicy.IsCacheable` ["Cache eligibility per state", row 3](Trulic.Verification.VerificationPolicy.md#/functions/IsCacheable/verify/1/row/3)

<a id="/declarations/function/446961676e6f73746963466f72"></a>

### `pure DiagnosticFor`(kind: [ClaimKind](Trulic.Verification.VerificationPolicy.md#/declarations/union/436c61696d4b696e64), state: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465), externTaint: `Boolean`, transient: `Boolean`, defectReachable: `Boolean`, assumptionEvidence: `Boolean`, sampled: `Boolean`, crossCheck: [CrossCheckFinding](Trulic.Verification.VerificationPolicy.md#/declarations/union/43726f7373436865636b46696e64696e67)): [DiagnosticChoice](Trulic.Verification.VerificationPolicy.md#/declarations/union/446961676e6f7374696343686f696365)

A contradiction between the solver and the run takes precedence over other findings.
An empty assertion domain and a confirmed defect each stop the build.

**Rule:** decision table

| `kind` | `state` | `externTaint` | `transient` | `defectReachable` | `assumptionEvidence` | `sampled` | `crossCheck` | result | shown by |
|---|---|---|---|---|---|---|---|---|---|
| `Forall` | `_` | `_` | `_` | `_` | `_` | `_` | `Disputed` | `DiagnosticChoice.Emit { Code: "TRULIC3024", Severity: DiagnosticSeverity.Error }` | ["Diagnostic selection", row 2](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/2), ["Diagnostic selection", row 3](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/3), ["Precedence where two rows apply", row 1](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/1) |
| `Forall` | `Failed` | `_` | `_` | `_` | `_` | `_` | `ConfirmedDefect` | `DiagnosticChoice.Emit { Code: "TRULIC3026", Severity: DiagnosticSeverity.Error }` | ["Diagnostic selection", row 4](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/4) |
| `Forall` | `Unverified` | `_` | `_` | `_` | `_` | `_` | `EmptyDomain` | `DiagnosticChoice.Emit { Code: "TRULIC3025", Severity: DiagnosticSeverity.Error }` | ["Diagnostic selection", row 5](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/5), ["Precedence where two rows apply", row 2](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/2) |
| `Forall` | `Verified` | `_` | `_` | `true` | `_` | `true` | `_` | `DiagnosticChoice.Emit { Code: "TRULIC3016", Severity: DiagnosticSeverity.Warning }` | ["Diagnostic selection", row 8](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/8) |
| `Forall` | `Verified` | `_` | `_` | `_` | `_` | `true` | `_` | `DiagnosticChoice.Emit { Code: "TRULIC3006", Severity: DiagnosticSeverity.Warning }` | ["Diagnostic selection", row 7](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/7), ["Precedence where two rows apply", row 3](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/3) |
| `Forall` | `Verified` | `_` | `_` | `_` | `true` | `_` | `_` | `DiagnosticChoice.Emit { Code: "TRULIC3018", Severity: DiagnosticSeverity.Info }` | ["Diagnostic selection", row 6](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/6) |
| `_` | `Verified` | `_` | `_` | `_` | `_` | `_` | `_` | `DiagnosticChoice.NoDiagnostic` | ["Diagnostic selection", row 1](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/1), ["Precedence where two rows apply", row 4](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/4) |
| `ModuleVc` | `_` | `_` | `_` | `_` | `_` | `_` | `_` | `DiagnosticChoice.NoDiagnostic` | ["Diagnostic selection", row 9](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/9), ["Precedence where two rows apply", row 5](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/5) |
| `Verify` | `_` | `_` | `_` | `_` | `_` | `_` | `_` | `DiagnosticChoice.Emit { Code: "TRULIC3010", Severity: DiagnosticSeverity.Error }` | ["Diagnostic selection", row 18](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/18), ["Precedence where two rows apply", row 6](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/6) |
| `Forall` | `Refused` | `_` | `_` | `_` | `_` | `true` | `_` | `DiagnosticChoice.Emit { Code: "TRULIC3008", Severity: DiagnosticSeverity.Warning }` | ["Diagnostic selection", row 12](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/12), ["Precedence where two rows apply", row 7](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/7) |
| `Forall` | `Refused` | `_` | `_` | `true` | `_` | `_` | `_` | `DiagnosticChoice.Emit { Code: "TRULIC3016", Severity: DiagnosticSeverity.Warning }` | ["Diagnostic selection", row 11](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/11) |
| `Forall` | `Refused` | `_` | `_` | `_` | `_` | `_` | `_` | `DiagnosticChoice.Emit { Code: "TRULIC3006", Severity: DiagnosticSeverity.Warning }` | ["Diagnostic selection", row 10](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/10) |
| `_` | `Unverified` | `true` | `_` | `_` | `_` | `_` | `_` | `DiagnosticChoice.Emit { Code: "TRULIC3013", Severity: DiagnosticSeverity.Error }` | ["Diagnostic selection", row 13](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/13) |
| `_` | `Unverified` | `false` | `true` | `_` | `_` | `_` | `_` | `DiagnosticChoice.Emit { Code: "TRULIC3015", Severity: DiagnosticSeverity.Warning }` | ["Diagnostic selection", row 15](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/15) |
| `_` | `Unverified` | `false` | `false` | `_` | `_` | `_` | `_` | `DiagnosticChoice.Emit { Code: "TRULIC3007", Severity: DiagnosticSeverity.Error }` | ["Diagnostic selection", row 14](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/14) |
| `_` | `_` | `_` | `_` | `_` | `_` | `_` | `_` | `DiagnosticChoice.NoDiagnostic` | ["Diagnostic selection", row 16](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/16), ["Diagnostic selection", row 17](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/17) |

**Verified behaviors:**

- **Diagnostic selection** _[verified]_ — listed examples checked
  - <a id="/functions/DiagnosticFor/verify/1/row/1"></a>`(ClaimKind.Forall, VerificationState.Verified, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.NoDiagnostic _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/1/row/2"></a>`(ClaimKind.Forall, VerificationState.Unverified, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.Disputed)` == DiagnosticChoice.Emit { Code: "TRULIC3024", Severity: DiagnosticSeverity.Error } _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/1/row/3"></a>`(ClaimKind.Forall, VerificationState.Failed, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.Disputed)` == DiagnosticChoice.Emit { Code: "TRULIC3024", Severity: DiagnosticSeverity.Error } _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/1/row/4"></a>`(ClaimKind.Forall, VerificationState.Failed, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.ConfirmedDefect)` == DiagnosticChoice.Emit { Code: "TRULIC3026", Severity: DiagnosticSeverity.Error } _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/1/row/5"></a>`(ClaimKind.Forall, VerificationState.Unverified, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.EmptyDomain)` == DiagnosticChoice.Emit { Code: "TRULIC3025", Severity: DiagnosticSeverity.Error } _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/1/row/6"></a>`(ClaimKind.Forall, VerificationState.Verified, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: true, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3018", Severity: DiagnosticSeverity.Info } _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/1/row/7"></a>`(ClaimKind.Forall, VerificationState.Verified, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: true, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3006", Severity: DiagnosticSeverity.Warning } _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/1/row/8"></a>`(ClaimKind.Forall, VerificationState.Verified, externTaint: false, transient: false, defectReachable: true, assumptionEvidence: false, sampled: true, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3016", Severity: DiagnosticSeverity.Warning } _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/1/row/9"></a>`(ClaimKind.ModuleVc, VerificationState.Failed, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.NoDiagnostic _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/1/row/10"></a>`(ClaimKind.Forall, VerificationState.Refused, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3006", Severity: DiagnosticSeverity.Warning } _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/1/row/11"></a>`(ClaimKind.Forall, VerificationState.Refused, externTaint: false, transient: false, defectReachable: true, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3016", Severity: DiagnosticSeverity.Warning } _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/1/row/12"></a>`(ClaimKind.Forall, VerificationState.Refused, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: true, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3008", Severity: DiagnosticSeverity.Warning } _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/1/row/13"></a>`(ClaimKind.Forall, VerificationState.Unverified, externTaint: true, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3013", Severity: DiagnosticSeverity.Error } _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/1/row/14"></a>`(ClaimKind.Forall, VerificationState.Unverified, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3007", Severity: DiagnosticSeverity.Error } _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/1/row/15"></a>`(ClaimKind.Forall, VerificationState.Unverified, externTaint: false, transient: true, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3015", Severity: DiagnosticSeverity.Warning } _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/1/row/16"></a>`(ClaimKind.Forall, VerificationState.Failed, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.NoDiagnostic _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/1/row/17"></a>`(ClaimKind.Forall, VerificationState.Failed, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: true, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.NoDiagnostic _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/1/row/18"></a>`(ClaimKind.Verify, VerificationState.Failed, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3010", Severity: DiagnosticSeverity.Error } _[verified]_ — returned a value
- **Precedence where two rows apply** _[verified]_ — listed examples checked
  - <a id="/functions/DiagnosticFor/verify/2/row/1"></a>`(ClaimKind.Forall, VerificationState.Verified, externTaint: false, transient: false, defectReachable: true, assumptionEvidence: false, sampled: true, crossCheck: CrossCheckFinding.Disputed)` == DiagnosticChoice.Emit { Code: "TRULIC3024", Severity: DiagnosticSeverity.Error } _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/2/row/2"></a>`(ClaimKind.Forall, VerificationState.Unverified, externTaint: true, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.EmptyDomain)` == DiagnosticChoice.Emit { Code: "TRULIC3025", Severity: DiagnosticSeverity.Error } _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/2/row/3"></a>`(ClaimKind.Forall, VerificationState.Verified, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: true, sampled: true, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3006", Severity: DiagnosticSeverity.Warning } _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/2/row/4"></a>`(ClaimKind.Verify, VerificationState.Verified, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.NoDiagnostic _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/2/row/5"></a>`(ClaimKind.ModuleVc, VerificationState.Unverified, externTaint: true, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.NoDiagnostic _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/2/row/6"></a>`(ClaimKind.Verify, VerificationState.Unverified, externTaint: true, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3010", Severity: DiagnosticSeverity.Error } _[verified]_ — returned a value
  - <a id="/functions/DiagnosticFor/verify/2/row/7"></a>`(ClaimKind.Forall, VerificationState.Refused, externTaint: false, transient: false, defectReachable: true, assumptionEvidence: false, sampled: true, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3008", Severity: DiagnosticSeverity.Warning } _[verified]_ — returned a value

**Evidence:** 16 outcomes · 16 by rows · CC 16

**Mutation:** 24 changes · 24 caught by examples

- `(externTaint: Boolean, transient: Boolean) -> (transient: Boolean, externTaint: Boolean)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 13](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/13), `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 15](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/15)
- `(transient: Boolean, defectReachable: Boolean) -> (defectReachable: Boolean, transient: Boolean)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 11](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/11), `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 15](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/15), `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 8](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/8)
- `(defectReachable: Boolean, assumptionEvidence: Boolean) -> (assumptionEvidence: Boolean, defectReachable: Boolean)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 11](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/11), `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 6](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/6), `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 8](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/8), `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Precedence where two rows apply", row 3](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/3)
- `(assumptionEvidence: Boolean, sampled: Boolean) -> (sampled: Boolean, assumptionEvidence: Boolean)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 12](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/12), `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 6](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/6), `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 7](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/7), `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 8](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/8), `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Precedence where two rows apply", row 7](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/7)
- `(Forall, _, _, _, _, _, _, Disputed); (Forall, Verified, _, _, true, _, true, _) -> (Forall, Verified, _, _, true, _, true, _); (Forall, _, _, _, _, _, _, Disputed)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Precedence where two rows apply", row 1](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/1)
- `DiagnosticSeverity.Error -> DiagnosticSeverity.Info` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 2](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/2), `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 3](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/3), `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Precedence where two rows apply", row 1](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/1)
- `DiagnosticSeverity.Error -> DiagnosticSeverity.Info` (occurrence 2) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 4](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/4)
- `(Forall, Unverified, _, _, _, _, _, EmptyDomain); (_, Unverified, true, _, _, _, _, _) -> (_, Unverified, true, _, _, _, _, _); (Forall, Unverified, _, _, _, _, _, EmptyDomain)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Precedence where two rows apply", row 2](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/2)
- `DiagnosticSeverity.Error -> DiagnosticSeverity.Info` (occurrence 3) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 5](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/5), `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Precedence where two rows apply", row 2](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/2)
- `DiagnosticSeverity.Warning -> DiagnosticSeverity.Error` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 8](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/8)
- `(Forall, Verified, _, _, _, _, true, _); (Forall, Verified, _, _, _, true, _, _) -> (Forall, Verified, _, _, _, true, _, _); (Forall, Verified, _, _, _, _, true, _)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Precedence where two rows apply", row 3](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/3)
- `DiagnosticSeverity.Warning -> DiagnosticSeverity.Error` (occurrence 2) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 7](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/7), `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Precedence where two rows apply", row 3](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/3)
- `DiagnosticSeverity.Info -> DiagnosticSeverity.Warning` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 6](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/6)
- `(_, Verified, _, _, _, _, _, _); (Verify, _, _, _, _, _, _, _) -> (Verify, _, _, _, _, _, _, _); (_, Verified, _, _, _, _, _, _)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Precedence where two rows apply", row 4](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/4)
- `(ModuleVc, _, _, _, _, _, _, _); (_, Unverified, true, _, _, _, _, _) -> (_, Unverified, true, _, _, _, _, _); (ModuleVc, _, _, _, _, _, _, _)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Precedence where two rows apply", row 5](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/5)
- `(Verify, _, _, _, _, _, _, _); (_, Unverified, true, _, _, _, _, _) -> (_, Unverified, true, _, _, _, _, _); (Verify, _, _, _, _, _, _, _)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Precedence where two rows apply", row 6](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/6)
- `DiagnosticSeverity.Error -> DiagnosticSeverity.Info` (occurrence 4) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 18](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/18), `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Precedence where two rows apply", row 6](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/6)
- `(Forall, Refused, _, _, _, _, true, _); (Forall, Refused, _, _, true, _, _, _) -> (Forall, Refused, _, _, true, _, _, _); (Forall, Refused, _, _, _, _, true, _)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Precedence where two rows apply", row 7](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/7)
- `DiagnosticSeverity.Warning -> DiagnosticSeverity.Error` (occurrence 3) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 12](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/12), `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Precedence where two rows apply", row 7](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/2/row/7)
- `DiagnosticSeverity.Warning -> DiagnosticSeverity.Error` (occurrence 4) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 11](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/11)
- `DiagnosticSeverity.Warning -> DiagnosticSeverity.Error` (occurrence 5) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 10](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/10)
- `DiagnosticSeverity.Error -> DiagnosticSeverity.Info` (occurrence 5) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 13](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/13)
- `DiagnosticSeverity.Warning -> DiagnosticSeverity.Error` (occurrence 6) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 15](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/15)
- `DiagnosticSeverity.Error -> DiagnosticSeverity.Info` (occurrence 6) caught by `Trulic.Verification.VerificationPolicy.DiagnosticFor` ["Diagnostic selection", row 14](Trulic.Verification.VerificationPolicy.md#/functions/DiagnosticFor/verify/1/row/14)

<a id="/declarations/function/52656a656374696f6e56657264696374"></a>

### `pure RejectionVerdict`(hasWitness: `Boolean`, hasSite: `Boolean`, handedOn: `Boolean`, prod: [Producibility](Trulic.Verification.VerificationPolicy.md#/declarations/union/50726f6475636962696c697479)): [RejectionDischarge](Trulic.Verification.VerificationPolicy.md#/declarations/union/52656a656374696f6e446973636861726765)

Classify a rejection-completeness variant. A passing verify row that
executes the kind is a concrete witness (no solver). Otherwise: a variant
the body only hands on from a callee has no local site the solver can
read, so it waits for the function's own row; a missing construction site
is dead by the always-sound syntactic pre-pass; a present site is
discharged symbolically — SAT is live, UNSAT is a dead contract member,
unknown is refused with the reason recorded.

**Rule:** decision table

| `hasWitness` | `hasSite` | `handedOn` | `prod` | result | shown by |
|---|---|---|---|---|---|
| `true` | `_` | `_` | `_` | `RejectionDischarge.Witnessed` | ["Rejection discharge tiers", row 1](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/1), ["Rejection discharge tiers", row 2](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/2), ["Rejection discharge tiers", row 3](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/3) |
| `_` | `false` | `true` | `_` | `RejectionDischarge.HandedOnUnwitnessed` | ["Rejection discharge tiers", row 6](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/6) |
| `_` | `false` | `_` | `_` | `RejectionDischarge.DeadNoSite` | ["Rejection discharge tiers", row 4](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/4), ["Rejection discharge tiers", row 5](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/5) |
| `_` | `_` | `_` | `Producible` | `RejectionDischarge.SymbolicLive` | ["Rejection discharge tiers", row 7](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/7), ["Rejection discharge tiers", row 8](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/8) |
| `_` | `_` | `_` | `Dead` | `RejectionDischarge.DeadUnsat` | ["Rejection discharge tiers", row 9](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/9) |
| `_` | `_` | `_` | `_` | `RejectionDischarge.RefusedUnknown` | ["Rejection discharge tiers", row 10](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/10) |

**Verified behaviors:**

- **Rejection discharge tiers** _[verified]_ — listed examples checked
  - <a id="/functions/RejectionVerdict/verify/1/row/1"></a>`(hasWitness: true, hasSite: true, handedOn: false, prod: Producibility.Producible)` == RejectionDischarge.Witnessed _[verified]_ — returned a value
  - <a id="/functions/RejectionVerdict/verify/1/row/2"></a>`(hasWitness: true, hasSite: false, handedOn: false, prod: Producibility.Dead)` == RejectionDischarge.Witnessed _[verified]_ — returned a value
  - <a id="/functions/RejectionVerdict/verify/1/row/3"></a>`(hasWitness: true, hasSite: false, handedOn: true, prod: Producibility.Dead)` == RejectionDischarge.Witnessed _[verified]_ — returned a value
  - <a id="/functions/RejectionVerdict/verify/1/row/4"></a>`(hasWitness: false, hasSite: false, handedOn: false, prod: Producibility.Dead)` == RejectionDischarge.DeadNoSite _[verified]_ — returned a value
  - <a id="/functions/RejectionVerdict/verify/1/row/5"></a>`(hasWitness: false, hasSite: false, handedOn: false, prod: Producibility.Producible)` == RejectionDischarge.DeadNoSite _[verified]_ — returned a value
  - <a id="/functions/RejectionVerdict/verify/1/row/6"></a>`(hasWitness: false, hasSite: false, handedOn: true, prod: Producibility.Dead)` == RejectionDischarge.HandedOnUnwitnessed _[verified]_ — returned a value
  - <a id="/functions/RejectionVerdict/verify/1/row/7"></a>`(hasWitness: false, hasSite: true, handedOn: false, prod: Producibility.Producible)` == RejectionDischarge.SymbolicLive _[verified]_ — returned a value
  - <a id="/functions/RejectionVerdict/verify/1/row/8"></a>`(hasWitness: false, hasSite: true, handedOn: true, prod: Producibility.Producible)` == RejectionDischarge.SymbolicLive _[verified]_ — returned a value
  - <a id="/functions/RejectionVerdict/verify/1/row/9"></a>`(hasWitness: false, hasSite: true, handedOn: false, prod: Producibility.Dead)` == RejectionDischarge.DeadUnsat _[verified]_ — returned a value
  - <a id="/functions/RejectionVerdict/verify/1/row/10"></a>`(hasWitness: false, hasSite: true, handedOn: false, prod: Producibility.Unknown)` == RejectionDischarge.RefusedUnknown _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 6

**Mutation:** 10 changes · 10 caught by examples

- `(hasWitness: Boolean, hasSite: Boolean) -> (hasSite: Boolean, hasWitness: Boolean)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 10](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/10), `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 2](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/2), `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 3](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/3), `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 7](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/7), `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 8](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/8), `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 9](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/9)
- `(hasSite: Boolean, handedOn: Boolean) -> (handedOn: Boolean, hasSite: Boolean)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 10](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/10), `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 6](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/6), `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 7](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/7), `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 9](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/9)
- `(true, _, _, _); (_, false, true, _) -> (_, false, true, _); (true, _, _, _)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 3](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/3)
- `RejectionDischarge.Witnessed -> RejectionDischarge.SymbolicLive` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 1](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/1), `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 2](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/2), `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 3](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/3)
- `RejectionDischarge.HandedOnUnwitnessed -> RejectionDischarge.DeadUnsat` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 6](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/6)
- `(_, false, _, _); (_, _, _, Producible) -> (_, _, _, Producible); (_, false, _, _)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 5](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/5)
- `RejectionDischarge.DeadNoSite -> RejectionDischarge.HandedOnUnwitnessed` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 4](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/4), `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 5](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/5)
- `RejectionDischarge.SymbolicLive -> RejectionDischarge.DeadNoSite` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 7](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/7), `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 8](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/8)
- `RejectionDischarge.DeadUnsat -> RejectionDischarge.RefusedUnknown` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 9](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/9)
- `RejectionDischarge.RefusedUnknown -> RejectionDischarge.Witnessed` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.RejectionVerdict` ["Rejection discharge tiers", row 10](Trulic.Verification.VerificationPolicy.md#/functions/RejectionVerdict/verify/1/row/10)

<a id="/declarations/function/52656a656374696f6e5374617465"></a>

### `pure RejectionState`(discharge: [RejectionDischarge](Trulic.Verification.VerificationPolicy.md#/declarations/union/52656a656374696f6e446973636861726765)): [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465)

The four-state verification outcome for a rejection discharge form.

**Rule:** cases of `discharge`

| case | result | shown by |
|---|---|---|
| `Witnessed` | `VerificationState.Verified` | ["Rejection discharge state", row 1](Trulic.Verification.VerificationPolicy.md#/functions/RejectionState/verify/1/row/1) |
| `SymbolicLive` | `VerificationState.Verified` | ["Rejection discharge state", row 2](Trulic.Verification.VerificationPolicy.md#/functions/RejectionState/verify/1/row/2) |
| `DeadNoSite` | `VerificationState.Failed` | ["Rejection discharge state", row 3](Trulic.Verification.VerificationPolicy.md#/functions/RejectionState/verify/1/row/3) |
| `HandedOnUnwitnessed` | `VerificationState.Failed` | ["Rejection discharge state", row 4](Trulic.Verification.VerificationPolicy.md#/functions/RejectionState/verify/1/row/4) |
| `DeadUnsat` | `VerificationState.Failed` | ["Rejection discharge state", row 5](Trulic.Verification.VerificationPolicy.md#/functions/RejectionState/verify/1/row/5) |
| `RefusedUnknown` | `VerificationState.Refused` | ["Rejection discharge state", row 6](Trulic.Verification.VerificationPolicy.md#/functions/RejectionState/verify/1/row/6) |

**Verified behaviors:**

- **Rejection discharge state** _[verified]_ — listed examples checked
  - <a id="/functions/RejectionState/verify/1/row/1"></a>`RejectionDischarge.Witnessed` == VerificationState.Verified _[verified]_ — returned a value
  - <a id="/functions/RejectionState/verify/1/row/2"></a>`RejectionDischarge.SymbolicLive` == VerificationState.Verified _[verified]_ — returned a value
  - <a id="/functions/RejectionState/verify/1/row/3"></a>`RejectionDischarge.DeadNoSite` == VerificationState.Failed _[verified]_ — returned a value
  - <a id="/functions/RejectionState/verify/1/row/4"></a>`RejectionDischarge.HandedOnUnwitnessed` == VerificationState.Failed _[verified]_ — returned a value
  - <a id="/functions/RejectionState/verify/1/row/5"></a>`RejectionDischarge.DeadUnsat` == VerificationState.Failed _[verified]_ — returned a value
  - <a id="/functions/RejectionState/verify/1/row/6"></a>`RejectionDischarge.RefusedUnknown` == VerificationState.Refused _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 6

**Mutation:** 6 changes · 6 caught by examples

- `VerificationState.Verified -> VerificationState.Failed` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.RejectionState` ["Rejection discharge state", row 1](Trulic.Verification.VerificationPolicy.md#/functions/RejectionState/verify/1/row/1)
- `VerificationState.Verified -> VerificationState.Failed` (occurrence 2) caught by `Trulic.Verification.VerificationPolicy.RejectionState` ["Rejection discharge state", row 2](Trulic.Verification.VerificationPolicy.md#/functions/RejectionState/verify/1/row/2)
- `VerificationState.Failed -> VerificationState.Unverified` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.RejectionState` ["Rejection discharge state", row 3](Trulic.Verification.VerificationPolicy.md#/functions/RejectionState/verify/1/row/3)
- `VerificationState.Failed -> VerificationState.Unverified` (occurrence 2) caught by `Trulic.Verification.VerificationPolicy.RejectionState` ["Rejection discharge state", row 4](Trulic.Verification.VerificationPolicy.md#/functions/RejectionState/verify/1/row/4)
- `VerificationState.Failed -> VerificationState.Unverified` (occurrence 3) caught by `Trulic.Verification.VerificationPolicy.RejectionState` ["Rejection discharge state", row 5](Trulic.Verification.VerificationPolicy.md#/functions/RejectionState/verify/1/row/5)
- `VerificationState.Refused -> VerificationState.Verified` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.RejectionState` ["Rejection discharge state", row 6](Trulic.Verification.VerificationPolicy.md#/functions/RejectionState/verify/1/row/6)

<a id="/declarations/function/4661696c696e67436f756e74"></a>

### `pure FailingCount`(failed: [ResultCount](Trulic.Verification.VerificationPolicy.md#/declarations/alias/526573756c74436f756e74), unverified: [ResultCount](Trulic.Verification.VerificationPolicy.md#/declarations/alias/526573756c74436f756e74), refused: [ResultCount](Trulic.Verification.VerificationPolicy.md#/declarations/alias/526573756c74436f756e74), sampled: [ResultCount](Trulic.Verification.VerificationPolicy.md#/declarations/alias/526573756c74436f756e74), failOnFailed: `Boolean`, failOnUnverified: `Boolean`, failOnRefused: `Boolean`, failOnSampled: `Boolean`): `Integer`

Count the results that `verify.failOn` rejects. A project can require
a proof instead of a sample or reject an optional refusal.
A refusal on a mandatory check can still carry an error with an empty set.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    let f = failOnFailed ? failed : 0
    let u = failOnUnverified ? unverified : 0
    let r = failOnRefused ? refused : 0
    let s = failOnSampled ? sampled : 0
    return f + u + r + s
}
```

</details>

**Called by Trulic functions:** [Trulic.Verification.VerificationPolicy.VerifyExitCode](Trulic.Verification.VerificationPolicy.md#/declarations/function/56657269667945786974436f6465)

**Verified behaviors:**

- **all four counts fit in the sum** _[verified]_ — listed examples checked
  - <a id="/functions/FailingCount/verify/1/row/1"></a>`(failed: 2147483647, unverified: 2147483647, refused: 2147483647, sampled: 2147483647, failOnFailed: true, failOnUnverified: true, failOnRefused: true, failOnSampled: true)` == 8589934588 _[verified]_ — returned a value
- **Fail-on selection** _[verified]_ — listed examples checked
  - <a id="/functions/FailingCount/verify/2/row/1"></a>`(failed: 2, unverified: 1, refused: 3, sampled: 4, failOnFailed: true, failOnUnverified: true, failOnRefused: false, failOnSampled: false)` == 3 _[verified]_ — returned a value
  - <a id="/functions/FailingCount/verify/2/row/2"></a>`(failed: 2, unverified: 1, refused: 3, sampled: 4, failOnFailed: true, failOnUnverified: true, failOnRefused: true, failOnSampled: false)` == 6 _[verified]_ — returned a value
  - <a id="/functions/FailingCount/verify/2/row/3"></a>`(failed: 2, unverified: 1, refused: 3, sampled: 4, failOnFailed: true, failOnUnverified: true, failOnRefused: true, failOnSampled: true)` == 10 _[verified]_ — returned a value
  - <a id="/functions/FailingCount/verify/2/row/4"></a>`(failed: 2, unverified: 1, refused: 3, sampled: 4, failOnFailed: false, failOnUnverified: false, failOnRefused: false, failOnSampled: false)` == 0 _[verified]_ — returned a value
  - <a id="/functions/FailingCount/verify/2/row/5"></a>`(failed: 0, unverified: 0, refused: 5, sampled: 0, failOnFailed: true, failOnUnverified: true, failOnRefused: false, failOnSampled: false)` == 0 _[verified]_ — returned a value
  - <a id="/functions/FailingCount/verify/2/row/6"></a>`(failed: 0, unverified: 0, refused: 0, sampled: 2, failOnFailed: false, failOnUnverified: false, failOnRefused: false, failOnSampled: true)` == 2 _[verified]_ — returned a value
  - <a id="/functions/FailingCount/verify/2/row/7"></a>`(failed: 2, unverified: 1, refused: 0, sampled: 0, failOnFailed: true, failOnUnverified: false, failOnRefused: false, failOnSampled: false)` == 2 _[verified]_ — returned a value
  - <a id="/functions/FailingCount/verify/2/row/8"></a>`(failed: 2, unverified: 1, refused: 0, sampled: 0, failOnFailed: false, failOnUnverified: true, failOnRefused: false, failOnSampled: false)` == 1 _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 5

**Mutation:** 13 changes · 13 caught by examples

- `(failed: ResultCount, unverified: ResultCount) -> (unverified: ResultCount, failed: ResultCount)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 7](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/7), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 8](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/8), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 7](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/7), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 8](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/8)
- `(unverified: ResultCount, refused: ResultCount) -> (refused: ResultCount, unverified: ResultCount)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 1](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/1), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 5](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/5), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 8](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/8), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 3](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/3), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 8](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/8)
- `(refused: ResultCount, sampled: ResultCount) -> (sampled: ResultCount, refused: ResultCount)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 2](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/2), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 6](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/6), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 4](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/4), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 6](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/6)
- `(failOnFailed: Boolean, failOnUnverified: Boolean) -> (failOnUnverified: Boolean, failOnFailed: Boolean)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 7](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/7), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 8](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/8), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 7](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/7), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 8](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/8)
- `(failOnUnverified: Boolean, failOnRefused: Boolean) -> (failOnRefused: Boolean, failOnUnverified: Boolean)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 1](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/1), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 5](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/5), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 8](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/8), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 3](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/3), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 8](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/8)
- `(failOnRefused: Boolean, failOnSampled: Boolean) -> (failOnSampled: Boolean, failOnRefused: Boolean)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 2](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/2), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 6](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/6), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 4](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/4), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 6](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/6)
- `failOnFailed ? … -> !failOnFailed ? …` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 1](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/1), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 2](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/2), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 3](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/3), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 4](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/4), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 7](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/7), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 8](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/8), `Trulic.Verification.VerificationPolicy.FailingCount` ["all four counts fit in the sum", row 1](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/1/row/1), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 2](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/2)
- `failOnUnverified ? … -> !failOnUnverified ? …` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 1](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/1), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 2](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/2), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 3](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/3), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 4](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/4), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 7](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/7), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 8](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/8), `Trulic.Verification.VerificationPolicy.FailingCount` ["all four counts fit in the sum", row 1](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/1/row/1), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 7](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/7), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 8](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/8)
- `failOnRefused ? … -> !failOnRefused ? …` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 1](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/1), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 2](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/2), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 3](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/3), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 4](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/4), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 5](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/5), `Trulic.Verification.VerificationPolicy.FailingCount` ["all four counts fit in the sum", row 1](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/1/row/1), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 3](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/3), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 4](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/4)
- `failOnSampled ? … -> !failOnSampled ? …` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 1](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/1), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 2](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/2), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 3](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/3), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 4](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/4), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 6](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/6), `Trulic.Verification.VerificationPolicy.FailingCount` ["all four counts fit in the sum", row 1](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/1/row/1), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 5](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/5), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 6](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/6)
- `+ -> -` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 3](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/3), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 6](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/6), `Trulic.Verification.VerificationPolicy.FailingCount` ["all four counts fit in the sum", row 1](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/1/row/1), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 6](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/6)
- `+ -> -` (occurrence 2) caught by `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 2](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/2), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 3](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/3), `Trulic.Verification.VerificationPolicy.FailingCount` ["all four counts fit in the sum", row 1](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/1/row/1), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 4](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/4)
- `+ -> -` (occurrence 3) caught by `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 1](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/1), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 2](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/2), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 3](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/3), `Trulic.Verification.VerificationPolicy.FailingCount` ["Fail-on selection", row 8](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/2/row/8), `Trulic.Verification.VerificationPolicy.FailingCount` ["all four counts fit in the sum", row 1](Trulic.Verification.VerificationPolicy.md#/functions/FailingCount/verify/1/row/1), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 8](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/8)

<a id="/declarations/function/56657269667945786974436f6465"></a>

### `pure VerifyExitCode`(failed: [ResultCount](Trulic.Verification.VerificationPolicy.md#/declarations/alias/526573756c74436f756e74), unverified: [ResultCount](Trulic.Verification.VerificationPolicy.md#/declarations/alias/526573756c74436f756e74), refused: [ResultCount](Trulic.Verification.VerificationPolicy.md#/declarations/alias/526573756c74436f756e74), sampled: [ResultCount](Trulic.Verification.VerificationPolicy.md#/declarations/alias/526573756c74436f756e74), failOnFailed: `Boolean`, failOnUnverified: `Boolean`, failOnRefused: `Boolean`, failOnSampled: `Boolean`): `Integer`

The contribution of `verify.failOn` to the build verdict.
Error diagnostics, mutation checks and output failures also stop the build (ADR-0002).

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| `FailingCount(failed, unverified, refused, sampled, failOnFailed, failOnUnverified, failOnRefused, failOnSampled) > 0` | `1` | ["Exit code decision", row 2](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/2), ["Exit code decision", row 4](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/4), ["Exit code decision", row 6](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/6), ["Exit code decision", row 8](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/8) |
| _otherwise_ | `0` | ["Exit code decision", row 1](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/1), ["Exit code decision", row 3](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/3), ["Exit code decision", row 5](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/5), ["Exit code decision", row 7](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/7) |

**Calls:** [Trulic.Verification.VerificationPolicy.FailingCount](Trulic.Verification.VerificationPolicy.md#/declarations/function/4661696c696e67436f756e74)

**Verified behaviors:**

- **Exit code decision** _[verified]_ — listed examples checked
  - <a id="/functions/VerifyExitCode/verify/1/row/1"></a>`(failed: 0, unverified: 0, refused: 0, sampled: 0, failOnFailed: true, failOnUnverified: true, failOnRefused: false, failOnSampled: false)` == 0 _[verified]_ — returned `0`
  - <a id="/functions/VerifyExitCode/verify/1/row/2"></a>`(failed: 1, unverified: 0, refused: 0, sampled: 0, failOnFailed: true, failOnUnverified: true, failOnRefused: false, failOnSampled: false)` == 1 _[verified]_ — returned `1`
  - <a id="/functions/VerifyExitCode/verify/1/row/3"></a>`(failed: 0, unverified: 0, refused: 4, sampled: 0, failOnFailed: true, failOnUnverified: true, failOnRefused: false, failOnSampled: false)` == 0 _[verified]_ — returned `0`
  - <a id="/functions/VerifyExitCode/verify/1/row/4"></a>`(failed: 0, unverified: 0, refused: 4, sampled: 0, failOnFailed: true, failOnUnverified: true, failOnRefused: true, failOnSampled: false)` == 1 _[verified]_ — returned `1`
  - <a id="/functions/VerifyExitCode/verify/1/row/5"></a>`(failed: 0, unverified: 0, refused: 0, sampled: 3, failOnFailed: true, failOnUnverified: true, failOnRefused: false, failOnSampled: false)` == 0 _[verified]_ — returned `0`
  - <a id="/functions/VerifyExitCode/verify/1/row/6"></a>`(failed: 0, unverified: 0, refused: 0, sampled: 3, failOnFailed: true, failOnUnverified: true, failOnRefused: false, failOnSampled: true)` == 1 _[verified]_ — returned `1`
  - <a id="/functions/VerifyExitCode/verify/1/row/7"></a>`(failed: 0, unverified: 1, refused: 0, sampled: 0, failOnFailed: true, failOnUnverified: false, failOnRefused: false, failOnSampled: false)` == 0 _[verified]_ — returned `0`
  - <a id="/functions/VerifyExitCode/verify/1/row/8"></a>`(failed: 0, unverified: 1, refused: 0, sampled: 0, failOnFailed: false, failOnUnverified: true, failOnRefused: false, failOnSampled: false)` == 1 _[verified]_ — returned `1`

**Discovered limits**

Trulic found these limits in the current code. The author does not require them.

- Every result is at most 1.
- Every result is at least 0.

_Proven for every input that the rule accepts, and checked by running 200 inputs. This does not show that any input reaches 1 or 0._

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 13 changes · 13 caught by examples

- `(failed: ResultCount, unverified: ResultCount) -> (unverified: ResultCount, failed: ResultCount)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 7](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/7), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 8](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/8)
- `(unverified: ResultCount, refused: ResultCount) -> (refused: ResultCount, unverified: ResultCount)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 3](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/3), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 8](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/8)
- `(refused: ResultCount, sampled: ResultCount) -> (sampled: ResultCount, refused: ResultCount)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 4](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/4), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 6](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/6)
- `(failOnFailed: Boolean, failOnUnverified: Boolean) -> (failOnUnverified: Boolean, failOnFailed: Boolean)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 7](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/7), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 8](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/8)
- `(failOnUnverified: Boolean, failOnRefused: Boolean) -> (failOnRefused: Boolean, failOnUnverified: Boolean)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 3](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/3), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 8](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/8)
- `(failOnRefused: Boolean, failOnSampled: Boolean) -> (failOnSampled: Boolean, failOnRefused: Boolean)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 4](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/4), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 6](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/6)
- `> -> >=` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 1](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/1), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 3](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/3), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 5](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/5), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 7](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/7)
- `FailingCount(failed, unverified, refused, sampled, failOnFailed, failOnUnverified, failOnRefused, failOnSampled) -> FailingCount(unverified, failed, refused, sampled, failOnFailed, failOnUnverified, failOnRefused, failOnSampled)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 7](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/7), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 8](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/8)
- `FailingCount(failed, unverified, refused, sampled, failOnFailed, failOnUnverified, failOnRefused, failOnSampled) -> FailingCount(failed, refused, unverified, sampled, failOnFailed, failOnUnverified, failOnRefused, failOnSampled)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 3](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/3), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 8](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/8)
- `FailingCount(failed, unverified, refused, sampled, failOnFailed, failOnUnverified, failOnRefused, failOnSampled) -> FailingCount(failed, unverified, sampled, refused, failOnFailed, failOnUnverified, failOnRefused, failOnSampled)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 4](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/4), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 6](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/6)
- `FailingCount(failed, unverified, refused, sampled, failOnFailed, failOnUnverified, failOnRefused, failOnSampled) -> FailingCount(failed, unverified, refused, sampled, failOnUnverified, failOnFailed, failOnRefused, failOnSampled)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 7](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/7), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 8](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/8)
- `FailingCount(failed, unverified, refused, sampled, failOnFailed, failOnUnverified, failOnRefused, failOnSampled) -> FailingCount(failed, unverified, refused, sampled, failOnFailed, failOnRefused, failOnUnverified, failOnSampled)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 3](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/3), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 8](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/8)
- `FailingCount(failed, unverified, refused, sampled, failOnFailed, failOnUnverified, failOnRefused, failOnSampled) -> FailingCount(failed, unverified, refused, sampled, failOnFailed, failOnUnverified, failOnSampled, failOnRefused)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 4](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/4), `Trulic.Verification.VerificationPolicy.VerifyExitCode` ["Exit code decision", row 6](Trulic.Verification.VerificationPolicy.md#/functions/VerifyExitCode/verify/1/row/6)

<a id="/declarations/function/4275696c644f7574636f6d65"></a>

### `pure BuildOutcome`(kind: [BuildProblemKind](Trulic.Verification.VerificationPolicy.md#/declarations/union/4275696c6450726f626c656d4b696e64)): [ReportOutcome](Trulic.Verification.VerificationPolicy.md#/declarations/shape/5265706f72744f7574636f6d65)

**Rule:** cases of `kind`

| case | result | shown by |
|---|---|---|
| `Error` | `ReportOutcome { JUnit: "error", JUnitType: "Infrastructure", Trx: "Error" }` | ["Each build result has the same effect in both reports", row 2](Trulic.Verification.VerificationPolicy.md#/functions/BuildOutcome/verify/1/row/2) |
| `Excluded` | `ReportOutcome { JUnit: "skipped", JUnitType: "Excluded", Trx: "NotExecuted" }` | ["Each build result has the same effect in both reports", row 3](Trulic.Verification.VerificationPolicy.md#/functions/BuildOutcome/verify/1/row/3) |
| `Aborted` | `ReportOutcome { JUnit: "failure", JUnitType: "Unverified", Trx: "Failed" }` | ["Each build result has the same effect in both reports", row 4](Trulic.Verification.VerificationPolicy.md#/functions/BuildOutcome/verify/1/row/4) |
| `Failure` | `ReportOutcome { JUnit: "failure", JUnitType: "Build", Trx: "Failed" }` | ["Each build result has the same effect in both reports", row 1](Trulic.Verification.VerificationPolicy.md#/functions/BuildOutcome/verify/1/row/1) |

**Verified behaviors:**

- **Each build result has the same effect in both reports** _[verified]_ — listed examples checked
  - <a id="/functions/BuildOutcome/verify/1/row/1"></a>`BuildProblemKind.Failure` == ReportOutcome { JUnit: "failure", JUnitType: "Build", Trx: "Failed" } _[verified]_ — returned a value
    - checks `result.JUnit`, `result.JUnitType`, `result.Trx`
  - <a id="/functions/BuildOutcome/verify/1/row/2"></a>`BuildProblemKind.Error` == ReportOutcome { JUnit: "error", JUnitType: "Infrastructure", Trx: "Error" } _[verified]_ — returned a value
    - checks `result.JUnit`, `result.JUnitType`, `result.Trx`
  - <a id="/functions/BuildOutcome/verify/1/row/3"></a>`BuildProblemKind.Excluded` == ReportOutcome { JUnit: "skipped", JUnitType: "Excluded", Trx: "NotExecuted" } _[verified]_ — returned a value
    - checks `result.JUnit`, `result.JUnitType`, `result.Trx`
  - <a id="/functions/BuildOutcome/verify/1/row/4"></a>`BuildProblemKind.Aborted` == ReportOutcome { JUnit: "failure", JUnitType: "Unverified", Trx: "Failed" } _[verified]_ — returned a value
    - checks `result.JUnit`, `result.JUnitType`, `result.Trx`

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** No changes tested

<a id="/declarations/function/526f75746545766964656e6365"></a>

### `pure RouteEvidence`(state: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465), exit: [RouteExit](Trulic.Verification.VerificationPolicy.md#/declarations/union/526f75746545786974)): [RouteResult](Trulic.Verification.VerificationPolicy.md#/declarations/union/526f757465526573756c74)

**Rule:** decision table

| `state` | `exit` | result | shown by |
|---|---|---|---|
| `Failed` | `_` | `RouteResult.Failed` | ["a refusal can satisfy an example without a move", row 5](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/5), ["a refusal can satisfy an example without a move", row 6](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/6), ["a refusal can satisfy an example without a move", row 7](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/7), ["a refusal can satisfy an example without a move", row 8](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/8) |
| `Verified` | `RolledBack` | `RouteResult.RolledBack` | ["a refusal can satisfy an example without a move", row 1](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/1) |
| `Verified` | `Returned` | `RouteResult.Verified` | ["a refusal can satisfy an example without a move", row 2](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/2) |
| `Verified` | `Rejected` | `RouteResult.VerifiedRejection` | ["a refusal can satisfy an example without a move", row 3](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/3) |
| `_` | `_` | `RouteResult.Unverified` | ["a refusal can satisfy an example without a move", row 10](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/10), ["a refusal can satisfy an example without a move", row 11](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/11), ["a refusal can satisfy an example without a move", row 12](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/12), ["a refusal can satisfy an example without a move", row 13](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/13), ["a refusal can satisfy an example without a move", row 14](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/14), ["a refusal can satisfy an example without a move", row 15](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/15), ["a refusal can satisfy an example without a move", row 16](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/16), ["a refusal can satisfy an example without a move", row 4](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/4), ["a refusal can satisfy an example without a move", row 9](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/9) |

**Verified behaviors:**

- **a refusal can satisfy an example without a move** _[verified]_ — listed examples checked
  - <a id="/functions/RouteEvidence/verify/1/row/1"></a>`(VerificationState.Verified, RouteExit.RolledBack)` == RouteResult.RolledBack _[verified]_ — returned a value
  - <a id="/functions/RouteEvidence/verify/1/row/2"></a>`(VerificationState.Verified, RouteExit.Returned)` == RouteResult.Verified _[verified]_ — returned a value
  - <a id="/functions/RouteEvidence/verify/1/row/3"></a>`(VerificationState.Verified, RouteExit.Rejected)` == RouteResult.VerifiedRejection _[verified]_ — returned a value
  - <a id="/functions/RouteEvidence/verify/1/row/4"></a>`(VerificationState.Verified, RouteExit.Unknown)` == RouteResult.Unverified _[verified]_ — returned a value
  - <a id="/functions/RouteEvidence/verify/1/row/5"></a>`(VerificationState.Failed, RouteExit.RolledBack)` == RouteResult.Failed _[verified]_ — returned a value
  - <a id="/functions/RouteEvidence/verify/1/row/6"></a>`(VerificationState.Failed, RouteExit.Returned)` == RouteResult.Failed _[verified]_ — returned a value
  - <a id="/functions/RouteEvidence/verify/1/row/7"></a>`(VerificationState.Failed, RouteExit.Rejected)` == RouteResult.Failed _[verified]_ — returned a value
  - <a id="/functions/RouteEvidence/verify/1/row/8"></a>`(VerificationState.Failed, RouteExit.Unknown)` == RouteResult.Failed _[verified]_ — returned a value
  - <a id="/functions/RouteEvidence/verify/1/row/9"></a>`(VerificationState.Unverified, RouteExit.RolledBack)` == RouteResult.Unverified _[verified]_ — returned a value
  - <a id="/functions/RouteEvidence/verify/1/row/10"></a>`(VerificationState.Unverified, RouteExit.Returned)` == RouteResult.Unverified _[verified]_ — returned a value
  - <a id="/functions/RouteEvidence/verify/1/row/11"></a>`(VerificationState.Unverified, RouteExit.Rejected)` == RouteResult.Unverified _[verified]_ — returned a value
  - <a id="/functions/RouteEvidence/verify/1/row/12"></a>`(VerificationState.Unverified, RouteExit.Unknown)` == RouteResult.Unverified _[verified]_ — returned a value
  - <a id="/functions/RouteEvidence/verify/1/row/13"></a>`(VerificationState.Refused, RouteExit.RolledBack)` == RouteResult.Unverified _[verified]_ — returned a value
  - <a id="/functions/RouteEvidence/verify/1/row/14"></a>`(VerificationState.Refused, RouteExit.Returned)` == RouteResult.Unverified _[verified]_ — returned a value
  - <a id="/functions/RouteEvidence/verify/1/row/15"></a>`(VerificationState.Refused, RouteExit.Rejected)` == RouteResult.Unverified _[verified]_ — returned a value
  - <a id="/functions/RouteEvidence/verify/1/row/16"></a>`(VerificationState.Refused, RouteExit.Unknown)` == RouteResult.Unverified _[verified]_ — returned a value

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 5 changes · 5 caught by examples

- `RouteResult.Failed -> RouteResult.Unverified` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.RouteEvidence` ["a refusal can satisfy an example without a move", row 5](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/5), `Trulic.Verification.VerificationPolicy.RouteEvidence` ["a refusal can satisfy an example without a move", row 6](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/6), `Trulic.Verification.VerificationPolicy.RouteEvidence` ["a refusal can satisfy an example without a move", row 7](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/7), `Trulic.Verification.VerificationPolicy.RouteEvidence` ["a refusal can satisfy an example without a move", row 8](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/8)
- `RouteResult.RolledBack -> RouteResult.Failed` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.RouteEvidence` ["a refusal can satisfy an example without a move", row 1](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/1)
- `RouteResult.Verified -> RouteResult.VerifiedRejection` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.RouteEvidence` ["a refusal can satisfy an example without a move", row 2](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/2)
- `RouteResult.VerifiedRejection -> RouteResult.RolledBack` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.RouteEvidence` ["a refusal can satisfy an example without a move", row 3](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/3)
- `RouteResult.Unverified -> RouteResult.Verified` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.RouteEvidence` ["a refusal can satisfy an example without a move", row 10](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/10), `Trulic.Verification.VerificationPolicy.RouteEvidence` ["a refusal can satisfy an example without a move", row 11](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/11), `Trulic.Verification.VerificationPolicy.RouteEvidence` ["a refusal can satisfy an example without a move", row 12](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/12), `Trulic.Verification.VerificationPolicy.RouteEvidence` ["a refusal can satisfy an example without a move", row 13](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/13), `Trulic.Verification.VerificationPolicy.RouteEvidence` ["a refusal can satisfy an example without a move", row 14](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/14), `Trulic.Verification.VerificationPolicy.RouteEvidence` ["a refusal can satisfy an example without a move", row 15](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/15), `Trulic.Verification.VerificationPolicy.RouteEvidence` ["a refusal can satisfy an example without a move", row 16](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/16), `Trulic.Verification.VerificationPolicy.RouteEvidence` ["a refusal can satisfy an example without a move", row 4](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/4), `Trulic.Verification.VerificationPolicy.RouteEvidence` ["a refusal can satisfy an example without a move", row 9](Trulic.Verification.VerificationPolicy.md#/functions/RouteEvidence/verify/1/row/9)

<a id="/declarations/function/4c616e64696e67446961676e6f73746963"></a>

### `pure LandingDiagnostic`(state: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465), sureFailure: `Boolean`): [DiagnosticChoice](Trulic.Verification.VerificationPolicy.md#/declarations/union/446961676e6f7374696343686f696365)

An alias landing must succeed. A value that fails on every path has its own diagnostic.

**Rule:** decision table

| `state` | `sureFailure` | result | shown by |
|---|---|---|---|
| `Verified` | `_` | `DiagnosticChoice.NoDiagnostic` | ["the build and the editor agree", row 1](Trulic.Verification.VerificationPolicy.md#/functions/LandingDiagnostic/verify/1/row/1), ["the build and the editor agree", row 2](Trulic.Verification.VerificationPolicy.md#/functions/LandingDiagnostic/verify/1/row/2) |
| `_` | `true` | `DiagnosticChoice.Emit { Code: "TRULIC2173", Severity: DiagnosticSeverity.Error }` | ["the build and the editor agree", row 3](Trulic.Verification.VerificationPolicy.md#/functions/LandingDiagnostic/verify/1/row/3) |
| `_` | `false` | `DiagnosticChoice.Emit { Code: "TRULIC3020", Severity: DiagnosticSeverity.Error }` | ["the build and the editor agree", row 4](Trulic.Verification.VerificationPolicy.md#/functions/LandingDiagnostic/verify/1/row/4), ["the build and the editor agree", row 5](Trulic.Verification.VerificationPolicy.md#/functions/LandingDiagnostic/verify/1/row/5), ["the build and the editor agree", row 6](Trulic.Verification.VerificationPolicy.md#/functions/LandingDiagnostic/verify/1/row/6) |

**Verified behaviors:**

- **the build and the editor agree** _[verified]_ — listed examples checked
  - <a id="/functions/LandingDiagnostic/verify/1/row/1"></a>`(VerificationState.Verified, false)` == DiagnosticChoice.NoDiagnostic _[verified]_ — returned a value
  - <a id="/functions/LandingDiagnostic/verify/1/row/2"></a>`(VerificationState.Verified, true)` == DiagnosticChoice.NoDiagnostic _[verified]_ — returned a value
  - <a id="/functions/LandingDiagnostic/verify/1/row/3"></a>`(VerificationState.Failed, true)` == DiagnosticChoice.Emit { Code: "TRULIC2173", Severity: DiagnosticSeverity.Error } _[verified]_ — returned a value
  - <a id="/functions/LandingDiagnostic/verify/1/row/4"></a>`(VerificationState.Failed, false)` == DiagnosticChoice.Emit { Code: "TRULIC3020", Severity: DiagnosticSeverity.Error } _[verified]_ — returned a value
  - <a id="/functions/LandingDiagnostic/verify/1/row/5"></a>`(VerificationState.Unverified, false)` == DiagnosticChoice.Emit { Code: "TRULIC3020", Severity: DiagnosticSeverity.Error } _[verified]_ — returned a value
  - <a id="/functions/LandingDiagnostic/verify/1/row/6"></a>`(VerificationState.Refused, false)` == DiagnosticChoice.Emit { Code: "TRULIC3020", Severity: DiagnosticSeverity.Error } _[verified]_ — returned a value

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 3 changes · 3 caught by examples

- `(Verified, _); (_, true) -> (_, true); (Verified, _)` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.LandingDiagnostic` ["the build and the editor agree", row 2](Trulic.Verification.VerificationPolicy.md#/functions/LandingDiagnostic/verify/1/row/2)
- `DiagnosticSeverity.Error -> DiagnosticSeverity.Info` (occurrence 1) caught by `Trulic.Verification.VerificationPolicy.LandingDiagnostic` ["the build and the editor agree", row 3](Trulic.Verification.VerificationPolicy.md#/functions/LandingDiagnostic/verify/1/row/3)
- `DiagnosticSeverity.Error -> DiagnosticSeverity.Info` (occurrence 2) caught by `Trulic.Verification.VerificationPolicy.LandingDiagnostic` ["the build and the editor agree", row 4](Trulic.Verification.VerificationPolicy.md#/functions/LandingDiagnostic/verify/1/row/4), `Trulic.Verification.VerificationPolicy.LandingDiagnostic` ["the build and the editor agree", row 5](Trulic.Verification.VerificationPolicy.md#/functions/LandingDiagnostic/verify/1/row/5), `Trulic.Verification.VerificationPolicy.LandingDiagnostic` ["the build and the editor agree", row 6](Trulic.Verification.VerificationPolicy.md#/functions/LandingDiagnostic/verify/1/row/6)

## Types

<a id="/declarations/alias/526573756c74436f756e74"></a>

### `ResultCount`

The CLI counts results with non-negative 32-bit integers.

**Base type:** `Integer`

**Constraints:**

- `value >= 0 && value <= 2147483647` rejects `OutOfRange("result count")`

**Verified construction:**

- **limits of a result count** _[verified]_ — listed examples checked
  - <a id="/types/ResultCount/verify/1/row/1"></a>`-1` rejects OutOfRange — inferred: `OutOfRange: ValidationError` _[verified]_ — execution unknown
  - `0` == 0 _[verified]_ — execution unknown
  - `2147483647` == 2147483647 _[verified]_ — execution unknown
  - <a id="/types/ResultCount/verify/1/row/4"></a>`2147483648` rejects OutOfRange — inferred: `OutOfRange: ValidationError` _[verified]_ — execution unknown
  - <a id="/types/ResultCount/verify/1/row/5"></a>`9223372036854775807` rejects OutOfRange — inferred: `OutOfRange: ValidationError` _[verified]_ — execution unknown

**Evidence:**

- checks: 4 outcomes · 4 by rows · CC 3; mutation: 5 changes · 3 caught by examples · 2 rejected by the compiler

- `&& -> ||` (occurrence 1) caught by `check:Trulic.Verification.VerificationPolicy.ResultCount` ["limits of a result count", row 1](Trulic.Verification.VerificationPolicy.md#/types/ResultCount/verify/1/row/1), `check:Trulic.Verification.VerificationPolicy.ResultCount` ["limits of a result count", row 4](Trulic.Verification.VerificationPolicy.md#/types/ResultCount/verify/1/row/4), `check:Trulic.Verification.VerificationPolicy.ResultCount` ["limits of a result count", row 5](Trulic.Verification.VerificationPolicy.md#/types/ResultCount/verify/1/row/5)
- `value >= 0 && value <= 2147483647 -> value <= 2147483647` (occurrence 1) caught by `check:Trulic.Verification.VerificationPolicy.ResultCount` ["limits of a result count", row 1](Trulic.Verification.VerificationPolicy.md#/types/ResultCount/verify/1/row/1)
- `value >= 0 && value <= 2147483647 -> value >= 0` (occurrence 1) caught by `check:Trulic.Verification.VerificationPolicy.ResultCount` ["limits of a result count", row 4](Trulic.Verification.VerificationPolicy.md#/types/ResultCount/verify/1/row/4), `check:Trulic.Verification.VerificationPolicy.ResultCount` ["limits of a result count", row 5](Trulic.Verification.VerificationPolicy.md#/types/ResultCount/verify/1/row/5)

## Unions

<a id="/declarations/union/566572696669636174696f6e5374617465"></a>

### `VerificationState`

**Used by:** [Trulic.Cli.BuildPolicy](Trulic.Cli.BuildPolicy.md), [Trulic.Cli.OutputPolicy](Trulic.Cli.OutputPolicy.md), [Trulic.Cli.ReportPolicy](Trulic.Cli.ReportPolicy.md)

The four-state outcome model locked by ADR-0002.

- **`Verified`**
- **`Failed`**
- **`Unverified`**
- **`Refused`**

<a id="/declarations/union/4465666563744b696e64"></a>

### `DefectKind`

The closed defect category a partial operation reaches (ADR-0009). Every
tier that reports a defect names it from this set.

- **`ArithmeticOverflow`**
- **`DivisionByZero`**
- **`OutOfBoundsIndex`**
- **`NonRepresentableConversion`**

<a id="/declarations/union/436c61696d4b696e64"></a>

### `ClaimKind`

**Used by:** [Trulic.Cli.ReportPolicy](Trulic.Cli.ReportPolicy.md)

The claim kinds that produce verification result rows. A Forall claim is
a `verify … forall` block: Z3 proves it, or samples it when Z3 refuses.

- **`Verify`**
- **`Forall`**
- **`ModuleVc`**

<a id="/declarations/union/43726f7373436865636b46696e64696e67"></a>

### `CrossCheckFinding`

**Used by:** [Trulic.Verification.ProofPolicy](Trulic.Verification.ProofPolicy.md)

What the run's check of Z3's answer to a forall claim found (#1049).
Disputed: the run contradicts Z3, so the toolchain is wrong. EmptyDomain:
no input reaches an assertion, so the claim remains unverified.

- **`NoFinding`**
- **`Disputed`**
- **`EmptyDomain`**
- **`ConfirmedDefect`**

<a id="/declarations/union/446961676e6f737469635365766572697479"></a>

### `DiagnosticSeverity`

Severity a policy-selected diagnostic is reported at.

- **`Info`**
- **`Warning`**
- **`Error`**

<a id="/declarations/union/446961676e6f7374696343686f696365"></a>

### `DiagnosticChoice`

Whether a claim outcome surfaces a diagnostic, and if so which code at
which severity. NoDiagnostic covers outcomes rendered through other
channels (results, decorations, module-VC ownership).

- **`NoDiagnostic`**
- **`Emit`(Code: `String`, Severity: [DiagnosticSeverity](Trulic.Verification.VerificationPolicy.md#/declarations/union/446961676e6f737469635365766572697479))**

<a id="/declarations/union/50726f6f66456e67696e654f7574636f6d65"></a>

### `ProofEngineOutcome`

Proof-discharge engine outcomes. ExternTainted is a permanently
undischargeable proof — distinct from Refused, which is a documented
encoder boundary that later encoder versions may widen.

- **`Verified`**
- **`Failed`**
- **`Refused`**
- **`Unverified`**
- **`ExternTainted`**

<a id="/declarations/union/5265667573616c4b696e64"></a>

### `RefusalKind`

Why the #268 refusal predicate blocked a proof. Operator (a non-exact
Decimal operation) and OutOfModule (a callee body the encoder cannot
see) are widenable "can't-yet" boundaries; ExternTaint is the permanent
"can't-ever" line.

- **`Operator`**
- **`OutOfModule`**
- **`ExternTaint`**

<a id="/declarations/union/50726f6475636962696c697479"></a>

### `Producibility`

Symbolic producibility of a declared rejection variant (ADR-0010, tier 2):
SAT over the guard/path condition is Producible, UNSAT is Dead (a dead
contract member), and an undecided solver result is Unknown.

- **`Producible`**
- **`Dead`**
- **`Unknown`**

<a id="/declarations/union/52656a656374696f6e446973636861726765"></a>

### `RejectionDischarge`

The discharge form for one rejection-completeness variant (ADR-0010),
witness-first then symbolic. Witnessed and SymbolicLive are Verified; the
two Dead forms and HandedOnUnwitnessed are Failed ("No Dead Contract
Members"); RefusedUnknown is Refused. The form is retained so consumers can
tell a witnessed VC from a symbolic one, a syntactically-dead variant from a
UNSAT-dead one, and a variant only a callee raises from either.

- **`Witnessed`**
- **`SymbolicLive`**
- **`DeadNoSite`**
- **`HandedOnUnwitnessed`**
- **`DeadUnsat`**
- **`RefusedUnknown`**

<a id="/declarations/union/436c61696d4261646765"></a>

### `ClaimBadge`

The badge a claim's outcome renders as in the docs (#407, #922, #1392).

- **`Verified`**
- **`Proven`**
- **`Sampled`**
- **`Refused`**
- **`Unverified`**
- **`Failed`**

<a id="/declarations/union/4275696c6450726f626c656d4b696e64"></a>

### `BuildProblemKind`

**Used by:** [Trulic.Cli.ReportPolicy](Trulic.Cli.ReportPolicy.md)

A separate result in a CI report supplies no example evidence (ADR-0002).

- **`Failure`**
- **`Error`**
- **`Excluded`**
- **`Aborted`**

<a id="/declarations/union/526f757465526573756c74"></a>

### `RouteResult`

- **`Verified`**
- **`VerifiedRejection`**
- **`RolledBack`**
- **`Failed`**
- **`Unverified`**

<a id="/declarations/union/526f75746545786974"></a>

### `RouteExit`

- **`RolledBack`**
- **`Returned`**
- **`Rejected`**
- **`Unknown`**

## Shapes

<a id="/declarations/shape/5265706f72744f7574636f6d65"></a>

### `ReportOutcome`

The XML outcomes for a build check, an infrastructure error, an excluded claim or an abort.

| Field | Type |
|-------|------|
| `JUnit` | `String` |
| `JUnitType` | `String` |
| `Trx` | `String` |

## Verification work

- `Trulic.Verification.VerificationPolicy.DiagnosticFor` arguments · routine check · reached the input budget. Population 1536 before admission. Distinct inputs 284 of 284, checked 284, excluded 0, lost 0. Evaluator calls 284. Evaluator only. Sources Example 25, Boundary 14, Draw 251. Independent draws 28. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.FailingCount` arguments · routine check · reached the input budget. Distinct inputs 283 of 283, checked 283, excluded 0, lost 0. Evaluator calls 283. Evaluator only. Sources Example 9, Trace 8, Boundary 17, Draw 249. Independent draws 28. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.VerifyExitCode` arguments · routine check · reached the input budget. Distinct inputs 283 of 283, checked 283, excluded 0, lost 0. Evaluator calls 283. Evaluator only. Sources Example 8, Boundary 21, Draw 254. Independent draws 28. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.RefusalOutcome` arguments · routine check · checked the full admitted domain. Population 3 before admission. Distinct inputs 3 of 3, checked 3, excluded 0, lost 0. Evaluator calls 3. Evaluator only. Sources Example 3, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.DefectLabel` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.TrxOutcome` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.JUnitOutcome` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.TestNodeOutcome` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.CountsAsFailure` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.CountsAsSkipped` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.DocBadge` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Trace 1, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.ForallDocBadge` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.SeverityRank` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Trace 1, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.WorstOf` arguments · routine check · checked the full admitted domain. Population 16 before admission. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 4, Trace 1, Enumeration 16, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.FoldWithUnanswered` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.ProofOutcomeState` arguments · routine check · checked the full admitted domain. Population 5 before admission. Distinct inputs 5 of 5, checked 5, excluded 0, lost 0. Evaluator calls 5. Evaluator only. Sources Example 5, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.SampledForallState` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 6, Enumeration 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.StateAfterResourceLoss` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.IsCacheable` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.RejectionVerdict` arguments · routine check · checked the full admitted domain. Population 24 before admission. Distinct inputs 24 of 24, checked 24, excluded 0, lost 0. Evaluator calls 24. Evaluator only. Sources Example 10, Enumeration 23, Draw 2. Independent draws 2. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.RejectionState` arguments · routine check · checked the full admitted domain. Population 6 before admission. Distinct inputs 6 of 6, checked 6, excluded 0, lost 0. Evaluator calls 6. Evaluator only. Sources Example 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.BuildOutcome` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.RouteEvidence` arguments · routine check · checked the full admitted domain. Population 16 before admission. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 16, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.VerificationPolicy.LandingDiagnostic` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 6, Enumeration 7, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 24, failures 0, unresolved 3.
- Inputs from the budget 1000. Evaluator calls 1000, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 106 outcomes · 106 by rows · CC 101

**Mutation:** 111 changes · 106 caught by examples · 2 rejected by the compiler · 3 proved equivalent

## Trust

No trust entries.

