# Module: Trulic.Cli.ProofChecking

[Source file](../../src/Trulic.Cli/ProofChecking.trulic)

_Project: `src/Trulic.Cli`_

**Imports:** [Trulic.Cli.CliPolicy](Trulic.Cli.CliPolicy.md) { ProofArtifactStatus }

## Rationale

> A worker must confirm completion before its log can count. A failed check
> invalidates the log. A run without a query still publishes a failed manifest.

## Scenarios

- a successful worker must leave a nonempty log · `Generation` · verified
- only completion confirms the proof · `CheckResult` · verified
- both inspection and the checker can refuse a log · `AfterCheck` · verified
- a failed artifact blocks publication even if other claims supplied queries · `Manifest` · verified

**Evidence in this build** · source `c4d4bd6c87c9`

- **Build:** passed
- **Examples:** 17 passed ([Generation](Trulic.Cli.ProofChecking.md#/declarations/function/47656e65726174696f6e) 6, [CheckResult](Trulic.Cli.ProofChecking.md#/declarations/function/436865636b526573756c74) 3, [AfterCheck](Trulic.Cli.ProofChecking.md#/declarations/function/4166746572436865636b) 4, [Manifest](Trulic.Cli.ProofChecking.md#/declarations/function/4d616e6966657374) 4)
- **Claims about all inputs:** none
- **Outcomes:** 14 of 14 with passing evidence (14 by examples: [Generation](Trulic.Cli.ProofChecking.md#/declarations/function/47656e65726174696f6e) 3, [CheckResult](Trulic.Cli.ProofChecking.md#/declarations/function/436865636b526573756c74) 3, [AfterCheck](Trulic.Cli.ProofChecking.md#/declarations/function/4166746572436865636b) 4, [Manifest](Trulic.Cli.ProofChecking.md#/declarations/function/4d616e6966657374) 4)
- **Would we notice a change?** [16 changes](Trulic.Cli.ProofChecking.md#/evidence) · 16 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/50726f6f66576f726b6572436f6d706c6574696f6e537461747573"></a>

### `private enum ProofWorkerCompletionStatus`

| Member | Value | Wire string |
|---|---|---|
| `Completed` | 0 | `Completed` |
| `MissingOrInvalid` | 1 | `MissingOrInvalid` |
| `TimedOut` | 2 | `TimedOut` |

<a id="/declarations/enum/50726f6f664c6f67436865636b537461747573"></a>

### `private enum ProofLogCheckStatus`

| Member | Value | Wire string |
|---|---|---|
| `Checked` | 0 | `Checked` |
| `InspectionRejected` | 1 | `InspectionRejected` |
| `CheckerRejected` | 2 | `CheckerRejected` |
| `TimedOut` | 3 | `TimedOut` |

<a id="/declarations/enum/5075626c69636174696f6e"></a>

### `private enum Publication`

| Member | Value | Wire string |
|---|---|---|
| `Blocked` | 0 | `Blocked` |
| `Empty` | 1 | `Empty` |
| `Ready` | 2 | `Ready` |

<a id="/declarations/function/47656e65726174696f6e"></a>

### `private pure Generation`(worker: [ProofWorkerCompletionStatus](Trulic.Cli.ProofChecking.md#/declarations/enum/50726f6f66576f726b6572436f6d706c6574696f6e537461747573), hasLog: `Boolean`): [ProofArtifactStatus](Trulic.Cli.CliPolicy.md#/declarations/union/50726f6f664172746966616374537461747573)

**Rule:** decision table

| `worker` | `hasLog` | result | shown by |
|---|---|---|---|
| `TimedOut` | `_` | `ProofArtifactStatus.TimedOut` | ["a successful worker must leave a nonempty log", row 5](Trulic.Cli.ProofChecking.md#/functions/Generation/verify/1/row/5), ["a successful worker must leave a nonempty log", row 6](Trulic.Cli.ProofChecking.md#/functions/Generation/verify/1/row/6) |
| `Completed` | `true` | `ProofArtifactStatus.Generated` | ["a successful worker must leave a nonempty log", row 1](Trulic.Cli.ProofChecking.md#/functions/Generation/verify/1/row/1) |
| `_` | `_` | `ProofArtifactStatus.GenerationRejected` | ["a successful worker must leave a nonempty log", row 2](Trulic.Cli.ProofChecking.md#/functions/Generation/verify/1/row/2), ["a successful worker must leave a nonempty log", row 3](Trulic.Cli.ProofChecking.md#/functions/Generation/verify/1/row/3), ["a successful worker must leave a nonempty log", row 4](Trulic.Cli.ProofChecking.md#/functions/Generation/verify/1/row/4) |

**Verified behaviors:**

- **a successful worker must leave a nonempty log** _[verified]_ — listed examples checked
  - <a id="/functions/Generation/verify/1/row/1"></a>`(ProofWorkerCompletionStatus.Completed, true)` == ProofArtifactStatus.Generated _[verified]_ — returned a value
  - <a id="/functions/Generation/verify/1/row/2"></a>`(ProofWorkerCompletionStatus.Completed, false)` == ProofArtifactStatus.GenerationRejected _[verified]_ — returned a value
  - <a id="/functions/Generation/verify/1/row/3"></a>`(ProofWorkerCompletionStatus.MissingOrInvalid, true)` == ProofArtifactStatus.GenerationRejected _[verified]_ — returned a value
  - <a id="/functions/Generation/verify/1/row/4"></a>`(ProofWorkerCompletionStatus.MissingOrInvalid, false)` == ProofArtifactStatus.GenerationRejected _[verified]_ — returned a value
  - <a id="/functions/Generation/verify/1/row/5"></a>`(ProofWorkerCompletionStatus.TimedOut, true)` == ProofArtifactStatus.TimedOut _[verified]_ — returned a value
  - <a id="/functions/Generation/verify/1/row/6"></a>`(ProofWorkerCompletionStatus.TimedOut, false)` == ProofArtifactStatus.TimedOut _[verified]_ — returned a value

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 3 changes · 3 caught by examples

- `ProofArtifactStatus.TimedOut -> ProofArtifactStatus.Generated` (occurrence 1) caught by `Trulic.Cli.ProofChecking.Generation` ["a successful worker must leave a nonempty log", row 5](Trulic.Cli.ProofChecking.md#/functions/Generation/verify/1/row/5), `Trulic.Cli.ProofChecking.Generation` ["a successful worker must leave a nonempty log", row 6](Trulic.Cli.ProofChecking.md#/functions/Generation/verify/1/row/6)
- `ProofArtifactStatus.Generated -> ProofArtifactStatus.GeneratedAndChecked` (occurrence 1) caught by `Trulic.Cli.ProofChecking.Generation` ["a successful worker must leave a nonempty log", row 1](Trulic.Cli.ProofChecking.md#/functions/Generation/verify/1/row/1)
- `ProofArtifactStatus.GenerationRejected -> ProofArtifactStatus.ProofRejected` (occurrence 1) caught by `Trulic.Cli.ProofChecking.Generation` ["a successful worker must leave a nonempty log", row 2](Trulic.Cli.ProofChecking.md#/functions/Generation/verify/1/row/2), `Trulic.Cli.ProofChecking.Generation` ["a successful worker must leave a nonempty log", row 3](Trulic.Cli.ProofChecking.md#/functions/Generation/verify/1/row/3), `Trulic.Cli.ProofChecking.Generation` ["a successful worker must leave a nonempty log", row 4](Trulic.Cli.ProofChecking.md#/functions/Generation/verify/1/row/4)

<a id="/declarations/function/436865636b526573756c74"></a>

### `private pure CheckResult`(worker: [ProofWorkerCompletionStatus](Trulic.Cli.ProofChecking.md#/declarations/enum/50726f6f66576f726b6572436f6d706c6574696f6e537461747573)): [ProofLogCheckStatus](Trulic.Cli.ProofChecking.md#/declarations/enum/50726f6f664c6f67436865636b537461747573)

**Rule:** cases of `worker`

| case | result | shown by |
|---|---|---|
| `Completed` | `ProofLogCheckStatus.Checked` | ["only completion confirms the proof", row 1](Trulic.Cli.ProofChecking.md#/functions/CheckResult/verify/1/row/1) |
| `MissingOrInvalid` | `ProofLogCheckStatus.CheckerRejected` | ["only completion confirms the proof", row 2](Trulic.Cli.ProofChecking.md#/functions/CheckResult/verify/1/row/2) |
| `TimedOut` | `ProofLogCheckStatus.TimedOut` | ["only completion confirms the proof", row 3](Trulic.Cli.ProofChecking.md#/functions/CheckResult/verify/1/row/3) |

**Verified behaviors:**

- **only completion confirms the proof** _[verified]_ — listed examples checked
  - <a id="/functions/CheckResult/verify/1/row/1"></a>`ProofWorkerCompletionStatus.Completed` == ProofLogCheckStatus.Checked _[verified]_ — returned a value
  - <a id="/functions/CheckResult/verify/1/row/2"></a>`ProofWorkerCompletionStatus.MissingOrInvalid` == ProofLogCheckStatus.CheckerRejected _[verified]_ — returned a value
  - <a id="/functions/CheckResult/verify/1/row/3"></a>`ProofWorkerCompletionStatus.TimedOut` == ProofLogCheckStatus.TimedOut _[verified]_ — returned a value

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 3 changes · 3 caught by examples

- `ProofLogCheckStatus.Checked -> ProofLogCheckStatus.InspectionRejected` (occurrence 1) caught by `Trulic.Cli.ProofChecking.CheckResult` ["only completion confirms the proof", row 1](Trulic.Cli.ProofChecking.md#/functions/CheckResult/verify/1/row/1)
- `ProofLogCheckStatus.CheckerRejected -> ProofLogCheckStatus.TimedOut` (occurrence 1) caught by `Trulic.Cli.ProofChecking.CheckResult` ["only completion confirms the proof", row 2](Trulic.Cli.ProofChecking.md#/functions/CheckResult/verify/1/row/2)
- `ProofLogCheckStatus.TimedOut -> ProofLogCheckStatus.Checked` (occurrence 1) caught by `Trulic.Cli.ProofChecking.CheckResult` ["only completion confirms the proof", row 3](Trulic.Cli.ProofChecking.md#/functions/CheckResult/verify/1/row/3)

<a id="/declarations/function/4166746572436865636b"></a>

### `private pure AfterCheck`(result: [ProofLogCheckStatus](Trulic.Cli.ProofChecking.md#/declarations/enum/50726f6f664c6f67436865636b537461747573)): [ProofArtifactStatus](Trulic.Cli.CliPolicy.md#/declarations/union/50726f6f664172746966616374537461747573)

**Rule:** cases of `result`

| case | result | shown by |
|---|---|---|
| `Checked` | `ProofArtifactStatus.GeneratedAndChecked` | ["both inspection and the checker can refuse a log", row 1](Trulic.Cli.ProofChecking.md#/functions/AfterCheck/verify/1/row/1) |
| `TimedOut` | `ProofArtifactStatus.TimedOut` | ["both inspection and the checker can refuse a log", row 2](Trulic.Cli.ProofChecking.md#/functions/AfterCheck/verify/1/row/2) |
| `InspectionRejected` | `ProofArtifactStatus.ProofRejected` | ["both inspection and the checker can refuse a log", row 3](Trulic.Cli.ProofChecking.md#/functions/AfterCheck/verify/1/row/3) |
| `CheckerRejected` | `ProofArtifactStatus.ProofRejected` | ["both inspection and the checker can refuse a log", row 4](Trulic.Cli.ProofChecking.md#/functions/AfterCheck/verify/1/row/4) |

**Verified behaviors:**

- **both inspection and the checker can refuse a log** _[verified]_ — listed examples checked
  - <a id="/functions/AfterCheck/verify/1/row/1"></a>`ProofLogCheckStatus.Checked` == ProofArtifactStatus.GeneratedAndChecked _[verified]_ — returned a value
  - <a id="/functions/AfterCheck/verify/1/row/2"></a>`ProofLogCheckStatus.TimedOut` == ProofArtifactStatus.TimedOut _[verified]_ — returned a value
  - <a id="/functions/AfterCheck/verify/1/row/3"></a>`ProofLogCheckStatus.InspectionRejected` == ProofArtifactStatus.ProofRejected _[verified]_ — returned a value
  - <a id="/functions/AfterCheck/verify/1/row/4"></a>`ProofLogCheckStatus.CheckerRejected` == ProofArtifactStatus.ProofRejected _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** 4 changes · 4 caught by examples

- `ProofArtifactStatus.GeneratedAndChecked -> ProofArtifactStatus.ArtifactPathCollision` (occurrence 1) caught by `Trulic.Cli.ProofChecking.AfterCheck` ["both inspection and the checker can refuse a log", row 1](Trulic.Cli.ProofChecking.md#/functions/AfterCheck/verify/1/row/1)
- `ProofArtifactStatus.TimedOut -> ProofArtifactStatus.Generated` (occurrence 1) caught by `Trulic.Cli.ProofChecking.AfterCheck` ["both inspection and the checker can refuse a log", row 2](Trulic.Cli.ProofChecking.md#/functions/AfterCheck/verify/1/row/2)
- `ProofArtifactStatus.ProofRejected -> ProofArtifactStatus.TimedOut` (occurrence 1) caught by `Trulic.Cli.ProofChecking.AfterCheck` ["both inspection and the checker can refuse a log", row 3](Trulic.Cli.ProofChecking.md#/functions/AfterCheck/verify/1/row/3)
- `ProofArtifactStatus.ProofRejected -> ProofArtifactStatus.TimedOut` (occurrence 2) caught by `Trulic.Cli.ProofChecking.AfterCheck` ["both inspection and the checker can refuse a log", row 4](Trulic.Cli.ProofChecking.md#/functions/AfterCheck/verify/1/row/4)

<a id="/declarations/function/4d616e6966657374"></a>

### `private pure Manifest`(hasFailures: `Boolean`, hasQuery: `Boolean`): [Publication](Trulic.Cli.ProofChecking.md#/declarations/enum/5075626c69636174696f6e)

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| hasFailures is true (`hasFailures`) | `Publication.Blocked` | ["a failed artifact blocks publication even if other claims supplied queries", row 3](Trulic.Cli.ProofChecking.md#/functions/Manifest/verify/1/row/3), ["a failed artifact blocks publication even if other claims supplied queries", row 4](Trulic.Cli.ProofChecking.md#/functions/Manifest/verify/1/row/4) |
| hasFailures is false | `hasQuery ? Publication.Ready : Publication.Empty` | ["a failed artifact blocks publication even if other claims supplied queries", row 1](Trulic.Cli.ProofChecking.md#/functions/Manifest/verify/1/row/1), ["a failed artifact blocks publication even if other claims supplied queries", row 2](Trulic.Cli.ProofChecking.md#/functions/Manifest/verify/1/row/2) |

**Verified behaviors:**

- **a failed artifact blocks publication even if other claims supplied queries** _[verified]_ — listed examples checked
  - <a id="/functions/Manifest/verify/1/row/1"></a>`(hasFailures: false, hasQuery: true)` == Publication.Ready _[verified]_ — returned a value
  - <a id="/functions/Manifest/verify/1/row/2"></a>`(hasFailures: false, hasQuery: false)` == Publication.Empty _[verified]_ — returned a value
  - <a id="/functions/Manifest/verify/1/row/3"></a>`(hasFailures: true, hasQuery: false)` == Publication.Blocked _[verified]_ — returned a value
  - <a id="/functions/Manifest/verify/1/row/4"></a>`(hasFailures: true, hasQuery: true)` == Publication.Blocked _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 6 changes · 6 caught by examples

- `(hasFailures: Boolean, hasQuery: Boolean) -> (hasQuery: Boolean, hasFailures: Boolean)` (occurrence 1) caught by `Trulic.Cli.ProofChecking.Manifest` ["a failed artifact blocks publication even if other claims supplied queries", row 1](Trulic.Cli.ProofChecking.md#/functions/Manifest/verify/1/row/1), `Trulic.Cli.ProofChecking.Manifest` ["a failed artifact blocks publication even if other claims supplied queries", row 3](Trulic.Cli.ProofChecking.md#/functions/Manifest/verify/1/row/3)
- `hasFailures ? … -> !hasFailures ? …` (occurrence 1) caught by `Trulic.Cli.ProofChecking.Manifest` ["a failed artifact blocks publication even if other claims supplied queries", row 1](Trulic.Cli.ProofChecking.md#/functions/Manifest/verify/1/row/1), `Trulic.Cli.ProofChecking.Manifest` ["a failed artifact blocks publication even if other claims supplied queries", row 2](Trulic.Cli.ProofChecking.md#/functions/Manifest/verify/1/row/2), `Trulic.Cli.ProofChecking.Manifest` ["a failed artifact blocks publication even if other claims supplied queries", row 3](Trulic.Cli.ProofChecking.md#/functions/Manifest/verify/1/row/3), `Trulic.Cli.ProofChecking.Manifest` ["a failed artifact blocks publication even if other claims supplied queries", row 4](Trulic.Cli.ProofChecking.md#/functions/Manifest/verify/1/row/4)
- `Publication.Blocked -> Publication.Empty` (occurrence 1) caught by `Trulic.Cli.ProofChecking.Manifest` ["a failed artifact blocks publication even if other claims supplied queries", row 3](Trulic.Cli.ProofChecking.md#/functions/Manifest/verify/1/row/3), `Trulic.Cli.ProofChecking.Manifest` ["a failed artifact blocks publication even if other claims supplied queries", row 4](Trulic.Cli.ProofChecking.md#/functions/Manifest/verify/1/row/4)
- `hasQuery ? … -> !hasQuery ? …` (occurrence 1) caught by `Trulic.Cli.ProofChecking.Manifest` ["a failed artifact blocks publication even if other claims supplied queries", row 1](Trulic.Cli.ProofChecking.md#/functions/Manifest/verify/1/row/1), `Trulic.Cli.ProofChecking.Manifest` ["a failed artifact blocks publication even if other claims supplied queries", row 2](Trulic.Cli.ProofChecking.md#/functions/Manifest/verify/1/row/2)
- `Publication.Ready -> Publication.Blocked` (occurrence 1) caught by `Trulic.Cli.ProofChecking.Manifest` ["a failed artifact blocks publication even if other claims supplied queries", row 1](Trulic.Cli.ProofChecking.md#/functions/Manifest/verify/1/row/1)
- `Publication.Empty -> Publication.Ready` (occurrence 1) caught by `Trulic.Cli.ProofChecking.Manifest` ["a failed artifact blocks publication even if other claims supplied queries", row 2](Trulic.Cli.ProofChecking.md#/functions/Manifest/verify/1/row/2)

## Verification work

- `Trulic.Cli.ProofChecking.Generation` arguments · routine check · checked the full admitted domain. Population 6 before admission. Distinct inputs 6 of 6, checked 6, excluded 0, lost 0. Evaluator calls 6. Evaluator only. Sources Example 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.ProofChecking.CheckResult` arguments · routine check · checked the full admitted domain. Population 3 before admission. Distinct inputs 3 of 3, checked 3, excluded 0, lost 0. Evaluator calls 3. Evaluator only. Sources Example 3, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.ProofChecking.AfterCheck` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.ProofChecking.Manifest` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 4, failures 0, unresolved 0.
- Inputs from the budget 17. Evaluator calls 17, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 14 outcomes · 14 by rows · CC 13

**Mutation:** 16 changes · 16 caught by examples

## Trust

No trust entries.

