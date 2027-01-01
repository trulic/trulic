# Module: Trulic.Cli.ReportPolicy

[Source file](../../src/Trulic.Cli/ReportPolicy.trulic)

_Project: `src/Trulic.Cli`_

**Imports:** [Trulic.Verification.VerificationPolicy](Trulic.Verification.VerificationPolicy.md) { BuildProblemKind, ClaimKind, CountsAsFailure, VerificationState }

## Scenarios

- a tool error differs from a failed rule · `Problem` · verified
- a diagnostic already reports the failure · `Route` · verified
- examples keep their result and other claims can have a separate problem · `Route` · verified
- check always reports examples · `Example` · verified
- a failed example stays an error even if the build excludes the state · `Severity` · verified
- do not suggest a narrower command than the location permits · `Repeat` · verified
- replay can confirm a failure with exit zero · `Verdict` · verified
- a protected case never gives a path · `ReplayOf` · verified
- a check without examples needs only source errors · `DiagnosticRepeat` · verified

**Evidence in this build** · source `ae7f33a8fe28`

- **Build:** passed
- **Examples:** 48 passed ([Problem](Trulic.Cli.ReportPolicy.md#/declarations/function/50726f626c656d) 5, [Route](Trulic.Cli.ReportPolicy.md#/declarations/function/526f757465) 13, [Example](Trulic.Cli.ReportPolicy.md#/declarations/function/4578616d706c65) 4, [Severity](Trulic.Cli.ReportPolicy.md#/declarations/function/5365766572697479) 5, [Repeat](Trulic.Cli.ReportPolicy.md#/declarations/function/526570656174) 6, [Verdict](Trulic.Cli.ReportPolicy.md#/declarations/function/56657264696374) 7, [ReplayOf](Trulic.Cli.ReportPolicy.md#/declarations/function/5265706c61794f66) 4, [DiagnosticRepeat](Trulic.Cli.ReportPolicy.md#/declarations/function/446961676e6f73746963526570656174) 4)
- **Claims about all inputs:** none
- **Outcomes:** 69 of 69 with passing evidence (69 by examples: [Problem](Trulic.Cli.ReportPolicy.md#/declarations/function/50726f626c656d) 5, [Route](Trulic.Cli.ReportPolicy.md#/declarations/function/526f757465) 32, [Severity](Trulic.Cli.ReportPolicy.md#/declarations/function/5365766572697479) 8, [Repeat](Trulic.Cli.ReportPolicy.md#/declarations/function/526570656174) 10, [Verdict](Trulic.Cli.ReportPolicy.md#/declarations/function/56657264696374) 6, [ReplayOf](Trulic.Cli.ReportPolicy.md#/declarations/function/5265706c61794f66) 4, [DiagnosticRepeat](Trulic.Cli.ReportPolicy.md#/declarations/function/446961676e6f73746963526570656174) 4)
- **Would we notice a change?** [79 changes](Trulic.Cli.ReportPolicy.md#/evidence) · 79 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/50726f626c656d526561736f6e"></a>

### `private enum ProblemReason`

| Member | Value | Wire string |
|---|---|---|
| `Other` | 0 | `Other` |
| `OperationalResourceFailure` | 1 | `OperationalResourceFailure` |
| `EncoderError` | 2 | `EncoderError` |
| `TimeoutInDischarge` | 3 | `TimeoutInDischarge` |
| `ToolchainDisagreement` | 4 | `ToolchainDisagreement` |

<a id="/declarations/enum/526f77526f757465"></a>

### `private enum RowRoute`

| Member | Value | Wire string |
|---|---|---|
| `DiagnosticOnly` | 0 | `DiagnosticOnly` |
| `Excluded` | 1 | `Excluded` |
| `Error` | 2 | `Error` |
| `Row` | 3 | `Row` |
| `RejectRefused` | 4 | `RejectRefused` |
| `RejectSampled` | 5 | `RejectSampled` |

<a id="/declarations/enum/52657065617453636f7065"></a>

### `private enum RepeatScope`

| Member | Value | Wire string |
|---|---|---|
| `Hidden` | 0 | `Hidden` |
| `Build` | 1 | `Build` |
| `AllExamples` | 2 | `AllExamples` |
| `WorkspaceLine` | 3 | `WorkspaceLine` |
| `ProjectLine` | 4 | `ProjectLine` |
| `RuleLine` | 5 | `RuleLine` |

<a id="/declarations/enum/5265706c617943617365"></a>

### `private enum ReplayCase`

| Member | Value | Wire string |
|---|---|---|
| `Protected` | 0 | `Protected` |
| `Missing` | 1 | `Missing` |
| `Saved` | 2 | `Saved` |

<a id="/declarations/enum/446961676e6f7374696353636f7065"></a>

### `private enum DiagnosticScope`

| Member | Value | Wire string |
|---|---|---|
| `Build` | 0 | `Build` |
| `Examples` | 1 | `Examples` |
| `Source` | 2 | `Source` |

<a id="/declarations/function/50726f626c656d"></a>

### `private pure Problem`(reason: [ProblemReason](Trulic.Cli.ReportPolicy.md#/declarations/enum/50726f626c656d526561736f6e)): [BuildProblemKind](Trulic.Verification.VerificationPolicy.md#/declarations/union/4275696c6450726f626c656d4b696e64)

**Rule:** cases of `reason`

| case | result | shown by |
|---|---|---|
| `Other` | `BuildProblemKind.Failure` | ["a tool error differs from a failed rule", row 1](Trulic.Cli.ReportPolicy.md#/functions/Problem/verify/1/row/1), ["examples keep their result and other claims can have a separate problem", row 4](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/4) |
| `OperationalResourceFailure` | `BuildProblemKind.Error` | ["a tool error differs from a failed rule", row 2](Trulic.Cli.ReportPolicy.md#/functions/Problem/verify/1/row/2) |
| `EncoderError` | `BuildProblemKind.Error` | ["a tool error differs from a failed rule", row 3](Trulic.Cli.ReportPolicy.md#/functions/Problem/verify/1/row/3) |
| `TimeoutInDischarge` | `BuildProblemKind.Error` | ["a tool error differs from a failed rule", row 4](Trulic.Cli.ReportPolicy.md#/functions/Problem/verify/1/row/4) |
| `ToolchainDisagreement` | `BuildProblemKind.Error` | ["a tool error differs from a failed rule", row 5](Trulic.Cli.ReportPolicy.md#/functions/Problem/verify/1/row/5), ["examples keep their result and other claims can have a separate problem", row 3](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/3) |

**Called by Trulic functions:** [Trulic.Cli.ReportPolicy.Route](Trulic.Cli.ReportPolicy.md#/declarations/function/526f757465)

**Verified behaviors:**

- **a tool error differs from a failed rule** _[verified]_ — listed examples checked
  - <a id="/functions/Problem/verify/1/row/1"></a>`ProblemReason.Other` == BuildProblemKind.Failure _[verified]_ — returned a value
  - <a id="/functions/Problem/verify/1/row/2"></a>`ProblemReason.OperationalResourceFailure` == BuildProblemKind.Error _[verified]_ — returned a value
  - <a id="/functions/Problem/verify/1/row/3"></a>`ProblemReason.EncoderError` == BuildProblemKind.Error _[verified]_ — returned a value
  - <a id="/functions/Problem/verify/1/row/4"></a>`ProblemReason.TimeoutInDischarge` == BuildProblemKind.Error _[verified]_ — returned a value
  - <a id="/functions/Problem/verify/1/row/5"></a>`ProblemReason.ToolchainDisagreement` == BuildProblemKind.Error _[verified]_ — returned a value

**Evidence:** 5 outcomes · 5 by rows · CC 5

**Mutation:** 5 changes · 5 caught by examples

- `BuildProblemKind.Failure -> BuildProblemKind.Error` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Problem` ["a tool error differs from a failed rule", row 1](Trulic.Cli.ReportPolicy.md#/functions/Problem/verify/1/row/1), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 4](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/4)
- `BuildProblemKind.Error -> BuildProblemKind.Excluded` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Problem` ["a tool error differs from a failed rule", row 2](Trulic.Cli.ReportPolicy.md#/functions/Problem/verify/1/row/2)
- `BuildProblemKind.Error -> BuildProblemKind.Excluded` (occurrence 2) caught by `Trulic.Cli.ReportPolicy.Problem` ["a tool error differs from a failed rule", row 3](Trulic.Cli.ReportPolicy.md#/functions/Problem/verify/1/row/3)
- `BuildProblemKind.Error -> BuildProblemKind.Excluded` (occurrence 3) caught by `Trulic.Cli.ReportPolicy.Problem` ["a tool error differs from a failed rule", row 4](Trulic.Cli.ReportPolicy.md#/functions/Problem/verify/1/row/4)
- `BuildProblemKind.Error -> BuildProblemKind.Excluded` (occurrence 4) caught by `Trulic.Cli.ReportPolicy.Problem` ["a tool error differs from a failed rule", row 5](Trulic.Cli.ReportPolicy.md#/functions/Problem/verify/1/row/5), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 3](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/3)

<a id="/declarations/function/526f757465"></a>

### `private pure Route`(state: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465), kind: [ClaimKind](Trulic.Verification.VerificationPolicy.md#/declarations/union/436c61696d4b696e64), diagnosed: `Boolean`, rejected: `Boolean`, reason: [ProblemReason](Trulic.Cli.ReportPolicy.md#/declarations/enum/50726f626c656d526561736f6e)): [RowRoute](Trulic.Cli.ReportPolicy.md#/declarations/enum/526f77526f757465)

Count a diagnosed obligation once. Keep the evidence for a refusal or a successful sample.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (diagnosed) {
        if (state == VerificationState.Verified || state == VerificationState.Refused && kind == ClaimKind.Forall) {
            return RowRoute.Row
        }
        return RowRoute.DiagnosticOnly
    }
    if (CountsAsFailure(state) && kind != ClaimKind.Verify) {
        if (!rejected) {
            return RowRoute.Excluded
        }
        if (Problem(reason) == BuildProblemKind.Error) {
            return RowRoute.Error
        }
    }
    if (rejected && state == VerificationState.Refused) {
        return RowRoute.RejectRefused
    }
    if (rejected && state == VerificationState.Verified) {
        return RowRoute.RejectSampled
    }
    return RowRoute.Row
}
```

</details>

**Calls:** [Trulic.Cli.ReportPolicy.Problem](Trulic.Cli.ReportPolicy.md#/declarations/function/50726f626c656d), [Trulic.Verification.VerificationPolicy.CountsAsFailure](Trulic.Verification.VerificationPolicy.md#/declarations/function/436f756e747341734661696c757265)

**Verified behaviors:**

- **a diagnostic already reports the failure** _[verified]_ — listed examples checked
  - <a id="/functions/Route/verify/1/row/1"></a>`(VerificationState.Failed, ClaimKind.Verify, diagnosed: true, rejected: true, reason: ProblemReason.Other)` == RowRoute.DiagnosticOnly _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/2"></a>`(VerificationState.Unverified, ClaimKind.Forall, diagnosed: true, rejected: false, reason: ProblemReason.TimeoutInDischarge)` == RowRoute.DiagnosticOnly _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/3"></a>`(VerificationState.Refused, ClaimKind.ModuleVc, diagnosed: true, rejected: true, reason: ProblemReason.Other)` == RowRoute.DiagnosticOnly _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/4"></a>`(VerificationState.Refused, ClaimKind.Forall, diagnosed: true, rejected: true, reason: ProblemReason.Other)` == RowRoute.Row _[verified]_ — returned a value
  - <a id="/functions/Route/verify/1/row/5"></a>`(VerificationState.Verified, ClaimKind.Forall, diagnosed: true, rejected: true, reason: ProblemReason.Other)` == RowRoute.Row _[verified]_ — returned a value
- **examples keep their result and other claims can have a separate problem** _[verified]_ — listed examples checked
  - <a id="/functions/Route/verify/2/row/1"></a>`(VerificationState.Failed, ClaimKind.Verify, diagnosed: false, rejected: false, reason: ProblemReason.OperationalResourceFailure)` == RowRoute.Row _[verified]_ — returned a value
  - <a id="/functions/Route/verify/2/row/2"></a>`(VerificationState.Failed, ClaimKind.Forall, diagnosed: false, rejected: false, reason: ProblemReason.EncoderError)` == RowRoute.Excluded _[verified]_ — returned a value
  - <a id="/functions/Route/verify/2/row/3"></a>`(VerificationState.Unverified, ClaimKind.ModuleVc, diagnosed: false, rejected: true, reason: ProblemReason.ToolchainDisagreement)` == RowRoute.Error _[verified]_ — returned a value
  - <a id="/functions/Route/verify/2/row/4"></a>`(VerificationState.Unverified, ClaimKind.Forall, diagnosed: false, rejected: true, reason: ProblemReason.Other)` == RowRoute.Row _[verified]_ — returned a value
  - <a id="/functions/Route/verify/2/row/5"></a>`(VerificationState.Refused, ClaimKind.Forall, diagnosed: false, rejected: true, reason: ProblemReason.Other)` == RowRoute.RejectRefused _[verified]_ — returned a value
  - <a id="/functions/Route/verify/2/row/6"></a>`(VerificationState.Refused, ClaimKind.Forall, diagnosed: false, rejected: false, reason: ProblemReason.TimeoutInDischarge)` == RowRoute.Row _[verified]_ — returned a value
  - <a id="/functions/Route/verify/2/row/7"></a>`(VerificationState.Verified, ClaimKind.Forall, diagnosed: false, rejected: true, reason: ProblemReason.Other)` == RowRoute.RejectSampled _[verified]_ — returned a value
  - <a id="/functions/Route/verify/2/row/8"></a>`(VerificationState.Verified, ClaimKind.Forall, diagnosed: false, rejected: false, reason: ProblemReason.Other)` == RowRoute.Row _[verified]_ — returned a value

**Evidence:** 32 outcomes · 32 by rows · CC 13

**Mutation:** 35 changes · 35 caught by examples

- `(diagnosed: Boolean, rejected: Boolean) -> (rejected: Boolean, diagnosed: Boolean)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 2](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/2), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 3](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/3), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 4](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/4), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 5](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/5), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 7](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/7)
- `if (diagnosed) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 1](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/1), `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 2](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/2), `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 3](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/3), `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 4](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/4), `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 5](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/5)
- `if (state == VerificationState.Verified || state == VerificationState.Refused && kind == ClaimKind.Forall) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 4](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/4), `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 5](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/5)
- `|| -> &&` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 4](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/4), `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 5](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/5)
- `== -> !=` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 1](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/1), `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 2](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/2), `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 3](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/3), `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 5](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/5)
- `VerificationState.Verified -> VerificationState.Failed` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 1](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/1), `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 5](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/5)
- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 2](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/2), `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 3](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/3)
- `== -> !=` (occurrence 2) caught by `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 2](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/2), `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 4](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/4)
- `VerificationState.Refused -> VerificationState.Verified` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 4](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/4)
- `== -> !=` (occurrence 3) caught by `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 3](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/3), `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 4](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/4)
- `ClaimKind.Forall -> ClaimKind.ModuleVc` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 3](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/3), `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 4](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/4)
- `RowRoute.Row -> RowRoute.RejectRefused` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 4](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/4), `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 5](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/5)
- `RowRoute.DiagnosticOnly -> RowRoute.Excluded` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 1](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/1), `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 2](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/2), `Trulic.Cli.ReportPolicy.Route` ["a diagnostic already reports the failure", row 3](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/1/row/3)
- `if (CountsAsFailure(state) && kind != ClaimKind.Verify) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 2](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/2), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 3](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/3)
- `&& -> ||` (occurrence 2) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 1](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/1), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 6](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/6), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 8](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/8)
- `!= -> ==` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 1](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/1), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 2](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/2), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 3](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/3)
- `ClaimKind.Verify -> ClaimKind.Forall` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 1](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/1), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 2](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/2)
- `if (!rejected) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 2](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/2)
- `!rejected -> rejected` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 2](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/2), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 3](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/3), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 4](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/4)
- `RowRoute.Excluded -> RowRoute.Error` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 2](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/2)
- `if (Problem(reason) == BuildProblemKind.Error) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 3](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/3)
- `== -> !=` (occurrence 4) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 3](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/3), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 4](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/4)
- `BuildProblemKind.Error -> BuildProblemKind.Excluded` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 3](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/3)
- `RowRoute.Error -> RowRoute.Row` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 3](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/3)
- `if (rejected && state == VerificationState.Refused) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 5](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/5)
- `&& -> ||` (occurrence 3) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 4](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/4), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 6](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/6), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 7](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/7)
- `== -> !=` (occurrence 5) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 4](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/4), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 5](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/5), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 7](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/7)
- `VerificationState.Refused -> VerificationState.Verified` (occurrence 2) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 5](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/5), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 7](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/7)
- `RowRoute.RejectRefused -> RowRoute.RejectSampled` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 5](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/5)
- `if (rejected && state == VerificationState.Verified) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 7](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/7)
- `&& -> ||` (occurrence 4) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 4](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/4), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 8](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/8)
- `== -> !=` (occurrence 6) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 4](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/4), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 7](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/7)
- `VerificationState.Verified -> VerificationState.Failed` (occurrence 2) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 7](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/7)
- `RowRoute.RejectSampled -> RowRoute.DiagnosticOnly` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 7](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/7)
- `RowRoute.Row -> RowRoute.RejectRefused` (occurrence 2) caught by `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 1](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/1), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 4](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/4), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 6](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/6), `Trulic.Cli.ReportPolicy.Route` ["examples keep their result and other claims can have a separate problem", row 8](Trulic.Cli.ReportPolicy.md#/functions/Route/verify/2/row/8)

<a id="/declarations/function/4578616d706c65"></a>

### `private pure Example`(checking: `Boolean`, kind: [ClaimKind](Trulic.Verification.VerificationPolicy.md#/declarations/union/436c61696d4b696e64)): `Boolean`

**Rule:** `checking || kind == ClaimKind.Verify`

**Verified behaviors:**

- **check always reports examples** _[verified]_ — listed examples checked
  - <a id="/functions/Example/verify/1/row/1"></a>`(true, ClaimKind.Forall)` == true _[verified]_ — returned a value
  - <a id="/functions/Example/verify/1/row/2"></a>`(false, ClaimKind.Verify)` == true _[verified]_ — returned a value
  - <a id="/functions/Example/verify/1/row/3"></a>`(false, ClaimKind.Forall)` == false _[verified]_ — returned a value
  - <a id="/functions/Example/verify/1/row/4"></a>`(false, ClaimKind.ModuleVc)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 3 changes · 3 caught by examples

- `|| -> &&` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Example` ["check always reports examples", row 1](Trulic.Cli.ReportPolicy.md#/functions/Example/verify/1/row/1), `Trulic.Cli.ReportPolicy.Example` ["check always reports examples", row 2](Trulic.Cli.ReportPolicy.md#/functions/Example/verify/1/row/2)
- `== -> !=` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Example` ["check always reports examples", row 2](Trulic.Cli.ReportPolicy.md#/functions/Example/verify/1/row/2), `Trulic.Cli.ReportPolicy.Example` ["check always reports examples", row 3](Trulic.Cli.ReportPolicy.md#/functions/Example/verify/1/row/3), `Trulic.Cli.ReportPolicy.Example` ["check always reports examples", row 4](Trulic.Cli.ReportPolicy.md#/functions/Example/verify/1/row/4)
- `ClaimKind.Verify -> ClaimKind.Forall` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Example` ["check always reports examples", row 2](Trulic.Cli.ReportPolicy.md#/functions/Example/verify/1/row/2), `Trulic.Cli.ReportPolicy.Example` ["check always reports examples", row 3](Trulic.Cli.ReportPolicy.md#/functions/Example/verify/1/row/3)

<a id="/declarations/function/5365766572697479"></a>

### `private pure Severity`(state: [VerificationState](Trulic.Verification.VerificationPolicy.md#/declarations/union/566572696669636174696f6e5374617465), example: `Boolean`, rejected: `Boolean`): `String`

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| `example && CountsAsFailure(state) \|\| rejected` | `"error"` | ["a failed example stays an error even if the build excludes the state", row 1](Trulic.Cli.ReportPolicy.md#/functions/Severity/verify/1/row/1), ["a failed example stays an error even if the build excludes the state", row 2](Trulic.Cli.ReportPolicy.md#/functions/Severity/verify/1/row/2), ["a failed example stays an error even if the build excludes the state", row 5](Trulic.Cli.ReportPolicy.md#/functions/Severity/verify/1/row/5) |
| _otherwise_ | `"warning"` | ["a failed example stays an error even if the build excludes the state", row 3](Trulic.Cli.ReportPolicy.md#/functions/Severity/verify/1/row/3), ["a failed example stays an error even if the build excludes the state", row 4](Trulic.Cli.ReportPolicy.md#/functions/Severity/verify/1/row/4) |

**Calls:** [Trulic.Verification.VerificationPolicy.CountsAsFailure](Trulic.Verification.VerificationPolicy.md#/declarations/function/436f756e747341734661696c757265)

**Verified behaviors:**

- **a failed example stays an error even if the build excludes the state** _[verified]_ — listed examples checked
  - <a id="/functions/Severity/verify/1/row/1"></a>`(VerificationState.Failed, example: true, rejected: false)` == "error" _[verified]_ — returned `"error"`
  - <a id="/functions/Severity/verify/1/row/2"></a>`(VerificationState.Unverified, example: true, rejected: false)` == "error" _[verified]_ — returned `"error"`
  - <a id="/functions/Severity/verify/1/row/3"></a>`(VerificationState.Failed, example: false, rejected: false)` == "warning" _[verified]_ — returned `"warning"`
  - <a id="/functions/Severity/verify/1/row/4"></a>`(VerificationState.Refused, example: true, rejected: false)` == "warning" _[verified]_ — returned `"warning"`
  - <a id="/functions/Severity/verify/1/row/5"></a>`(VerificationState.Refused, example: false, rejected: true)` == "error" _[verified]_ — returned `"error"`

**Evidence:** 8 outcomes · 8 by rows · CC 4

**Mutation:** 3 changes · 3 caught by examples

- `(example: Boolean, rejected: Boolean) -> (rejected: Boolean, example: Boolean)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Severity` ["a failed example stays an error even if the build excludes the state", row 4](Trulic.Cli.ReportPolicy.md#/functions/Severity/verify/1/row/4), `Trulic.Cli.ReportPolicy.Severity` ["a failed example stays an error even if the build excludes the state", row 5](Trulic.Cli.ReportPolicy.md#/functions/Severity/verify/1/row/5)
- `|| -> &&` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Severity` ["a failed example stays an error even if the build excludes the state", row 1](Trulic.Cli.ReportPolicy.md#/functions/Severity/verify/1/row/1), `Trulic.Cli.ReportPolicy.Severity` ["a failed example stays an error even if the build excludes the state", row 2](Trulic.Cli.ReportPolicy.md#/functions/Severity/verify/1/row/2), `Trulic.Cli.ReportPolicy.Severity` ["a failed example stays an error even if the build excludes the state", row 5](Trulic.Cli.ReportPolicy.md#/functions/Severity/verify/1/row/5)
- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Severity` ["a failed example stays an error even if the build excludes the state", row 3](Trulic.Cli.ReportPolicy.md#/functions/Severity/verify/1/row/3), `Trulic.Cli.ReportPolicy.Severity` ["a failed example stays an error even if the build excludes the state", row 4](Trulic.Cli.ReportPolicy.md#/functions/Severity/verify/1/row/4)

<a id="/declarations/function/526570656174"></a>

### `private pure Repeat`(hidden: `Boolean`, example: `Boolean`, located: `Boolean`, workspace: `Boolean`, moduleName: `Boolean`): [RepeatScope](Trulic.Cli.ReportPolicy.md#/declarations/enum/52657065617453636f7065)

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (hidden) {
        return RepeatScope.Hidden
    }
    if (!example) {
        return RepeatScope.Build
    }
    if (!located) {
        return RepeatScope.AllExamples
    }
    if (workspace) {
        return RepeatScope.WorkspaceLine
    }
    return moduleName ? RepeatScope.ProjectLine : RepeatScope.RuleLine
}
```

</details>

**Verified behaviors:**

- **do not suggest a narrower command than the location permits** _[verified]_ — listed examples checked
  - <a id="/functions/Repeat/verify/1/row/1"></a>`(hidden: true, example: false, located: false, workspace: false, moduleName: false)` == RepeatScope.Hidden _[verified]_ — returned a value
  - <a id="/functions/Repeat/verify/1/row/2"></a>`(hidden: false, example: false, located: false, workspace: false, moduleName: false)` == RepeatScope.Build _[verified]_ — returned a value
  - <a id="/functions/Repeat/verify/1/row/3"></a>`(hidden: false, example: true, located: false, workspace: true, moduleName: false)` == RepeatScope.AllExamples _[verified]_ — returned a value
  - <a id="/functions/Repeat/verify/1/row/4"></a>`(hidden: false, example: true, located: true, workspace: true, moduleName: true)` == RepeatScope.WorkspaceLine _[verified]_ — returned a value
  - <a id="/functions/Repeat/verify/1/row/5"></a>`(hidden: false, example: true, located: true, workspace: false, moduleName: true)` == RepeatScope.ProjectLine _[verified]_ — returned a value
  - <a id="/functions/Repeat/verify/1/row/6"></a>`(hidden: false, example: true, located: true, workspace: false, moduleName: false)` == RepeatScope.RuleLine _[verified]_ — returned a value

**Evidence:** 10 outcomes · 10 by rows · CC 6

**Mutation:** 17 changes · 17 caught by examples

- `(hidden: Boolean, example: Boolean) -> (example: Boolean, hidden: Boolean)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 1](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/1), `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 3](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/3), `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 4](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/4), `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 5](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/5), `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 6](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/6)
- `(example: Boolean, located: Boolean) -> (located: Boolean, example: Boolean)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 3](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/3)
- `(located: Boolean, workspace: Boolean) -> (workspace: Boolean, located: Boolean)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 3](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/3), `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 5](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/5), `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 6](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/6)
- `(workspace: Boolean, moduleName: Boolean) -> (moduleName: Boolean, workspace: Boolean)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 5](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/5)
- `if (hidden) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 1](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/1)
- `RepeatScope.Hidden -> RepeatScope.Build` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 1](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/1)
- `if (!example) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 2](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/2)
- `!example -> example` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 2](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/2), `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 3](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/3), `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 4](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/4), `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 5](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/5), `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 6](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/6)
- `RepeatScope.Build -> RepeatScope.AllExamples` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 2](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/2)
- `if (!located) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 3](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/3)
- `!located -> located` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 3](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/3), `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 4](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/4), `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 5](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/5), `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 6](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/6)
- `RepeatScope.AllExamples -> RepeatScope.WorkspaceLine` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 3](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/3)
- `if (workspace) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 4](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/4)
- `RepeatScope.WorkspaceLine -> RepeatScope.ProjectLine` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 4](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/4)
- `moduleName ? … -> !moduleName ? …` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 5](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/5), `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 6](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/6)
- `RepeatScope.ProjectLine -> RepeatScope.RuleLine` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 5](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/5)
- `RepeatScope.RuleLine -> RepeatScope.Hidden` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Repeat` ["do not suggest a narrower command than the location permits", row 6](Trulic.Cli.ReportPolicy.md#/functions/Repeat/verify/1/row/6)

<a id="/declarations/function/56657264696374"></a>

### `private pure Verdict`(exit: `Integer`, replay: `Option<String>`): `String`

**Rule:** conditional

exit is equal to 130 (`exit == 130`) — shown by ["replay can confirm a failure with exit zero", row 1](Trulic.Cli.ReportPolicy.md#/functions/Verdict/verify/1/row/1):

`"cancelled"`

exit is different from 130 — shown by ["replay can confirm a failure with exit zero", row 2](Trulic.Cli.ReportPolicy.md#/functions/Verdict/verify/1/row/2), ["replay can confirm a failure with exit zero", row 3](Trulic.Cli.ReportPolicy.md#/functions/Verdict/verify/1/row/3), ["replay can confirm a failure with exit zero", row 4](Trulic.Cli.ReportPolicy.md#/functions/Verdict/verify/1/row/4), ["replay can confirm a failure with exit zero", row 5](Trulic.Cli.ReportPolicy.md#/functions/Verdict/verify/1/row/5), ["replay can confirm a failure with exit zero", row 6](Trulic.Cli.ReportPolicy.md#/functions/Verdict/verify/1/row/6), ["replay can confirm a failure with exit zero", row 7](Trulic.Cli.ReportPolicy.md#/functions/Verdict/verify/1/row/7):

```trulic
match replay {
    Some(status) => status
    None => exit == 0 ? "passed" : "failed"
}
```

**Verified behaviors:**

- **replay can confirm a failure with exit zero** _[verified]_ — listed examples checked
  - <a id="/functions/Verdict/verify/1/row/1"></a>`(130, Some("stale"))` == "cancelled" _[verified]_ — returned `"cancelled"`
  - <a id="/functions/Verdict/verify/1/row/2"></a>`(129, None)` == "failed" — inferred: `None: Option<String>` _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/3"></a>`(131, None)` == "failed" — inferred: `None: Option<String>` _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/4"></a>`(0, Some("reproduced"))` == "reproduced" _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/5"></a>`(1, Some("stale"))` == "stale" _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/6"></a>`(0, None)` == "passed" — inferred: `None: Option<String>` _[verified]_ — returned a value
  - <a id="/functions/Verdict/verify/1/row/7"></a>`(1, None)` == "failed" — inferred: `None: Option<String>` _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 4

**Mutation:** 3 changes · 3 caught by examples

- `if (exit == 130) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Verdict` ["replay can confirm a failure with exit zero", row 1](Trulic.Cli.ReportPolicy.md#/functions/Verdict/verify/1/row/1)
- `== -> !=` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.Verdict` ["replay can confirm a failure with exit zero", row 1](Trulic.Cli.ReportPolicy.md#/functions/Verdict/verify/1/row/1), `Trulic.Cli.ReportPolicy.Verdict` ["replay can confirm a failure with exit zero", row 2](Trulic.Cli.ReportPolicy.md#/functions/Verdict/verify/1/row/2), `Trulic.Cli.ReportPolicy.Verdict` ["replay can confirm a failure with exit zero", row 3](Trulic.Cli.ReportPolicy.md#/functions/Verdict/verify/1/row/3), `Trulic.Cli.ReportPolicy.Verdict` ["replay can confirm a failure with exit zero", row 4](Trulic.Cli.ReportPolicy.md#/functions/Verdict/verify/1/row/4), `Trulic.Cli.ReportPolicy.Verdict` ["replay can confirm a failure with exit zero", row 5](Trulic.Cli.ReportPolicy.md#/functions/Verdict/verify/1/row/5), `Trulic.Cli.ReportPolicy.Verdict` ["replay can confirm a failure with exit zero", row 6](Trulic.Cli.ReportPolicy.md#/functions/Verdict/verify/1/row/6), `Trulic.Cli.ReportPolicy.Verdict` ["replay can confirm a failure with exit zero", row 7](Trulic.Cli.ReportPolicy.md#/functions/Verdict/verify/1/row/7)
- `== -> !=` (occurrence 2) caught by `Trulic.Cli.ReportPolicy.Verdict` ["replay can confirm a failure with exit zero", row 2](Trulic.Cli.ReportPolicy.md#/functions/Verdict/verify/1/row/2), `Trulic.Cli.ReportPolicy.Verdict` ["replay can confirm a failure with exit zero", row 3](Trulic.Cli.ReportPolicy.md#/functions/Verdict/verify/1/row/3), `Trulic.Cli.ReportPolicy.Verdict` ["replay can confirm a failure with exit zero", row 6](Trulic.Cli.ReportPolicy.md#/functions/Verdict/verify/1/row/6), `Trulic.Cli.ReportPolicy.Verdict` ["replay can confirm a failure with exit zero", row 7](Trulic.Cli.ReportPolicy.md#/functions/Verdict/verify/1/row/7)

<a id="/declarations/function/5265706c61794f66"></a>

### `private pure ReplayOf`(hidden: `Boolean`, saved: `Boolean`): [ReplayCase](Trulic.Cli.ReportPolicy.md#/declarations/enum/5265706c617943617365)

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| hidden is true (`hidden`) | `ReplayCase.Protected` | ["a protected case never gives a path", row 1](Trulic.Cli.ReportPolicy.md#/functions/ReplayOf/verify/1/row/1), ["a protected case never gives a path", row 2](Trulic.Cli.ReportPolicy.md#/functions/ReplayOf/verify/1/row/2) |
| hidden is false | `saved ? ReplayCase.Saved : ReplayCase.Missing` | ["a protected case never gives a path", row 3](Trulic.Cli.ReportPolicy.md#/functions/ReplayOf/verify/1/row/3), ["a protected case never gives a path", row 4](Trulic.Cli.ReportPolicy.md#/functions/ReplayOf/verify/1/row/4) |

**Verified behaviors:**

- **a protected case never gives a path** _[verified]_ — listed examples checked
  - <a id="/functions/ReplayOf/verify/1/row/1"></a>`(hidden: true, saved: true)` == ReplayCase.Protected _[verified]_ — returned a value
  - <a id="/functions/ReplayOf/verify/1/row/2"></a>`(hidden: true, saved: false)` == ReplayCase.Protected _[verified]_ — returned a value
  - <a id="/functions/ReplayOf/verify/1/row/3"></a>`(hidden: false, saved: true)` == ReplayCase.Saved _[verified]_ — returned a value
  - <a id="/functions/ReplayOf/verify/1/row/4"></a>`(hidden: false, saved: false)` == ReplayCase.Missing _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 6 changes · 6 caught by examples

- `(hidden: Boolean, saved: Boolean) -> (saved: Boolean, hidden: Boolean)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.ReplayOf` ["a protected case never gives a path", row 2](Trulic.Cli.ReportPolicy.md#/functions/ReplayOf/verify/1/row/2), `Trulic.Cli.ReportPolicy.ReplayOf` ["a protected case never gives a path", row 3](Trulic.Cli.ReportPolicy.md#/functions/ReplayOf/verify/1/row/3)
- `if (hidden) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.ReplayOf` ["a protected case never gives a path", row 1](Trulic.Cli.ReportPolicy.md#/functions/ReplayOf/verify/1/row/1), `Trulic.Cli.ReportPolicy.ReplayOf` ["a protected case never gives a path", row 2](Trulic.Cli.ReportPolicy.md#/functions/ReplayOf/verify/1/row/2)
- `ReplayCase.Protected -> ReplayCase.Missing` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.ReplayOf` ["a protected case never gives a path", row 1](Trulic.Cli.ReportPolicy.md#/functions/ReplayOf/verify/1/row/1), `Trulic.Cli.ReportPolicy.ReplayOf` ["a protected case never gives a path", row 2](Trulic.Cli.ReportPolicy.md#/functions/ReplayOf/verify/1/row/2)
- `saved ? … -> !saved ? …` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.ReplayOf` ["a protected case never gives a path", row 3](Trulic.Cli.ReportPolicy.md#/functions/ReplayOf/verify/1/row/3), `Trulic.Cli.ReportPolicy.ReplayOf` ["a protected case never gives a path", row 4](Trulic.Cli.ReportPolicy.md#/functions/ReplayOf/verify/1/row/4)
- `ReplayCase.Saved -> ReplayCase.Protected` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.ReplayOf` ["a protected case never gives a path", row 3](Trulic.Cli.ReportPolicy.md#/functions/ReplayOf/verify/1/row/3)
- `ReplayCase.Missing -> ReplayCase.Saved` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.ReplayOf` ["a protected case never gives a path", row 4](Trulic.Cli.ReportPolicy.md#/functions/ReplayOf/verify/1/row/4)

<a id="/declarations/function/446961676e6f73746963526570656174"></a>

### `private pure DiagnosticRepeat`(checking: `Boolean`, executed: `Boolean`): [DiagnosticScope](Trulic.Cli.ReportPolicy.md#/declarations/enum/446961676e6f7374696353636f7065)

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| checking is false (`!checking`) | `DiagnosticScope.Build` | ["a check without examples needs only source errors", row 1](Trulic.Cli.ReportPolicy.md#/functions/DiagnosticRepeat/verify/1/row/1), ["a check without examples needs only source errors", row 2](Trulic.Cli.ReportPolicy.md#/functions/DiagnosticRepeat/verify/1/row/2) |
| checking is true | `executed ? DiagnosticScope.Examples : DiagnosticScope.Source` | ["a check without examples needs only source errors", row 3](Trulic.Cli.ReportPolicy.md#/functions/DiagnosticRepeat/verify/1/row/3), ["a check without examples needs only source errors", row 4](Trulic.Cli.ReportPolicy.md#/functions/DiagnosticRepeat/verify/1/row/4) |

**Verified behaviors:**

- **a check without examples needs only source errors** _[verified]_ — listed examples checked
  - <a id="/functions/DiagnosticRepeat/verify/1/row/1"></a>`(checking: false, executed: false)` == DiagnosticScope.Build _[verified]_ — returned a value
  - <a id="/functions/DiagnosticRepeat/verify/1/row/2"></a>`(checking: false, executed: true)` == DiagnosticScope.Build _[verified]_ — returned a value
  - <a id="/functions/DiagnosticRepeat/verify/1/row/3"></a>`(checking: true, executed: false)` == DiagnosticScope.Source _[verified]_ — returned a value
  - <a id="/functions/DiagnosticRepeat/verify/1/row/4"></a>`(checking: true, executed: true)` == DiagnosticScope.Examples _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 7 changes · 7 caught by examples

- `(checking: Boolean, executed: Boolean) -> (executed: Boolean, checking: Boolean)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.DiagnosticRepeat` ["a check without examples needs only source errors", row 2](Trulic.Cli.ReportPolicy.md#/functions/DiagnosticRepeat/verify/1/row/2), `Trulic.Cli.ReportPolicy.DiagnosticRepeat` ["a check without examples needs only source errors", row 3](Trulic.Cli.ReportPolicy.md#/functions/DiagnosticRepeat/verify/1/row/3)
- `if (!checking) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.DiagnosticRepeat` ["a check without examples needs only source errors", row 1](Trulic.Cli.ReportPolicy.md#/functions/DiagnosticRepeat/verify/1/row/1), `Trulic.Cli.ReportPolicy.DiagnosticRepeat` ["a check without examples needs only source errors", row 2](Trulic.Cli.ReportPolicy.md#/functions/DiagnosticRepeat/verify/1/row/2)
- `!checking -> checking` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.DiagnosticRepeat` ["a check without examples needs only source errors", row 1](Trulic.Cli.ReportPolicy.md#/functions/DiagnosticRepeat/verify/1/row/1), `Trulic.Cli.ReportPolicy.DiagnosticRepeat` ["a check without examples needs only source errors", row 2](Trulic.Cli.ReportPolicy.md#/functions/DiagnosticRepeat/verify/1/row/2), `Trulic.Cli.ReportPolicy.DiagnosticRepeat` ["a check without examples needs only source errors", row 3](Trulic.Cli.ReportPolicy.md#/functions/DiagnosticRepeat/verify/1/row/3), `Trulic.Cli.ReportPolicy.DiagnosticRepeat` ["a check without examples needs only source errors", row 4](Trulic.Cli.ReportPolicy.md#/functions/DiagnosticRepeat/verify/1/row/4)
- `DiagnosticScope.Build -> DiagnosticScope.Examples` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.DiagnosticRepeat` ["a check without examples needs only source errors", row 1](Trulic.Cli.ReportPolicy.md#/functions/DiagnosticRepeat/verify/1/row/1), `Trulic.Cli.ReportPolicy.DiagnosticRepeat` ["a check without examples needs only source errors", row 2](Trulic.Cli.ReportPolicy.md#/functions/DiagnosticRepeat/verify/1/row/2)
- `executed ? … -> !executed ? …` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.DiagnosticRepeat` ["a check without examples needs only source errors", row 3](Trulic.Cli.ReportPolicy.md#/functions/DiagnosticRepeat/verify/1/row/3), `Trulic.Cli.ReportPolicy.DiagnosticRepeat` ["a check without examples needs only source errors", row 4](Trulic.Cli.ReportPolicy.md#/functions/DiagnosticRepeat/verify/1/row/4)
- `DiagnosticScope.Examples -> DiagnosticScope.Source` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.DiagnosticRepeat` ["a check without examples needs only source errors", row 4](Trulic.Cli.ReportPolicy.md#/functions/DiagnosticRepeat/verify/1/row/4)
- `DiagnosticScope.Source -> DiagnosticScope.Build` (occurrence 1) caught by `Trulic.Cli.ReportPolicy.DiagnosticRepeat` ["a check without examples needs only source errors", row 3](Trulic.Cli.ReportPolicy.md#/functions/DiagnosticRepeat/verify/1/row/3)

## Verification work

- `Trulic.Cli.ReportPolicy.Route` arguments · routine check · reached the input budget. Population 240 before admission. Distinct inputs 30 of 30, checked 30, excluded 0, lost 0. Evaluator calls 30. Evaluator only. Sources Example 13, Boundary 12, Draw 7. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.ReportPolicy.Repeat` arguments · routine check · reached the input budget. Population 32 before admission. Distinct inputs 30 of 30, checked 30, excluded 0, lost 0. Evaluator calls 30. Evaluator only. Sources Example 6, Boundary 6, Draw 26. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.ReportPolicy.Verdict` arguments · routine check · reached the input budget. Distinct inputs 30 of 30, checked 30, excluded 0, lost 0. Evaluator calls 30. Evaluator only. Sources Example 7, Boundary 18, Draw 11. Independent draws 3. Generator 5, seed 42.
- `Trulic.Cli.ReportPolicy.Problem` arguments · routine check · checked the full admitted domain. Population 5 before admission. Distinct inputs 5 of 5, checked 5, excluded 0, lost 0. Evaluator calls 5. Evaluator only. Sources Example 5, Trace 1, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.ReportPolicy.Example` arguments · routine check · checked the full admitted domain. Population 6 before admission. Distinct inputs 6 of 6, checked 6, excluded 0, lost 0. Evaluator calls 6. Evaluator only. Sources Example 4, Enumeration 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.ReportPolicy.Severity` arguments · routine check · checked the full admitted domain. Population 16 before admission. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 5, Enumeration 16, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.ReportPolicy.ReplayOf` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.ReportPolicy.DiagnosticRepeat` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 8, failures 0, unresolved 3.
- Inputs from the budget 125. Evaluator calls 125, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 69 outcomes · 69 by rows · CC 39

**Mutation:** 79 changes · 79 caught by examples

## Trust

No trust entries.

