# Module: Trulic.Cli.BuildPolicy

[Source file](../../src/Trulic.Cli/BuildPolicy.trulic)

_Project: `src/Trulic.Cli`_

**Imports:** [Trulic.Verification.VerificationPolicy](Trulic.Verification.VerificationPolicy.md) { VerificationState }

## Guarantees

- a report error cannot turn a build green · `Passed` · proven

## Scenarios

- each setting applies to its own state · `RejectsClaim` · verified
- the explicit setting takes precedence over a skipped mutation check · `RejectedBy` · verified
- only present results need an explanation · `Counted` · verified
- a separate error can fail a successful run · `Passed` · verified
- only an error beyond the untaken outcomes is a separate diagnostic · `Mutation` · verified
- a pass, separate errors and overlapping causes · `Reasons` · verified

**Evidence in this build** · source `24082048d634`

- **Build:** passed
- **Examples:** 33 passed ([RejectsClaim](Trulic.Cli.BuildPolicy.md#/declarations/function/52656a65637473436c61696d) 9, [RejectedBy](Trulic.Cli.BuildPolicy.md#/declarations/function/52656a65637465644279) 5, [Counted](Trulic.Cli.BuildPolicy.md#/declarations/function/436f756e746564) 4, [Passed](Trulic.Cli.BuildPolicy.md#/declarations/function/506173736564) 4, [Mutation](Trulic.Cli.BuildPolicy.md#/declarations/function/4d75746174696f6e) 5, [Reasons](Trulic.Cli.BuildPolicy.md#/declarations/function/526561736f6e73) 6)
- **Claims about all inputs:** 1 proven: [Passed “a report error cannot turn a build green”](Trulic.Cli.BuildPolicy.md#/functions/Passed/forall/1) `forall (failure, errors) where errors > 0`
- **Outcomes:** 16 of 16 with passing evidence (16 by examples: [RejectsClaim](Trulic.Cli.BuildPolicy.md#/declarations/function/52656a65637473436c61696d) 4, [RejectedBy](Trulic.Cli.BuildPolicy.md#/declarations/function/52656a65637465644279) 8, [Counted](Trulic.Cli.BuildPolicy.md#/declarations/function/436f756e746564) 4)
- **Would we notice a change?** [52 changes](Trulic.Cli.BuildPolicy.md#/evidence) · 52 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/const/557375616c"></a>

### `private const Usual`

**Type:** [FailOn](Trulic.Cli.BuildPolicy.md#/declarations/shape/4661696c4f6e)

**Defined as:** `FailOn { Failed: true, Unverified: true, Refused: false, Sampled: false }`

<a id="/declarations/enum/52656a656374696f6e"></a>

### `private enum Rejection`

| Member | Value | Wire string |
|---|---|---|
| `Accepted` | 0 | `Accepted` |
| `FailOn` | 1 | `FailOn` |
| `GreenBaseline` | 2 | `GreenBaseline` |

<a id="/declarations/enum/54726561746d656e74"></a>

### `private enum Treatment`

| Member | Value | Wire string |
|---|---|---|
| `Absent` | 0 | `Absent` |
| `Excluded` | 1 | `Excluded` |
| `Rejected` | 2 | `Rejected` |

<a id="/declarations/enum/4661696c757265"></a>

### `private enum Failure`

| Member | Value | Wire string |
|---|---|---|
| `Failed` | 0 | `Failed` |
| `Unverified` | 1 | `Unverified` |
| `Refused` | 2 | `Refused` |
| `Sampled` | 3 | `Sampled` |
| `Diagnostic` | 4 | `Diagnostic` |
| `Exploration` | 5 | `Exploration` |
| `Mutation` | 6 | `Mutation` |
| `Proof` | 7 | `Proof` |

<a id="/declarations/shape/4661696c4f6e"></a>

### `private shape FailOn`

| Field | Type |
|-------|------|
| `Failed` | `Boolean` |
| `Unverified` | `Boolean` |
| `Refused` | `Boolean` |
| `Sampled` | `Boolean` |

<a id="/declarations/shape/4d75746174696f6e506c616e"></a>

### `private shape MutationPlan`

| Field | Type |
|-------|------|
| `Update` | `Boolean` |
| `DiagnosticErrors` | `Boolean` |
| `FailingStates` | `Boolean` |

<a id="/declarations/shape/4361757365"></a>

### `private shape Cause`

| Field | Type |
|-------|------|
| `Kind` | [Failure](Trulic.Cli.BuildPolicy.md#/declarations/enum/4661696c757265) |
| `Applies` | `Boolean` |

<a id="/declarations/function/52656a65637473436c61696d"></a>

### `private pure RejectsClaim`(rules: [FailOn](Trulic.Cli.BuildPolicy.md#/declarations/shape/4661696c4f6e), state: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465), sampled: `Boolean`): `Boolean`

Only a verified claim can count as a successful sample.

**Rule:** cases of `state`

| case | result | shown by |
|---|---|---|
| `Failed` | `rules.Failed` | ["the explicit setting takes precedence over a skipped mutation check", row 1](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/1), ["the explicit setting takes precedence over a skipped mutation check", row 2](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/2), ["the explicit setting takes precedence over a skipped mutation check", row 3](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/3), ["each setting applies to its own state", row 1](Trulic.Cli.BuildPolicy.md#/functions/RejectsClaim/verify/1/row/1), ["each setting applies to its own state", row 2](Trulic.Cli.BuildPolicy.md#/functions/RejectsClaim/verify/1/row/2) |
| `Unverified` | `rules.Unverified` | ["each setting applies to its own state", row 3](Trulic.Cli.BuildPolicy.md#/functions/RejectsClaim/verify/1/row/3), ["each setting applies to its own state", row 4](Trulic.Cli.BuildPolicy.md#/functions/RejectsClaim/verify/1/row/4) |
| `Refused` | `rules.Refused` | ["each setting applies to its own state", row 5](Trulic.Cli.BuildPolicy.md#/functions/RejectsClaim/verify/1/row/5), ["each setting applies to its own state", row 6](Trulic.Cli.BuildPolicy.md#/functions/RejectsClaim/verify/1/row/6) |
| `Verified` | `sampled && rules.Sampled` | ["the explicit setting takes precedence over a skipped mutation check", row 4](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/4), ["the explicit setting takes precedence over a skipped mutation check", row 5](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/5), ["each setting applies to its own state", row 7](Trulic.Cli.BuildPolicy.md#/functions/RejectsClaim/verify/1/row/7), ["each setting applies to its own state", row 8](Trulic.Cli.BuildPolicy.md#/functions/RejectsClaim/verify/1/row/8), ["each setting applies to its own state", row 9](Trulic.Cli.BuildPolicy.md#/functions/RejectsClaim/verify/1/row/9) |

**Called by Trulic functions:** [Trulic.Cli.BuildPolicy.RejectedBy](Trulic.Cli.BuildPolicy.md#/declarations/function/52656a65637465644279)

**Reads constants:** [Trulic.Cli.BuildPolicy.Usual](Trulic.Cli.BuildPolicy.md#/declarations/const/557375616c)

**Verified behaviors:**

- **each setting applies to its own state** _[verified]_ — listed examples checked
  - <a id="/functions/RejectsClaim/verify/1/row/1"></a>`(Usual, VerificationState.Failed, false)` == true — inferred: `Usual: FailOn` _[verified]_ — returned a value
  - <a id="/functions/RejectsClaim/verify/1/row/2"></a>`(Usual with { Failed: false }, VerificationState.Failed, true)` == false — inferred: `Usual with { Failed: false }: FailOn` _[verified]_ — returned a value
  - <a id="/functions/RejectsClaim/verify/1/row/3"></a>`(Usual, VerificationState.Unverified, true)` == true — inferred: `Usual: FailOn` _[verified]_ — returned a value
  - <a id="/functions/RejectsClaim/verify/1/row/4"></a>`(Usual with { Unverified: false }, VerificationState.Unverified, false)` == false — inferred: `Usual with { Unverified: false }: FailOn` _[verified]_ — returned a value
  - <a id="/functions/RejectsClaim/verify/1/row/5"></a>`(Usual, VerificationState.Refused, false)` == false — inferred: `Usual: FailOn` _[verified]_ — returned a value
  - <a id="/functions/RejectsClaim/verify/1/row/6"></a>`(Usual with { Refused: true }, VerificationState.Refused, false)` == true — inferred: `Usual with { Refused: true }: FailOn` _[verified]_ — returned a value
  - <a id="/functions/RejectsClaim/verify/1/row/7"></a>`(Usual, VerificationState.Verified, true)` == false — inferred: `Usual: FailOn` _[verified]_ — returned a value
  - <a id="/functions/RejectsClaim/verify/1/row/8"></a>`(Usual with { Sampled: true }, VerificationState.Verified, false)` == false — inferred: `Usual with { Sampled: true }: FailOn` _[verified]_ — returned a value
  - <a id="/functions/RejectsClaim/verify/1/row/9"></a>`(Usual with { Sampled: true }, VerificationState.Verified, true)` == true — inferred: `Usual with { Sampled: true }: FailOn` _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** 1 change · 1 caught by examples

- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.RejectsClaim` ["each setting applies to its own state", row 7](Trulic.Cli.BuildPolicy.md#/functions/RejectsClaim/verify/1/row/7), `Trulic.Cli.BuildPolicy.RejectsClaim` ["each setting applies to its own state", row 8](Trulic.Cli.BuildPolicy.md#/functions/RejectsClaim/verify/1/row/8)

<a id="/declarations/function/52656a65637465644279"></a>

### `private pure RejectedBy`(rules: [FailOn](Trulic.Cli.BuildPolicy.md#/declarations/shape/4661696c4f6e), state: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465), sampled: `Boolean`, skipped: `Boolean`): [Rejection](Trulic.Cli.BuildPolicy.md#/declarations/enum/52656a656374696f6e)

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| `RejectsClaim(rules, state, sampled)` | `Rejection.FailOn` | ["the explicit setting takes precedence over a skipped mutation check", row 1](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/1), ["the explicit setting takes precedence over a skipped mutation check", row 5](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/5) |
| _otherwise_ | `skipped && state != VerificationState.Verified ? Rejection.GreenBaseline : Rejection.Accepted` | ["the explicit setting takes precedence over a skipped mutation check", row 2](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/2), ["the explicit setting takes precedence over a skipped mutation check", row 3](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/3), ["the explicit setting takes precedence over a skipped mutation check", row 4](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/4) |

**Calls:** [Trulic.Cli.BuildPolicy.RejectsClaim](Trulic.Cli.BuildPolicy.md#/declarations/function/52656a65637473436c61696d)

**Reads constants:** [Trulic.Cli.BuildPolicy.Usual](Trulic.Cli.BuildPolicy.md#/declarations/const/557375616c)

**Verified behaviors:**

- **the explicit setting takes precedence over a skipped mutation check** _[verified]_ — listed examples checked
  - <a id="/functions/RejectedBy/verify/1/row/1"></a>`(Usual, VerificationState.Failed, sampled: false, skipped: true)` == Rejection.FailOn — inferred: `Usual: FailOn` _[verified]_ — returned a value
  - <a id="/functions/RejectedBy/verify/1/row/2"></a>`(Usual with { Failed: false }, VerificationState.Failed, sampled: false, skipped: true)` == Rejection.GreenBaseline — inferred: `Usual with { Failed: false }: FailOn` _[verified]_ — returned a value
  - <a id="/functions/RejectedBy/verify/1/row/3"></a>`(Usual with { Failed: false }, VerificationState.Failed, sampled: false, skipped: false)` == Rejection.Accepted — inferred: `Usual with { Failed: false }: FailOn` _[verified]_ — returned a value
  - <a id="/functions/RejectedBy/verify/1/row/4"></a>`(Usual, VerificationState.Verified, sampled: false, skipped: true)` == Rejection.Accepted — inferred: `Usual: FailOn` _[verified]_ — returned a value
  - <a id="/functions/RejectedBy/verify/1/row/5"></a>`(Usual with { Sampled: true }, VerificationState.Verified, sampled: true, skipped: false)` == Rejection.FailOn — inferred: `Usual with { Sampled: true }: FailOn` _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 4

**Mutation:** 8 changes · 8 caught by examples

- `(sampled: Boolean, skipped: Boolean) -> (skipped: Boolean, sampled: Boolean)` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.RejectedBy` ["the explicit setting takes precedence over a skipped mutation check", row 2](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/2), `Trulic.Cli.BuildPolicy.RejectedBy` ["the explicit setting takes precedence over a skipped mutation check", row 5](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/5)
- `if (RejectsClaim(rules, state, sampled)) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.RejectedBy` ["the explicit setting takes precedence over a skipped mutation check", row 1](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/1), `Trulic.Cli.BuildPolicy.RejectedBy` ["the explicit setting takes precedence over a skipped mutation check", row 5](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/5)
- `Rejection.FailOn -> Rejection.GreenBaseline` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.RejectedBy` ["the explicit setting takes precedence over a skipped mutation check", row 1](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/1), `Trulic.Cli.BuildPolicy.RejectedBy` ["the explicit setting takes precedence over a skipped mutation check", row 5](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/5)
- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.RejectedBy` ["the explicit setting takes precedence over a skipped mutation check", row 3](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/3), `Trulic.Cli.BuildPolicy.RejectedBy` ["the explicit setting takes precedence over a skipped mutation check", row 4](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/4)
- `!= -> ==` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.RejectedBy` ["the explicit setting takes precedence over a skipped mutation check", row 2](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/2), `Trulic.Cli.BuildPolicy.RejectedBy` ["the explicit setting takes precedence over a skipped mutation check", row 4](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/4)
- `VerificationState.Verified -> VerificationState.Failed` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.RejectedBy` ["the explicit setting takes precedence over a skipped mutation check", row 2](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/2), `Trulic.Cli.BuildPolicy.RejectedBy` ["the explicit setting takes precedence over a skipped mutation check", row 4](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/4)
- `Rejection.GreenBaseline -> Rejection.Accepted` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.RejectedBy` ["the explicit setting takes precedence over a skipped mutation check", row 2](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/2)
- `Rejection.Accepted -> Rejection.FailOn` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.RejectedBy` ["the explicit setting takes precedence over a skipped mutation check", row 3](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/3), `Trulic.Cli.BuildPolicy.RejectedBy` ["the explicit setting takes precedence over a skipped mutation check", row 4](Trulic.Cli.BuildPolicy.md#/functions/RejectedBy/verify/1/row/4)

<a id="/declarations/function/436f756e746564"></a>

### `private pure Counted`(count: `Integer`, listed: `Boolean`): [Treatment](Trulic.Cli.BuildPolicy.md#/declarations/enum/54726561746d656e74)

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| count is at most 0 (`count <= 0`) | `Treatment.Absent` | ["only present results need an explanation", row 1](Trulic.Cli.BuildPolicy.md#/functions/Counted/verify/1/row/1), ["only present results need an explanation", row 2](Trulic.Cli.BuildPolicy.md#/functions/Counted/verify/1/row/2), ["a pass, separate errors and overlapping causes", row 1](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/1), ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3), ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4) |
| count is greater than 0 | `listed ? Treatment.Rejected : Treatment.Excluded` | ["only present results need an explanation", row 3](Trulic.Cli.BuildPolicy.md#/functions/Counted/verify/1/row/3), ["only present results need an explanation", row 4](Trulic.Cli.BuildPolicy.md#/functions/Counted/verify/1/row/4), ["a pass, separate errors and overlapping causes", row 1](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/1), ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3), ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4), ["a pass, separate errors and overlapping causes", row 5](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/5), ["a pass, separate errors and overlapping causes", row 6](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/6) |

**Called by Trulic functions:** [Trulic.Cli.BuildPolicy.Reasons](Trulic.Cli.BuildPolicy.md#/declarations/function/526561736f6e73)

**Verified behaviors:**

- **only present results need an explanation** _[verified]_ — listed examples checked
  - <a id="/functions/Counted/verify/1/row/1"></a>`(0, false)` == Treatment.Absent _[verified]_ — returned a value
  - <a id="/functions/Counted/verify/1/row/2"></a>`(0, true)` == Treatment.Absent _[verified]_ — returned a value
  - <a id="/functions/Counted/verify/1/row/3"></a>`(1, false)` == Treatment.Excluded _[verified]_ — returned a value
  - <a id="/functions/Counted/verify/1/row/4"></a>`(1, true)` == Treatment.Rejected _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 6 changes · 6 caught by examples

- `if (count <= 0) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Counted` ["only present results need an explanation", row 1](Trulic.Cli.BuildPolicy.md#/functions/Counted/verify/1/row/1), `Trulic.Cli.BuildPolicy.Counted` ["only present results need an explanation", row 2](Trulic.Cli.BuildPolicy.md#/functions/Counted/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 1](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/1), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4)
- `<= -> <` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Counted` ["only present results need an explanation", row 1](Trulic.Cli.BuildPolicy.md#/functions/Counted/verify/1/row/1), `Trulic.Cli.BuildPolicy.Counted` ["only present results need an explanation", row 2](Trulic.Cli.BuildPolicy.md#/functions/Counted/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 1](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/1), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4)
- `Treatment.Absent -> Treatment.Excluded` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Counted` ["only present results need an explanation", row 1](Trulic.Cli.BuildPolicy.md#/functions/Counted/verify/1/row/1), `Trulic.Cli.BuildPolicy.Counted` ["only present results need an explanation", row 2](Trulic.Cli.BuildPolicy.md#/functions/Counted/verify/1/row/2)
- `listed ? … -> !listed ? …` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Counted` ["only present results need an explanation", row 3](Trulic.Cli.BuildPolicy.md#/functions/Counted/verify/1/row/3), `Trulic.Cli.BuildPolicy.Counted` ["only present results need an explanation", row 4](Trulic.Cli.BuildPolicy.md#/functions/Counted/verify/1/row/4), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 1](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/1), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 5](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/5), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 6](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/6)
- `Treatment.Rejected -> Treatment.Absent` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Counted` ["only present results need an explanation", row 4](Trulic.Cli.BuildPolicy.md#/functions/Counted/verify/1/row/4), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 5](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/5), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 6](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/6)
- `Treatment.Excluded -> Treatment.Rejected` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Counted` ["only present results need an explanation", row 3](Trulic.Cli.BuildPolicy.md#/functions/Counted/verify/1/row/3), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 1](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/1), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 5](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/5)

<a id="/declarations/function/506173736564"></a>

### `private pure Passed`(failure: `Boolean`, errors: `Integer`): `Boolean`

**Rule:** `!failure && errors == 0`

**Verified behaviors:**

- **a separate error can fail a successful run** _[verified]_ — listed examples checked
  - <a id="/functions/Passed/verify/1/row/1"></a>`(false, 0)` == true _[verified]_ — returned a value
  - <a id="/functions/Passed/verify/1/row/2"></a>`(false, 1)` == false _[verified]_ — returned a value
  - <a id="/functions/Passed/verify/1/row/3"></a>`(true, 0)` == false _[verified]_ — returned a value
  - `(true, 1)` == false _[verified]_ — returned a value

**Claims about all inputs:**

- <a id="/functions/Passed/forall/1"></a>**a report error cannot turn a build green** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (failure, errors) where errors > 0`
  - `(failure, errors)` == false — inferred: `failure: Boolean`, `errors: Integer`

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 3 changes · 3 caught by examples

- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Passed` ["a separate error can fail a successful run", row 2](Trulic.Cli.BuildPolicy.md#/functions/Passed/verify/1/row/2), `Trulic.Cli.BuildPolicy.Passed` ["a separate error can fail a successful run", row 3](Trulic.Cli.BuildPolicy.md#/functions/Passed/verify/1/row/3)
- `!failure -> failure` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Passed` ["a separate error can fail a successful run", row 1](Trulic.Cli.BuildPolicy.md#/functions/Passed/verify/1/row/1), `Trulic.Cli.BuildPolicy.Passed` ["a separate error can fail a successful run", row 3](Trulic.Cli.BuildPolicy.md#/functions/Passed/verify/1/row/3)
- `== -> !=` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Passed` ["a separate error can fail a successful run", row 1](Trulic.Cli.BuildPolicy.md#/functions/Passed/verify/1/row/1), `Trulic.Cli.BuildPolicy.Passed` ["a separate error can fail a successful run", row 2](Trulic.Cli.BuildPolicy.md#/functions/Passed/verify/1/row/2)

<a id="/declarations/function/4d75746174696f6e"></a>

### `private pure Mutation`(update: `Boolean`, explorationErrors: `Integer`, errors: `Integer`, untaken: `Integer`, failed: `Boolean`): [MutationPlan](Trulic.Cli.BuildPolicy.md#/declarations/shape/4d75746174696f6e506c616e)

An untaken outcome counts with the failing states. Other errors block mutation separately.

**Rule:**

```trulic
MutationPlan {
    Update: update && explorationErrors == 0
    DiagnosticErrors: errors > untaken
    FailingStates: failed || untaken > 0
}
```

**Verified behaviors:**

- **only an error beyond the untaken outcomes is a separate diagnostic** _[verified]_ — listed examples checked
  - <a id="/functions/Mutation/verify/1/row/1"></a>`(update: true, explorationErrors: 0, errors: 0, untaken: 0, failed: false)` is { Update: true, DiagnosticErrors: false, FailingStates: false } _[verified]_ — returned a value
    - checks `result.Update`, `result.DiagnosticErrors`, `result.FailingStates`
  - <a id="/functions/Mutation/verify/1/row/2"></a>`(update: false, explorationErrors: 0, errors: 1, untaken: 0, failed: false)` is { Update: false, DiagnosticErrors: true, FailingStates: false } _[verified]_ — returned a value
    - checks `result.Update`, `result.DiagnosticErrors`, `result.FailingStates`
  - <a id="/functions/Mutation/verify/1/row/3"></a>`(update: true, explorationErrors: 1, errors: 1, untaken: 1, failed: false)` is { Update: false, DiagnosticErrors: false, FailingStates: true } _[verified]_ — returned a value
    - checks `result.Update`, `result.DiagnosticErrors`, `result.FailingStates`
  - <a id="/functions/Mutation/verify/1/row/4"></a>`(update: true, explorationErrors: 0, errors: 2, untaken: 1, failed: true)` is { Update: true, DiagnosticErrors: true, FailingStates: true } _[verified]_ — returned a value
    - checks `result.Update`, `result.DiagnosticErrors`, `result.FailingStates`
  - <a id="/functions/Mutation/verify/1/row/5"></a>`(update: false, explorationErrors: 1, errors: 0, untaken: 0, failed: true)` is { Update: false, DiagnosticErrors: false, FailingStates: true } _[verified]_ — returned a value
    - checks `result.Update`, `result.DiagnosticErrors`, `result.FailingStates`

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 7 changes · 7 caught by examples

- `(explorationErrors: Integer, errors: Integer) -> (errors: Integer, explorationErrors: Integer)` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Mutation` ["only an error beyond the untaken outcomes is a separate diagnostic", row 2](Trulic.Cli.BuildPolicy.md#/functions/Mutation/verify/1/row/2), `Trulic.Cli.BuildPolicy.Mutation` ["only an error beyond the untaken outcomes is a separate diagnostic", row 4](Trulic.Cli.BuildPolicy.md#/functions/Mutation/verify/1/row/4), `Trulic.Cli.BuildPolicy.Mutation` ["only an error beyond the untaken outcomes is a separate diagnostic", row 5](Trulic.Cli.BuildPolicy.md#/functions/Mutation/verify/1/row/5)
- `(errors: Integer, untaken: Integer) -> (untaken: Integer, errors: Integer)` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Mutation` ["only an error beyond the untaken outcomes is a separate diagnostic", row 2](Trulic.Cli.BuildPolicy.md#/functions/Mutation/verify/1/row/2), `Trulic.Cli.BuildPolicy.Mutation` ["only an error beyond the untaken outcomes is a separate diagnostic", row 4](Trulic.Cli.BuildPolicy.md#/functions/Mutation/verify/1/row/4)
- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Mutation` ["only an error beyond the untaken outcomes is a separate diagnostic", row 2](Trulic.Cli.BuildPolicy.md#/functions/Mutation/verify/1/row/2), `Trulic.Cli.BuildPolicy.Mutation` ["only an error beyond the untaken outcomes is a separate diagnostic", row 3](Trulic.Cli.BuildPolicy.md#/functions/Mutation/verify/1/row/3)
- `== -> !=` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Mutation` ["only an error beyond the untaken outcomes is a separate diagnostic", row 1](Trulic.Cli.BuildPolicy.md#/functions/Mutation/verify/1/row/1), `Trulic.Cli.BuildPolicy.Mutation` ["only an error beyond the untaken outcomes is a separate diagnostic", row 3](Trulic.Cli.BuildPolicy.md#/functions/Mutation/verify/1/row/3), `Trulic.Cli.BuildPolicy.Mutation` ["only an error beyond the untaken outcomes is a separate diagnostic", row 4](Trulic.Cli.BuildPolicy.md#/functions/Mutation/verify/1/row/4)
- `> -> >=` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Mutation` ["only an error beyond the untaken outcomes is a separate diagnostic", row 1](Trulic.Cli.BuildPolicy.md#/functions/Mutation/verify/1/row/1), `Trulic.Cli.BuildPolicy.Mutation` ["only an error beyond the untaken outcomes is a separate diagnostic", row 3](Trulic.Cli.BuildPolicy.md#/functions/Mutation/verify/1/row/3), `Trulic.Cli.BuildPolicy.Mutation` ["only an error beyond the untaken outcomes is a separate diagnostic", row 5](Trulic.Cli.BuildPolicy.md#/functions/Mutation/verify/1/row/5)
- `|| -> &&` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Mutation` ["only an error beyond the untaken outcomes is a separate diagnostic", row 3](Trulic.Cli.BuildPolicy.md#/functions/Mutation/verify/1/row/3), `Trulic.Cli.BuildPolicy.Mutation` ["only an error beyond the untaken outcomes is a separate diagnostic", row 5](Trulic.Cli.BuildPolicy.md#/functions/Mutation/verify/1/row/5)
- `> -> >=` (occurrence 2) caught by `Trulic.Cli.BuildPolicy.Mutation` ["only an error beyond the untaken outcomes is a separate diagnostic", row 1](Trulic.Cli.BuildPolicy.md#/functions/Mutation/verify/1/row/1), `Trulic.Cli.BuildPolicy.Mutation` ["only an error beyond the untaken outcomes is a separate diagnostic", row 2](Trulic.Cli.BuildPolicy.md#/functions/Mutation/verify/1/row/2)

<a id="/declarations/function/526561736f6e73"></a>

### `private pure Reasons`(rules: [FailOn](Trulic.Cli.BuildPolicy.md#/declarations/shape/4661696c4f6e), failed: `Integer`, unverified: `Integer`, refused: `Integer`, sampled: `Integer`, diagnostics: `Integer`, exploration: `Integer`, mutation: `Integer`, proof: `Integer`): List\<[Failure](Trulic.Cli.BuildPolicy.md#/declarations/enum/4661696c757265)\>

The guide lists all causes in order. Only claim results depend on verify.failOn.

**Calculations**

- `causes` = `[Cause { Kind: Failure.Failed, Applies: Counted(failed, rules.Failed) == Treatment.Rejected }, Cause { Kind: Failure.Unverified, Applies: Counted(unverified, rules.Unverified) == Treatment.Rejected }, Cause { Kind: Failure.Refused, Applies: Counted(refused, rules.Refused) == Treatment.Rejected }, Cause { Kind: Failure.Sampled, Applies: Counted(sampled, rules.Sampled) == Treatment.Rejected }, Cause { Kind: Failure.Diagnostic, Applies: diagnostics > 0 }, Cause { Kind: Failure.Exploration, Applies: exploration > 0 }, Cause { Kind: Failure.Mutation, Applies: mutation > 0 }, Cause { Kind: Failure.Proof, Applies: proof > 0 },]`

**Rule:** `causes.filter(cause => cause.Applies).map(cause => cause.Kind)`

**Calls:** [Trulic.Cli.BuildPolicy.Counted](Trulic.Cli.BuildPolicy.md#/declarations/function/436f756e746564)

**Reads constants:** [Trulic.Cli.BuildPolicy.Usual](Trulic.Cli.BuildPolicy.md#/declarations/const/557375616c)

**Verified behaviors:**

- **a pass, separate errors and overlapping causes** _[verified]_ — listed examples checked
  - <a id="/functions/Reasons/verify/1/row/1"></a>`(Usual, failed: 0, unverified: 0, refused: 2, sampled: 1, diagnostics: 0, exploration: 0, mutation: 0, proof: 0)` == [] — inferred: `Usual: FailOn`, `[]: List<Failure>` _[verified]_ — returned a value
  - <a id="/functions/Reasons/verify/1/row/2"></a>`(Usual, failed: 1, unverified: 0, refused: 1, sampled: 0, diagnostics: 1, exploration: 0, mutation: 1, proof: 0)` == [Failure.Failed, Failure.Diagnostic, Failure.Mutation] — inferred: `Usual: FailOn` _[verified]_ — returned a value
  - <a id="/functions/Reasons/verify/1/row/3"></a>`(Usual, failed: 0, unverified: 1, refused: 0, sampled: 1, diagnostics: 0, exploration: 1, mutation: 0, proof: 1)` == [Failure.Unverified, Failure.Exploration, Failure.Proof] — inferred: `Usual: FailOn` _[verified]_ — returned a value
  - <a id="/functions/Reasons/verify/1/row/4"></a>`(Usual with { Sampled: true }, failed: 0, unverified: 0, refused: 0, sampled: 1, diagnostics: 0, exploration: 0, mutation: 0, proof: 0)` == [Failure.Sampled] — inferred: `Usual with { Sampled: true }: FailOn` _[verified]_ — returned a value
  - <a id="/functions/Reasons/verify/1/row/5"></a>`(Usual with { Failed: false, Unverified: false, Refused: true, Sampled: true }, failed: 1, unverified: 1, refused: 1, sampled: 1, diagnostics: 0, exploration: 0, mutation: 0, proof: 0)` == [Failure.Refused, Failure.Sampled] — inferred: `Usual with { Failed: false, Unverified: false, Refused: true, Sampled: true }: FailOn` _[verified]_ — returned a value
  - <a id="/functions/Reasons/verify/1/row/6"></a>`(Usual with { Refused: true, Sampled: true }, failed: 1, unverified: 1, refused: 1, sampled: 1, diagnostics: 1, exploration: 1, mutation: 1, proof: 1)` == [Failure.Failed, Failure.Unverified, Failure.Refused, Failure.Sampled, Failure.Diagnostic, Failure.Exploration, Failure.Mutation, Failure.Proof] — inferred: `Usual with { Refused: true, Sampled: true }: FailOn` _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 27 changes · 27 caught by examples

- `(failed: Integer, unverified: Integer) -> (unverified: Integer, failed: Integer)` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3)
- `(unverified: Integer, refused: Integer) -> (refused: Integer, unverified: Integer)` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 1](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/1), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3)
- `(refused: Integer, sampled: Integer) -> (sampled: Integer, refused: Integer)` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4)
- `(sampled: Integer, diagnostics: Integer) -> (diagnostics: Integer, sampled: Integer)` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 1](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/1), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 5](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/5)
- `(diagnostics: Integer, exploration: Integer) -> (exploration: Integer, diagnostics: Integer)` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3)
- `(exploration: Integer, mutation: Integer) -> (mutation: Integer, exploration: Integer)` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3)
- `(mutation: Integer, proof: Integer) -> (proof: Integer, mutation: Integer)` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3)
- `Failure.Failed -> Failure.Unverified` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 6](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/6)
- `== -> !=` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 1](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/1), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 5](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/5), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 6](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/6)
- `Treatment.Rejected -> Treatment.Absent` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 1](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/1), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 6](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/6)
- `Failure.Unverified -> Failure.Refused` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 6](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/6)
- `== -> !=` (occurrence 2) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 1](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/1), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 5](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/5), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 6](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/6)
- `Treatment.Rejected -> Treatment.Absent` (occurrence 2) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 1](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/1), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 6](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/6)
- `Failure.Refused -> Failure.Sampled` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 5](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/5), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 6](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/6)
- `== -> !=` (occurrence 3) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 1](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/1), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 5](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/5), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 6](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/6)
- `Treatment.Rejected -> Treatment.Absent` (occurrence 3) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 5](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/5), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 6](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/6)
- `Failure.Sampled -> Failure.Diagnostic` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 5](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/5), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 6](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/6)
- `== -> !=` (occurrence 4) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 1](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/1), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 5](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/5), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 6](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/6)
- `Treatment.Rejected -> Treatment.Absent` (occurrence 4) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 5](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/5), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 6](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/6)
- `Failure.Diagnostic -> Failure.Exploration` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 6](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/6)
- `> -> >=` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 1](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/1), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 5](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/5)
- `Failure.Exploration -> Failure.Mutation` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 6](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/6)
- `> -> >=` (occurrence 2) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 1](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/1), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 5](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/5)
- `Failure.Mutation -> Failure.Proof` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 6](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/6)
- `> -> >=` (occurrence 3) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 1](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/1), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 5](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/5)
- `Failure.Proof -> Failure.Failed` (occurrence 1) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 3](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/3), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 6](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/6)
- `> -> >=` (occurrence 4) caught by `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 1](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/1), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 2](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/2), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 4](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/4), `Trulic.Cli.BuildPolicy.Reasons` ["a pass, separate errors and overlapping causes", row 5](Trulic.Cli.BuildPolicy.md#/functions/Reasons/verify/1/row/5)

## Verification work

- `Trulic.Cli.BuildPolicy.Passed` at 103:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 101, lost 0. Completed checks per assertion #1 = 99. Evaluator calls 99, reused observations 0.
- `Trulic.Cli.BuildPolicy.RejectsClaim` arguments · routine check · reached the input budget. Population 128 before admission. Distinct inputs 31 of 31, checked 31, excluded 0, lost 0. Evaluator calls 31. Evaluator only. Sources Example 9, Trace 3, Boundary 20, Draw 3. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.BuildPolicy.RejectedBy` arguments · routine check · reached the input budget. Population 256 before admission. Distinct inputs 31 of 31, checked 31, excluded 0, lost 0. Evaluator calls 31. Evaluator only. Sources Example 5, Boundary 21, Draw 6. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.BuildPolicy.Counted` arguments · routine check · reached the input budget. Distinct inputs 31 of 31, checked 31, excluded 0, lost 0. Evaluator calls 31. Evaluator only. Sources Example 4, Trace 3, Boundary 8, Draw 26. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.BuildPolicy.Passed` arguments · routine check · reached the input budget. Distinct inputs 31 of 31, checked 31, excluded 0, lost 0. Evaluator calls 31. Evaluator only. Sources Example 4, Boundary 8, Draw 25. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.BuildPolicy.Mutation` arguments · routine check · reached the input budget. Distinct inputs 31 of 31, checked 31, excluded 0, lost 0. Evaluator calls 31. Evaluator only. Sources Example 5, Boundary 21, Draw 5. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.BuildPolicy.Reasons` arguments · routine check · reached the input budget. Distinct inputs 31 of 31, checked 31, excluded 0, lost 0. Evaluator calls 31. Evaluator only. Sources Example 6, Boundary 22, Draw 3. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.BuildPolicy.Passed` claim at 103:3, assertion 1 bindings · proof control on prior inputs only · checked only the available bindings. Distinct inputs 31 of 31, checked 13, excluded 18, lost 0. Evaluator calls 13. Evaluator only. Sources Example 4, Boundary 8, Draw 25. Independent draws 0. Generator 5, seed 42.
- Exploration · questions 7, failures 0, unresolved 6.
- Inputs from the budget 186. Evaluator calls 199, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.
- Claim samples 1 · evaluator calls 99, reused observations 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 16 outcomes · 16 by rows · CC 14

**Mutation:** 52 changes · 52 caught by examples

## Trust

No trust entries.

