# Module: Trulic.Verification.CheckPolicy

[Source file](../../src/Trulic.Verification/CheckPolicy.trulic)

_Project: `src/Trulic.Verification`_

## Rationale

> Pure decision rules for `trulic check`: option validation, snapshot trust
> and widening reasons, and exit-code calculation. The command calls these
> generated functions instead of duplicating the rules in C#.

## Scenarios

- option combinations · `ValidateCheckOptions` · verified
- the first reason to widen · `EvaluateTrust` · verified
- only coverage may differ · `Compatible` · verified
- trust widening · `MustWiden` · verified
- every widening reason · `WideningReason` · verified
- exit codes · `CheckExitCode` · verified
- every invalidation phrase · `InvalidationReasonText` · verified
- global invalidation reasons · `ClassifyGlobalInvalidation` · verified
- per-entry invalidation reasons · `ClassifyEntryInvalidation` · verified
- what changed · `GlobalDetail` · verified
- the example or its inputs · `EntryDetail` · verified
- limits on what the check can tell · `EntryDetail` · verified

**Evidence in this build** · source `1fbf63ef6660`

- **Build:** passed
- **Examples:** 126 passed ([ValidateCheckOptions](Trulic.Verification.CheckPolicy.md#/declarations/function/56616c6964617465436865636b4f7074696f6e73) 15, [EvaluateTrust](Trulic.Verification.CheckPolicy.md#/declarations/function/4576616c756174655472757374) 12, [Compatible](Trulic.Verification.CheckPolicy.md#/declarations/function/436f6d70617469626c65) 9, [MustWiden](Trulic.Verification.CheckPolicy.md#/declarations/function/4d757374576964656e) 9, [WideningReason](Trulic.Verification.CheckPolicy.md#/declarations/function/576964656e696e67526561736f6e) 9, [CheckExitCode](Trulic.Verification.CheckPolicy.md#/declarations/function/436865636b45786974436f6465) 8, [InvalidationReasonText](Trulic.Verification.CheckPolicy.md#/declarations/function/496e76616c69646174696f6e526561736f6e54657874) 8, [ClassifyGlobalInvalidation](Trulic.Verification.CheckPolicy.md#/declarations/function/436c617373696679476c6f62616c496e76616c69646174696f6e) 11, [ClassifyEntryInvalidation](Trulic.Verification.CheckPolicy.md#/declarations/function/436c617373696679456e747279496e76616c69646174696f6e) 14, [GlobalDetail](Trulic.Verification.CheckPolicy.md#/declarations/function/476c6f62616c44657461696c) 10, [EntryDetail](Trulic.Verification.CheckPolicy.md#/declarations/function/456e74727944657461696c) 21)
- **Claims about all inputs:** none
- **Outcomes:** 190 of 190 with passing evidence (190 by examples: [ValidateCheckOptions](Trulic.Verification.CheckPolicy.md#/declarations/function/56616c6964617465436865636b4f7074696f6e73) 38, [EvaluateTrust](Trulic.Verification.CheckPolicy.md#/declarations/function/4576616c756174655472757374) 26, [MustWiden](Trulic.Verification.CheckPolicy.md#/declarations/function/4d757374576964656e) 2, [WideningReason](Trulic.Verification.CheckPolicy.md#/declarations/function/576964656e696e67526561736f6e) 9, [CheckExitCode](Trulic.Verification.CheckPolicy.md#/declarations/function/436865636b45786974436f6465) 16, [InvalidationReasonText](Trulic.Verification.CheckPolicy.md#/declarations/function/496e76616c69646174696f6e526561736f6e54657874) 8, [ClassifyGlobalInvalidation](Trulic.Verification.CheckPolicy.md#/declarations/function/436c617373696679476c6f62616c496e76616c69646174696f6e) 8, [ClassifyEntryInvalidation](Trulic.Verification.CheckPolicy.md#/declarations/function/436c617373696679456e747279496e76616c69646174696f6e) 22, [GlobalDetail](Trulic.Verification.CheckPolicy.md#/declarations/function/476c6f62616c44657461696c) 9, [EntryDetail](Trulic.Verification.CheckPolicy.md#/declarations/function/456e74727944657461696c) 52)
- **Would we notice a change?** [154 changes](Trulic.Verification.CheckPolicy.md#/evidence) · 150 detected · 4 equivalent
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/56616c6964617465436865636b4f7074696f6e73"></a>

### `pure ValidateCheckOptions`(errorsOnly: `Boolean`, hasTargets: `Boolean`, hasBlankTarget: `Boolean`, includeCallers: `Boolean`, hasExample: `Boolean`, hasBlankExample: `Boolean`, hasLine: `Boolean`, validLine: `Boolean`, selectAll: `Boolean`, forceFresh: `Boolean`): [CheckOptionsIssue](Trulic.Verification.CheckPolicy.md#/declarations/union/436865636b4f7074696f6e734973737565)

Validate `trulic check` flag combinations before loading the project.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (hasBlankTarget) {
        return CheckOptionsIssue.BlankTarget
    }
    if (hasBlankExample) {
        return CheckOptionsIssue.BlankExample
    }
    if (hasLine && !validLine) {
        return CheckOptionsIssue.InvalidLine
    }
    if (errorsOnly && (hasTargets || includeCallers || hasExample || hasLine || selectAll || forceFresh)) {
        return CheckOptionsIssue.ErrorsOnlyWithExecutionOptions
    }
    if (includeCallers && !hasTargets) {
        return CheckOptionsIssue.CallersWithoutTarget
    }
    if (selectAll && hasTargets) {
        return CheckOptionsIssue.AllWithTargets
    }
    return CheckOptionsIssue.Valid
}
```

</details>

**Verified behaviors:**

- **option combinations** _[verified]_ — listed examples checked
  - <a id="/functions/ValidateCheckOptions/verify/1/row/1"></a>`(errorsOnly: false, hasTargets: false, hasBlankTarget: false, includeCallers: false, hasExample: false, hasBlankExample: false, hasLine: false, validLine: true, selectAll: false, forceFresh: false)` == CheckOptionsIssue.Valid _[verified]_ — returned a value
  - <a id="/functions/ValidateCheckOptions/verify/1/row/2"></a>`(errorsOnly: true, hasTargets: false, hasBlankTarget: false, includeCallers: false, hasExample: false, hasBlankExample: false, hasLine: false, validLine: true, selectAll: false, forceFresh: false)` == CheckOptionsIssue.Valid _[verified]_ — returned a value
  - <a id="/functions/ValidateCheckOptions/verify/1/row/3"></a>`(errorsOnly: false, hasTargets: true, hasBlankTarget: false, includeCallers: true, hasExample: true, hasBlankExample: false, hasLine: true, validLine: true, selectAll: false, forceFresh: true)` == CheckOptionsIssue.Valid _[verified]_ — returned a value
  - <a id="/functions/ValidateCheckOptions/verify/1/row/4"></a>`(errorsOnly: false, hasTargets: false, hasBlankTarget: false, includeCallers: false, hasExample: false, hasBlankExample: false, hasLine: false, validLine: true, selectAll: true, forceFresh: false)` == CheckOptionsIssue.Valid _[verified]_ — returned a value
  - <a id="/functions/ValidateCheckOptions/verify/1/row/5"></a>`(errorsOnly: false, hasTargets: true, hasBlankTarget: true, includeCallers: false, hasExample: false, hasBlankExample: false, hasLine: false, validLine: true, selectAll: false, forceFresh: false)` == CheckOptionsIssue.BlankTarget _[verified]_ — returned a value
  - <a id="/functions/ValidateCheckOptions/verify/1/row/6"></a>`(errorsOnly: false, hasTargets: false, hasBlankTarget: false, includeCallers: false, hasExample: true, hasBlankExample: true, hasLine: false, validLine: true, selectAll: false, forceFresh: false)` == CheckOptionsIssue.BlankExample _[verified]_ — returned a value
  - <a id="/functions/ValidateCheckOptions/verify/1/row/7"></a>`(errorsOnly: false, hasTargets: false, hasBlankTarget: false, includeCallers: false, hasExample: false, hasBlankExample: false, hasLine: true, validLine: false, selectAll: false, forceFresh: false)` == CheckOptionsIssue.InvalidLine _[verified]_ — returned a value
  - <a id="/functions/ValidateCheckOptions/verify/1/row/8"></a>`(errorsOnly: true, hasTargets: true, hasBlankTarget: false, includeCallers: false, hasExample: false, hasBlankExample: false, hasLine: false, validLine: true, selectAll: false, forceFresh: false)` == CheckOptionsIssue.ErrorsOnlyWithExecutionOptions _[verified]_ — returned a value
  - <a id="/functions/ValidateCheckOptions/verify/1/row/9"></a>`(errorsOnly: true, hasTargets: false, hasBlankTarget: false, includeCallers: true, hasExample: false, hasBlankExample: false, hasLine: false, validLine: true, selectAll: false, forceFresh: false)` == CheckOptionsIssue.ErrorsOnlyWithExecutionOptions _[verified]_ — returned a value
  - <a id="/functions/ValidateCheckOptions/verify/1/row/10"></a>`(errorsOnly: true, hasTargets: false, hasBlankTarget: false, includeCallers: false, hasExample: true, hasBlankExample: false, hasLine: false, validLine: true, selectAll: false, forceFresh: false)` == CheckOptionsIssue.ErrorsOnlyWithExecutionOptions _[verified]_ — returned a value
  - <a id="/functions/ValidateCheckOptions/verify/1/row/11"></a>`(errorsOnly: true, hasTargets: false, hasBlankTarget: false, includeCallers: false, hasExample: false, hasBlankExample: false, hasLine: true, validLine: true, selectAll: false, forceFresh: false)` == CheckOptionsIssue.ErrorsOnlyWithExecutionOptions _[verified]_ — returned a value
  - <a id="/functions/ValidateCheckOptions/verify/1/row/12"></a>`(errorsOnly: true, hasTargets: false, hasBlankTarget: false, includeCallers: false, hasExample: false, hasBlankExample: false, hasLine: false, validLine: true, selectAll: true, forceFresh: false)` == CheckOptionsIssue.ErrorsOnlyWithExecutionOptions _[verified]_ — returned a value
  - <a id="/functions/ValidateCheckOptions/verify/1/row/13"></a>`(errorsOnly: true, hasTargets: false, hasBlankTarget: false, includeCallers: false, hasExample: false, hasBlankExample: false, hasLine: false, validLine: true, selectAll: false, forceFresh: true)` == CheckOptionsIssue.ErrorsOnlyWithExecutionOptions _[verified]_ — returned a value
  - <a id="/functions/ValidateCheckOptions/verify/1/row/14"></a>`(errorsOnly: false, hasTargets: false, hasBlankTarget: false, includeCallers: true, hasExample: false, hasBlankExample: false, hasLine: false, validLine: true, selectAll: false, forceFresh: false)` == CheckOptionsIssue.CallersWithoutTarget _[verified]_ — returned a value
  - <a id="/functions/ValidateCheckOptions/verify/1/row/15"></a>`(errorsOnly: false, hasTargets: true, hasBlankTarget: false, includeCallers: false, hasExample: false, hasBlankExample: false, hasLine: false, validLine: true, selectAll: true, forceFresh: false)` == CheckOptionsIssue.AllWithTargets _[verified]_ — returned a value

**Evidence:** 38 outcomes · 38 by rows · CC 16

**Mutation:** 33 changes · 33 caught by examples

- `(errorsOnly: Boolean, hasTargets: Boolean) -> (hasTargets: Boolean, errorsOnly: Boolean)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 10](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/10), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 11](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/11), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 12](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/12), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 13](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/13), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 15](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/15), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 9](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/9)
- `(hasTargets: Boolean, hasBlankTarget: Boolean) -> (hasBlankTarget: Boolean, hasTargets: Boolean)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 15](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/15), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 8](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/8)
- `(hasBlankTarget: Boolean, includeCallers: Boolean) -> (includeCallers: Boolean, hasBlankTarget: Boolean)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 14](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/14), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 5](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/5), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 9](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/9)
- `(includeCallers: Boolean, hasExample: Boolean) -> (hasExample: Boolean, includeCallers: Boolean)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 14](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/14)
- `(hasExample: Boolean, hasBlankExample: Boolean) -> (hasBlankExample: Boolean, hasExample: Boolean)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 10](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/10), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3)
- `(hasBlankExample: Boolean, hasLine: Boolean) -> (hasLine: Boolean, hasBlankExample: Boolean)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 11](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/11), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 6](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/6), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 7](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/7)
- `(hasLine: Boolean, validLine: Boolean) -> (validLine: Boolean, hasLine: Boolean)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 1](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/1), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 10](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/10), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 12](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/12), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 13](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/13), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 14](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/14), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 15](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/15), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 2](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/2), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 4](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/4), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 7](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/7), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 8](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/8), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 9](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/9)
- `(validLine: Boolean, selectAll: Boolean) -> (selectAll: Boolean, validLine: Boolean)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 11](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/11), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 2](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/2), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3)
- `(selectAll: Boolean, forceFresh: Boolean) -> (forceFresh: Boolean, selectAll: Boolean)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 15](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/15), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3)
- `if (hasBlankTarget) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 5](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/5)
- `CheckOptionsIssue.BlankTarget -> CheckOptionsIssue.BlankExample` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 5](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/5)
- `if (hasBlankExample) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 6](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/6)
- `CheckOptionsIssue.BlankExample -> CheckOptionsIssue.Valid` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 6](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/6)
- `if (hasLine && !validLine) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 7](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/7)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 11](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/11), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3)
- `!validLine -> validLine` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 11](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/11), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 7](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/7)
- `CheckOptionsIssue.InvalidLine -> CheckOptionsIssue.BlankTarget` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 7](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/7)
- `if (errorsOnly && (hasTargets || includeCallers || hasExample || hasLine || selectAll || forceFresh)) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 10](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/10), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 11](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/11), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 12](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/12), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 13](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/13), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 8](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/8), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 9](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/9)
- `&& -> ||` (occurrence 2) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 14](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/14), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 15](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/15), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 2](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/2), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 4](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/4)
- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 10](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/10), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 11](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/11), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 12](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/12), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 13](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/13), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 8](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/8), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 9](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/9)
- `|| -> &&` (occurrence 2) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 10](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/10), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 11](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/11), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 12](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/12), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 8](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/8), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 9](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/9)
- `|| -> &&` (occurrence 3) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 10](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/10), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 11](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/11), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 8](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/8), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 9](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/9)
- `|| -> &&` (occurrence 4) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 10](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/10), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 8](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/8), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 9](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/9)
- `|| -> &&` (occurrence 5) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 8](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/8), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 9](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/9)
- `CheckOptionsIssue.ErrorsOnlyWithExecutionOptions -> CheckOptionsIssue.CallersWithoutTarget` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 10](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/10), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 11](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/11), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 12](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/12), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 13](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/13), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 8](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/8), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 9](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/9)
- `if (includeCallers && !hasTargets) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 14](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/14)
- `&& -> ||` (occurrence 3) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 1](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/1), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 2](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/2), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 4](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/4)
- `!hasTargets -> hasTargets` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 14](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/14), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3)
- `CheckOptionsIssue.CallersWithoutTarget -> CheckOptionsIssue.AllWithTargets` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 14](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/14)
- `if (selectAll && hasTargets) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 15](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/15)
- `&& -> ||` (occurrence 4) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 4](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/4)
- `CheckOptionsIssue.AllWithTargets -> CheckOptionsIssue.InvalidLine` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 15](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/15)
- `CheckOptionsIssue.Valid -> CheckOptionsIssue.ErrorsOnlyWithExecutionOptions` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 1](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/1), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 2](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/2), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3), `Trulic.Verification.CheckPolicy.ValidateCheckOptions` ["option combinations", row 4](Trulic.Verification.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/4)

<a id="/declarations/function/4576616c756174655472757374"></a>

### `pure EvaluateTrust`(inputs: [SnapshotInputs](Trulic.Verification.CheckPolicy.md#/declarations/shape/536e617073686f74496e70757473), requireComplete: `Boolean`, externChangedDuringRun: `Boolean`): [SnapshotTrust](Trulic.Verification.CheckPolicy.md#/declarations/enum/536e617073686f745472757374)

Check coverage last. A partial snapshot can supply individual results only when every other input agrees.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (externChangedDuringRun) {
        return SnapshotTrust.ExternImplChanged
    }
    if (inputs.Status == SnapshotLoadStatus.Missing) {
        return SnapshotTrust.Missing
    }
    if (inputs.Status != SnapshotLoadStatus.Ok) {
        return SnapshotTrust.Corrupt
    }
    if (!inputs.SameToolchain) {
        return SnapshotTrust.ToolchainChanged
    }
    if (!inputs.SameGlobalization) {
        return SnapshotTrust.GlobalizationChanged
    }
    if (!inputs.SameConfig) {
        return SnapshotTrust.ConfigChanged
    }
    if (!inputs.SameLibrary || !inputs.SameImplementations) {
        return SnapshotTrust.ExternImplChanged
    }
    if (inputs.UncertainStructure) {
        return SnapshotTrust.StructureUncertain
    }
    if (requireComplete && !inputs.Complete) {
        return SnapshotTrust.PartialCoverage
    }
    return SnapshotTrust.Trusted
}
```

</details>

**Reads constants:** [Trulic.Verification.CheckPolicy.Current](Trulic.Verification.CheckPolicy.md#/declarations/const/43757272656e74)

**Verified behaviors:**

- **the first reason to widen** _[verified]_ — listed examples checked
  - <a id="/functions/EvaluateTrust/verify/1/row/1"></a>`(Current, requireComplete: true, externChangedDuringRun: false)` == SnapshotTrust.Trusted — inferred: `Current: SnapshotInputs` _[verified]_ — returned a value
  - <a id="/functions/EvaluateTrust/verify/1/row/2"></a>`(Current with { Status: SnapshotLoadStatus.Missing }, requireComplete: true, externChangedDuringRun: true)` == SnapshotTrust.ExternImplChanged — inferred: `Current with { Status: SnapshotLoadStatus.Missing }: SnapshotInputs` _[verified]_ — returned a value
  - <a id="/functions/EvaluateTrust/verify/1/row/3"></a>`(Current with { Status: SnapshotLoadStatus.Missing, SameToolchain: false }, requireComplete: true, externChangedDuringRun: false)` == SnapshotTrust.Missing — inferred: `Current with { Status: SnapshotLoadStatus.Missing, SameToolchain: false }: SnapshotInputs` _[verified]_ — returned a value
  - <a id="/functions/EvaluateTrust/verify/1/row/4"></a>`(Current with { Status: SnapshotLoadStatus.Corrupt, SameToolchain: false }, requireComplete: true, externChangedDuringRun: false)` == SnapshotTrust.Corrupt — inferred: `Current with { Status: SnapshotLoadStatus.Corrupt, SameToolchain: false }: SnapshotInputs` _[verified]_ — returned a value
  - <a id="/functions/EvaluateTrust/verify/1/row/5"></a>`(Current with { SameToolchain: false, SameGlobalization: false }, requireComplete: true, externChangedDuringRun: false)` == SnapshotTrust.ToolchainChanged — inferred: `Current with { SameToolchain: false, SameGlobalization: false }: SnapshotInputs` _[verified]_ — returned a value
  - <a id="/functions/EvaluateTrust/verify/1/row/6"></a>`(Current with { SameGlobalization: false, SameConfig: false }, requireComplete: true, externChangedDuringRun: false)` == SnapshotTrust.GlobalizationChanged — inferred: `Current with { SameGlobalization: false, SameConfig: false }: SnapshotInputs` _[verified]_ — returned a value
  - <a id="/functions/EvaluateTrust/verify/1/row/7"></a>`(Current with { SameConfig: false, SameLibrary: false }, requireComplete: true, externChangedDuringRun: false)` == SnapshotTrust.ConfigChanged — inferred: `Current with { SameConfig: false, SameLibrary: false }: SnapshotInputs` _[verified]_ — returned a value
  - <a id="/functions/EvaluateTrust/verify/1/row/8"></a>`(Current with { SameLibrary: false }, requireComplete: true, externChangedDuringRun: false)` == SnapshotTrust.ExternImplChanged — inferred: `Current with { SameLibrary: false }: SnapshotInputs` _[verified]_ — returned a value
  - <a id="/functions/EvaluateTrust/verify/1/row/9"></a>`(Current with { SameImplementations: false, UncertainStructure: true }, requireComplete: true, externChangedDuringRun: false)` == SnapshotTrust.ExternImplChanged — inferred: `Current with { SameImplementations: false, UncertainStructure: true }: SnapshotInputs` _[verified]_ — returned a value
  - <a id="/functions/EvaluateTrust/verify/1/row/10"></a>`(Current with { UncertainStructure: true, Complete: false }, requireComplete: true, externChangedDuringRun: false)` == SnapshotTrust.StructureUncertain — inferred: `Current with { UncertainStructure: true, Complete: false }: SnapshotInputs` _[verified]_ — returned a value
  - <a id="/functions/EvaluateTrust/verify/1/row/11"></a>`(Current with { Complete: false }, requireComplete: true, externChangedDuringRun: false)` == SnapshotTrust.PartialCoverage — inferred: `Current with { Complete: false }: SnapshotInputs` _[verified]_ — returned a value
  - <a id="/functions/EvaluateTrust/verify/1/row/12"></a>`(Current with { Complete: false }, requireComplete: false, externChangedDuringRun: false)` == SnapshotTrust.Trusted — inferred: `Current with { Complete: false }: SnapshotInputs` _[verified]_ — returned a value

**Evidence:** 26 outcomes · 26 by rows · CC 12

**Mutation:** 32 changes · 32 caught by examples

- `(requireComplete: Boolean, externChangedDuringRun: Boolean) -> (externChangedDuringRun: Boolean, requireComplete: Boolean)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 1](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/1), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 10](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/10), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 11](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/11), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 3](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/3), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 4](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/4), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 5](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/5), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 6](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/6), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 7](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/7)
- `if (externChangedDuringRun) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 2](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/2)
- `SnapshotTrust.ExternImplChanged -> SnapshotTrust.StructureUncertain` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 2](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/2)
- `if (inputs.Status == SnapshotLoadStatus.Missing) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 3](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/3)
- `== -> !=` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 1](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/1), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 10](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/10), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 11](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/11), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 12](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/12), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 3](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/3), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 4](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/4), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 5](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/5), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 6](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/6), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 7](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/7), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 8](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/8), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 9](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/9)
- `SnapshotLoadStatus.Missing -> SnapshotLoadStatus.Ok` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 1](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/1), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 10](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/10), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 11](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/11), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 12](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/12), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 3](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/3), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 5](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/5), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 6](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/6), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 7](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/7), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 8](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/8), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 9](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/9)
- `SnapshotTrust.Missing -> SnapshotTrust.Corrupt` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 3](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/3)
- `if (inputs.Status != SnapshotLoadStatus.Ok) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 4](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/4)
- `!= -> ==` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 1](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/1), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 10](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/10), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 11](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/11), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 12](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/12), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 4](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/4), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 5](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/5), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 6](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/6), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 7](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/7), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 8](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/8), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 9](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/9)
- `SnapshotLoadStatus.Ok -> SnapshotLoadStatus.Corrupt` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 1](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/1), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 10](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/10), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 11](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/11), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 12](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/12), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 4](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/4), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 5](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/5), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 6](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/6), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 7](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/7), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 8](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/8), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 9](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/9)
- `SnapshotTrust.Corrupt -> SnapshotTrust.PartialCoverage` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 4](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/4)
- `if (!inputs.SameToolchain) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 5](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/5)
- `!inputs.SameToolchain -> inputs.SameToolchain` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 1](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/1), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 10](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/10), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 11](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/11), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 12](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/12), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 5](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/5), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 6](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/6), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 7](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/7), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 8](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/8), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 9](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/9)
- `SnapshotTrust.ToolchainChanged -> SnapshotTrust.GlobalizationChanged` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 5](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/5)
- `if (!inputs.SameGlobalization) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 6](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/6)
- `!inputs.SameGlobalization -> inputs.SameGlobalization` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 1](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/1), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 10](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/10), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 11](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/11), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 12](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/12), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 6](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/6), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 7](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/7), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 8](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/8), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 9](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/9)
- `SnapshotTrust.GlobalizationChanged -> SnapshotTrust.ConfigChanged` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 6](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/6)
- `if (!inputs.SameConfig) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 7](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/7)
- `!inputs.SameConfig -> inputs.SameConfig` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 1](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/1), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 10](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/10), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 11](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/11), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 12](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/12), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 7](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/7), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 8](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/8), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 9](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/9)
- `SnapshotTrust.ConfigChanged -> SnapshotTrust.ExternImplChanged` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 7](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/7)
- `if (!inputs.SameLibrary || !inputs.SameImplementations) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 8](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/8), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 9](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/9)
- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 8](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/8), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 9](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/9)
- `!inputs.SameLibrary -> inputs.SameLibrary` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 1](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/1), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 10](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/10), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 11](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/11), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 12](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/12), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 8](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/8)
- `!inputs.SameImplementations -> inputs.SameImplementations` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 1](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/1), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 10](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/10), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 11](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/11), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 12](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/12), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 9](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/9)
- `SnapshotTrust.ExternImplChanged -> SnapshotTrust.StructureUncertain` (occurrence 2) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 8](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/8), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 9](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/9)
- `if (inputs.UncertainStructure) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 10](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/10)
- `SnapshotTrust.StructureUncertain -> SnapshotTrust.Trusted` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 10](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/10)
- `if (requireComplete && !inputs.Complete) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 11](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/11)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 1](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/1), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 12](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/12)
- `!inputs.Complete -> inputs.Complete` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 1](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/1), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 11](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/11)
- `SnapshotTrust.PartialCoverage -> SnapshotTrust.ToolchainChanged` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 11](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/11)
- `SnapshotTrust.Trusted -> SnapshotTrust.Missing` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 1](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/1), `Trulic.Verification.CheckPolicy.EvaluateTrust` ["the first reason to widen", row 12](Trulic.Verification.CheckPolicy.md#/functions/EvaluateTrust/verify/1/row/12)

<a id="/declarations/function/436f6d70617469626c65"></a>

### `pure Compatible`(trust: [SnapshotTrust](Trulic.Verification.CheckPolicy.md#/declarations/enum/536e617073686f745472757374)): `Boolean`

Can the check read individual entries even if it must widen the selection?

**Rule:** `trust == SnapshotTrust.Trusted || trust == SnapshotTrust.PartialCoverage`

**Verified behaviors:**

- **only coverage may differ** _[verified]_ — listed examples checked
  - <a id="/functions/Compatible/verify/1/row/1"></a>`SnapshotTrust.Trusted` == true _[verified]_ — returned a value
  - <a id="/functions/Compatible/verify/1/row/2"></a>`SnapshotTrust.PartialCoverage` == true _[verified]_ — returned a value
  - <a id="/functions/Compatible/verify/1/row/3"></a>`SnapshotTrust.Missing` == false _[verified]_ — returned a value
  - <a id="/functions/Compatible/verify/1/row/4"></a>`SnapshotTrust.Corrupt` == false _[verified]_ — returned a value
  - <a id="/functions/Compatible/verify/1/row/5"></a>`SnapshotTrust.ToolchainChanged` == false _[verified]_ — returned a value
  - <a id="/functions/Compatible/verify/1/row/6"></a>`SnapshotTrust.GlobalizationChanged` == false _[verified]_ — returned a value
  - <a id="/functions/Compatible/verify/1/row/7"></a>`SnapshotTrust.ConfigChanged` == false _[verified]_ — returned a value
  - <a id="/functions/Compatible/verify/1/row/8"></a>`SnapshotTrust.ExternImplChanged` == false _[verified]_ — returned a value
  - <a id="/functions/Compatible/verify/1/row/9"></a>`SnapshotTrust.StructureUncertain` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 5 changes · 5 caught by examples

- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 1](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/1), `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 2](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/2)
- `== -> !=` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 1](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/1), `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 3](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/3), `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 4](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/4), `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 5](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/5), `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 6](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/6), `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 7](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/7), `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 8](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/8), `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 9](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/9)
- `SnapshotTrust.Trusted -> SnapshotTrust.Missing` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 1](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/1), `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 3](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/3)
- `== -> !=` (occurrence 2) caught by `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 2](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/2), `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 3](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/3), `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 4](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/4), `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 5](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/5), `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 6](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/6), `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 7](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/7), `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 8](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/8), `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 9](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/9)
- `SnapshotTrust.PartialCoverage -> SnapshotTrust.ToolchainChanged` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 2](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/2), `Trulic.Verification.CheckPolicy.Compatible` ["only coverage may differ", row 5](Trulic.Verification.CheckPolicy.md#/functions/Compatible/verify/1/row/5)

<a id="/declarations/function/4d757374576964656e"></a>

### `pure MustWiden`(trust: [SnapshotTrust](Trulic.Verification.CheckPolicy.md#/declarations/enum/536e617073686f745472757374)): `Boolean`

Whether uncertainty in the warm snapshot requires widening an affected run to all own examples.

**Rule:** cases of `trust`

| case | result | shown by |
|---|---|---|
| `Trusted` | `false` | ["trust widening", row 1](Trulic.Verification.CheckPolicy.md#/functions/MustWiden/verify/1/row/1) |
| `_` | `true` | ["trust widening", row 2](Trulic.Verification.CheckPolicy.md#/functions/MustWiden/verify/1/row/2), ["trust widening", row 3](Trulic.Verification.CheckPolicy.md#/functions/MustWiden/verify/1/row/3), ["trust widening", row 4](Trulic.Verification.CheckPolicy.md#/functions/MustWiden/verify/1/row/4), ["trust widening", row 5](Trulic.Verification.CheckPolicy.md#/functions/MustWiden/verify/1/row/5), ["trust widening", row 6](Trulic.Verification.CheckPolicy.md#/functions/MustWiden/verify/1/row/6), ["trust widening", row 7](Trulic.Verification.CheckPolicy.md#/functions/MustWiden/verify/1/row/7), ["trust widening", row 8](Trulic.Verification.CheckPolicy.md#/functions/MustWiden/verify/1/row/8), ["trust widening", row 9](Trulic.Verification.CheckPolicy.md#/functions/MustWiden/verify/1/row/9) |

**Verified behaviors:**

- **trust widening** _[verified]_ — listed examples checked
  - <a id="/functions/MustWiden/verify/1/row/1"></a>`SnapshotTrust.Trusted` == false _[verified]_ — returned `false`
  - <a id="/functions/MustWiden/verify/1/row/2"></a>`SnapshotTrust.Missing` == true _[verified]_ — returned `true`
  - <a id="/functions/MustWiden/verify/1/row/3"></a>`SnapshotTrust.Corrupt` == true _[verified]_ — returned `true`
  - <a id="/functions/MustWiden/verify/1/row/4"></a>`SnapshotTrust.PartialCoverage` == true _[verified]_ — returned `true`
  - <a id="/functions/MustWiden/verify/1/row/5"></a>`SnapshotTrust.ToolchainChanged` == true _[verified]_ — returned `true`
  - <a id="/functions/MustWiden/verify/1/row/6"></a>`SnapshotTrust.GlobalizationChanged` == true _[verified]_ — returned `true`
  - <a id="/functions/MustWiden/verify/1/row/7"></a>`SnapshotTrust.ConfigChanged` == true _[verified]_ — returned `true`
  - <a id="/functions/MustWiden/verify/1/row/8"></a>`SnapshotTrust.ExternImplChanged` == true _[verified]_ — returned `true`
  - <a id="/functions/MustWiden/verify/1/row/9"></a>`SnapshotTrust.StructureUncertain` == true _[verified]_ — returned `true`

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 changes · 2 caught by examples

- `false -> true` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.MustWiden` ["trust widening", row 1](Trulic.Verification.CheckPolicy.md#/functions/MustWiden/verify/1/row/1)
- `true -> false` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.MustWiden` ["trust widening", row 2](Trulic.Verification.CheckPolicy.md#/functions/MustWiden/verify/1/row/2), `Trulic.Verification.CheckPolicy.MustWiden` ["trust widening", row 3](Trulic.Verification.CheckPolicy.md#/functions/MustWiden/verify/1/row/3), `Trulic.Verification.CheckPolicy.MustWiden` ["trust widening", row 4](Trulic.Verification.CheckPolicy.md#/functions/MustWiden/verify/1/row/4), `Trulic.Verification.CheckPolicy.MustWiden` ["trust widening", row 5](Trulic.Verification.CheckPolicy.md#/functions/MustWiden/verify/1/row/5), `Trulic.Verification.CheckPolicy.MustWiden` ["trust widening", row 6](Trulic.Verification.CheckPolicy.md#/functions/MustWiden/verify/1/row/6), `Trulic.Verification.CheckPolicy.MustWiden` ["trust widening", row 7](Trulic.Verification.CheckPolicy.md#/functions/MustWiden/verify/1/row/7), `Trulic.Verification.CheckPolicy.MustWiden` ["trust widening", row 8](Trulic.Verification.CheckPolicy.md#/functions/MustWiden/verify/1/row/8), `Trulic.Verification.CheckPolicy.MustWiden` ["trust widening", row 9](Trulic.Verification.CheckPolicy.md#/functions/MustWiden/verify/1/row/9)

<a id="/declarations/function/576964656e696e67526561736f6e"></a>

### `pure WideningReason`(trust: [SnapshotTrust](Trulic.Verification.CheckPolicy.md#/declarations/enum/536e617073686f745472757374)): `String`

Concise explanation of why an affected check widened to all own examples.

**Rule:** cases of `trust`

| case | result | shown by |
|---|---|---|
| `Trusted` | `""` | ["every widening reason", row 1](Trulic.Verification.CheckPolicy.md#/functions/WideningReason/verify/1/row/1) |
| `Missing` | `"no prior check snapshot (cold run)"` | ["every widening reason", row 2](Trulic.Verification.CheckPolicy.md#/functions/WideningReason/verify/1/row/2) |
| `Corrupt` | `"prior check snapshot could not be read"` | ["every widening reason", row 3](Trulic.Verification.CheckPolicy.md#/functions/WideningReason/verify/1/row/3) |
| `PartialCoverage` | `"prior snapshot only covered a partial selection"` | ["every widening reason", row 4](Trulic.Verification.CheckPolicy.md#/functions/WideningReason/verify/1/row/4) |
| `ToolchainChanged` | `"toolchain version changed since last snapshot"` | ["every widening reason", row 5](Trulic.Verification.CheckPolicy.md#/functions/WideningReason/verify/1/row/5) |
| `GlobalizationChanged` | `"runtime globalization changed since last snapshot"` | ["every widening reason", row 6](Trulic.Verification.CheckPolicy.md#/functions/WideningReason/verify/1/row/6) |
| `ConfigChanged` | `"project configuration changed since last snapshot"` | ["every widening reason", row 7](Trulic.Verification.CheckPolicy.md#/functions/WideningReason/verify/1/row/7) |
| `ExternImplChanged` | `"host extern implementation changed since last snapshot"` | ["every widening reason", row 8](Trulic.Verification.CheckPolicy.md#/functions/WideningReason/verify/1/row/8) |
| `StructureUncertain` | `"module or declaration structure is uncertain"` | ["every widening reason", row 9](Trulic.Verification.CheckPolicy.md#/functions/WideningReason/verify/1/row/9) |

**Verified behaviors:**

- **every widening reason** _[verified]_ — listed examples checked
  - <a id="/functions/WideningReason/verify/1/row/1"></a>`SnapshotTrust.Trusted` == "" _[verified]_ — returned `""`
  - <a id="/functions/WideningReason/verify/1/row/2"></a>`SnapshotTrust.Missing` == "no prior check snapshot (cold run)" _[verified]_ — returned `"no prior check snapshot (cold run)"`
  - <a id="/functions/WideningReason/verify/1/row/3"></a>`SnapshotTrust.Corrupt` == "prior check snapshot could not be read" _[verified]_ — returned `"prior check snapshot could not be read"`
  - <a id="/functions/WideningReason/verify/1/row/4"></a>`SnapshotTrust.PartialCoverage` == "prior snapshot only covered a partial selection" _[verified]_ — returned `"prior snapshot only covered a partial selection"`
  - <a id="/functions/WideningReason/verify/1/row/5"></a>`SnapshotTrust.ToolchainChanged` == "toolchain version changed since last snapshot" _[verified]_ — returned `"toolchain version changed since last snapshot"`
  - <a id="/functions/WideningReason/verify/1/row/6"></a>`SnapshotTrust.GlobalizationChanged` == "runtime globalization changed since last snapshot" _[verified]_ — returned `"runtime globalization changed since last snapshot"`
  - <a id="/functions/WideningReason/verify/1/row/7"></a>`SnapshotTrust.ConfigChanged` == "project configuration changed since last snapshot" _[verified]_ — returned `"project configuration changed since last snapshot"`
  - <a id="/functions/WideningReason/verify/1/row/8"></a>`SnapshotTrust.ExternImplChanged` == "host extern implementation changed since last snapshot" _[verified]_ — returned `"host extern implementation changed since last snapshot"`
  - <a id="/functions/WideningReason/verify/1/row/9"></a>`SnapshotTrust.StructureUncertain` == "module or declaration structure is uncertain" _[verified]_ — returned `"module or declaration structure is uncertain"`

**Evidence:** 9 outcomes · 9 by rows · CC 9

**Mutation:** No changes tested

<a id="/declarations/function/436865636b45786974436f6465"></a>

### `pure CheckExitCode`(hasSourceErrors: `Boolean`, hasSelectionError: `Boolean`, failed: `Integer`, unverified: `Integer`, refused: `Integer`, failOnRefused: `Boolean`): `Integer`

Exit code for `trulic check` given source errors, selection errors, and verification state counts.
Failed and unverified concrete examples always fail the check (ADR-0067); only refused rows follow verify.failOn.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (hasSourceErrors || hasSelectionError || failed > 0 || unverified > 0) {
        return 1
    }
    if (refused > 0 && failOnRefused) {
        return 1
    }
    return 0
}
```

</details>

**Verified behaviors:**

- **exit codes** _[verified]_ — listed examples checked
  - <a id="/functions/CheckExitCode/verify/1/row/1"></a>`(hasSourceErrors: false, hasSelectionError: false, failed: 0, unverified: 0, refused: 0, failOnRefused: false)` == 0 _[verified]_ — returned a value
  - <a id="/functions/CheckExitCode/verify/1/row/2"></a>`(hasSourceErrors: false, hasSelectionError: false, failed: 0, unverified: 0, refused: 0, failOnRefused: true)` == 0 _[verified]_ — returned a value
  - <a id="/functions/CheckExitCode/verify/1/row/3"></a>`(hasSourceErrors: true, hasSelectionError: false, failed: 0, unverified: 0, refused: 0, failOnRefused: false)` == 1 _[verified]_ — returned a value
  - <a id="/functions/CheckExitCode/verify/1/row/4"></a>`(hasSourceErrors: false, hasSelectionError: true, failed: 0, unverified: 0, refused: 0, failOnRefused: false)` == 1 _[verified]_ — returned a value
  - <a id="/functions/CheckExitCode/verify/1/row/5"></a>`(hasSourceErrors: false, hasSelectionError: false, failed: 1, unverified: 0, refused: 0, failOnRefused: false)` == 1 _[verified]_ — returned a value
  - <a id="/functions/CheckExitCode/verify/1/row/6"></a>`(hasSourceErrors: false, hasSelectionError: false, failed: 0, unverified: 1, refused: 0, failOnRefused: false)` == 1 _[verified]_ — returned a value
  - <a id="/functions/CheckExitCode/verify/1/row/7"></a>`(hasSourceErrors: false, hasSelectionError: false, failed: 0, unverified: 0, refused: 1, failOnRefused: true)` == 1 _[verified]_ — returned a value
  - <a id="/functions/CheckExitCode/verify/1/row/8"></a>`(hasSourceErrors: false, hasSelectionError: false, failed: 0, unverified: 0, refused: 1, failOnRefused: false)` == 0 _[verified]_ — returned a value

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/436865636b45786974436f6465/questions/073DE9B63F4B7AD7B2DF84675DEF0F811B106B7E4B0A11B11C09EE962CE849AC"></a>**Should CheckExitCode return a value when failed is -1?**
  `CheckExitCode(false, false, -1, 1, 0, false)` returned `1`. Based on ["exit codes", row 6](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/6).
- <a id="/declarations/function/436865636b45786974436f6465/questions/D2BC798155542332649462D4ED96BED312E6AF04F597A6473817F3484A6F9298"></a>**What should CheckExitCode do when failed is 1?**
  `CheckExitCode(false, false, 1, 1, 0, false)` returned `1`. Based on ["exit codes", row 6](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/6).
- <a id="/declarations/function/436865636b45786974436f6465/questions/2F117D27DA717F1F9AEF681BB45AE771EE1505BA8E97E415B4610E634458D94D"></a>**Should CheckExitCode return a value when failed is -1?**
  `CheckExitCode(false, false, -1, 0, 1, false)` returned `0`. Based on ["exit codes", row 8](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/8).
- <a id="/declarations/function/436865636b45786974436f6465/questions/22440A6F51159728245FCA0D1FB30B55B81976EF9360B42BC2930028B84F52E0"></a>**What should CheckExitCode do when failed is 1?**
  `CheckExitCode(false, false, 1, 0, 1, false)` returned `1`. Based on ["exit codes", row 8](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/8).

**Discovered limits**

Trulic found these limits in the current code. The author does not require them.

- Every result is at most 1.
- Every result is at least 0.

_Proven for every input that the rule accepts, and checked by running 200 inputs. This does not show that any input reaches 1 or 0._

**Evidence:** 16 outcomes · 16 by rows · CC 7

**Mutation:** 12 changes · 10 caught by examples · 2 proved equivalent

- `(unverified: Integer, refused: Integer) -> (refused: Integer, unverified: Integer)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 6](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/6), `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 8](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/8)
- `if (hasSourceErrors || hasSelectionError || failed > 0 || unverified > 0) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 3](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/3), `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 4](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/4), `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 5](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/5), `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 6](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/6)
- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 3](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/3), `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 4](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/4), `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 5](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/5), `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 6](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/6)
- `|| -> &&` (occurrence 2) caught by `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 3](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/3), `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 4](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/4), `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 5](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/5)
- `|| -> &&` (occurrence 3) caught by `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 3](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/3), `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 4](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/4)
- `> -> >=` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 1](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/1), `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 2](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/2), `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 8](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/8)
- `> -> >=` (occurrence 2) caught by `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 1](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/1), `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 2](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/2), `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 8](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/8)
- `if (refused > 0 && failOnRefused) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 7](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/7)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 2](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/2), `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 8](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/8)
- `> -> >=` (occurrence 3) caught by `Trulic.Verification.CheckPolicy.CheckExitCode` ["exit codes", row 2](Trulic.Verification.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/2)

<a id="/declarations/function/496e76616c69646174696f6e526561736f6e54657874"></a>

### `pure InvalidationReasonText`(kind: [CheckInvalidationKind](Trulic.Verification.CheckPolicy.md#/declarations/enum/436865636b496e76616c69646174696f6e4b696e64)): `String`

Canonical author-facing phrase for a per-example reuse or invalidation reason.

**Rule:** cases of `kind`

| case | result | shown by |
|---|---|---|
| `Reused` | `"reused"` | ["every invalidation phrase", row 1](Trulic.Verification.CheckPolicy.md#/functions/InvalidationReasonText/verify/1/row/1) |
| `ChangedLogicHash` | `"changed Logic Hash"` | ["every invalidation phrase", row 2](Trulic.Verification.CheckPolicy.md#/functions/InvalidationReasonText/verify/1/row/2) |
| `EditedExample` | `"edited example"` | ["every invalidation phrase", row 3](Trulic.Verification.CheckPolicy.md#/functions/InvalidationReasonText/verify/1/row/3) |
| `ChangedSettings` | `"changed settings"` | ["every invalidation phrase", row 4](Trulic.Verification.CheckPolicy.md#/functions/InvalidationReasonText/verify/1/row/4) |
| `NewToolchain` | `"new toolchain"` | ["every invalidation phrase", row 5](Trulic.Verification.CheckPolicy.md#/functions/InvalidationReasonText/verify/1/row/5) |
| `MissingResult` | `"missing result"` | ["every invalidation phrase", row 6](Trulic.Verification.CheckPolicy.md#/functions/InvalidationReasonText/verify/1/row/6) |
| `ForcedFresh` | `"forced fresh"` | ["every invalidation phrase", row 7](Trulic.Verification.CheckPolicy.md#/functions/InvalidationReasonText/verify/1/row/7) |
| `Unknown` | `"unknown reason"` | ["every invalidation phrase", row 8](Trulic.Verification.CheckPolicy.md#/functions/InvalidationReasonText/verify/1/row/8) |

**Verified behaviors:**

- **every invalidation phrase** _[verified]_ — listed examples checked
  - <a id="/functions/InvalidationReasonText/verify/1/row/1"></a>`CheckInvalidationKind.Reused` == "reused" _[verified]_ — returned `"reused"`
  - <a id="/functions/InvalidationReasonText/verify/1/row/2"></a>`CheckInvalidationKind.ChangedLogicHash` == "changed Logic Hash" _[verified]_ — returned `"changed Logic Hash"`
  - <a id="/functions/InvalidationReasonText/verify/1/row/3"></a>`CheckInvalidationKind.EditedExample` == "edited example" _[verified]_ — returned `"edited example"`
  - <a id="/functions/InvalidationReasonText/verify/1/row/4"></a>`CheckInvalidationKind.ChangedSettings` == "changed settings" _[verified]_ — returned `"changed settings"`
  - <a id="/functions/InvalidationReasonText/verify/1/row/5"></a>`CheckInvalidationKind.NewToolchain` == "new toolchain" _[verified]_ — returned `"new toolchain"`
  - <a id="/functions/InvalidationReasonText/verify/1/row/6"></a>`CheckInvalidationKind.MissingResult` == "missing result" _[verified]_ — returned `"missing result"`
  - <a id="/functions/InvalidationReasonText/verify/1/row/7"></a>`CheckInvalidationKind.ForcedFresh` == "forced fresh" _[verified]_ — returned `"forced fresh"`
  - <a id="/functions/InvalidationReasonText/verify/1/row/8"></a>`CheckInvalidationKind.Unknown` == "unknown reason" _[verified]_ — returned `"unknown reason"`

**Evidence:** 8 outcomes · 8 by rows · CC 8

**Mutation:** No changes tested

<a id="/declarations/function/436c617373696679476c6f62616c496e76616c69646174696f6e"></a>

### `pure ClassifyGlobalInvalidation`(trust: [SnapshotTrust](Trulic.Verification.CheckPolicy.md#/declarations/enum/536e617073686f745472757374), forceFresh: `Boolean`): [CheckInvalidationKind](Trulic.Verification.CheckPolicy.md#/declarations/enum/436865636b496e76616c69646174696f6e4b696e64)

Classifies why an example recomputed when a run cannot reuse the prior session snapshot as a whole.

**Rule:** conditional

forceFresh is true (`forceFresh`) — shown by ["global invalidation reasons", row 1](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/1), ["global invalidation reasons", row 2](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/2):

`CheckInvalidationKind.ForcedFresh`

forceFresh is false — shown by ["global invalidation reasons", row 10](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/10), ["global invalidation reasons", row 11](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/11), ["global invalidation reasons", row 3](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/3), ["global invalidation reasons", row 4](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/4), ["global invalidation reasons", row 5](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/5), ["global invalidation reasons", row 6](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/6), ["global invalidation reasons", row 7](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/7), ["global invalidation reasons", row 8](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/8), ["global invalidation reasons", row 9](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/9):

```trulic
match trust {
    ToolchainChanged => CheckInvalidationKind.NewToolchain
    ConfigChanged => CheckInvalidationKind.ChangedSettings
    GlobalizationChanged => CheckInvalidationKind.ChangedSettings
    ExternImplChanged => CheckInvalidationKind.ChangedSettings
    Missing => CheckInvalidationKind.MissingResult
    _ => CheckInvalidationKind.Unknown
}
```

**Verified behaviors:**

- **global invalidation reasons** _[verified]_ — listed examples checked
  - <a id="/functions/ClassifyGlobalInvalidation/verify/1/row/1"></a>`(trust: SnapshotTrust.Trusted, forceFresh: true)` == CheckInvalidationKind.ForcedFresh _[verified]_ — returned a value
  - <a id="/functions/ClassifyGlobalInvalidation/verify/1/row/2"></a>`(trust: SnapshotTrust.Missing, forceFresh: true)` == CheckInvalidationKind.ForcedFresh _[verified]_ — returned a value
  - <a id="/functions/ClassifyGlobalInvalidation/verify/1/row/3"></a>`(trust: SnapshotTrust.ToolchainChanged, forceFresh: false)` == CheckInvalidationKind.NewToolchain _[verified]_ — returned a value
  - <a id="/functions/ClassifyGlobalInvalidation/verify/1/row/4"></a>`(trust: SnapshotTrust.ConfigChanged, forceFresh: false)` == CheckInvalidationKind.ChangedSettings _[verified]_ — returned a value
  - <a id="/functions/ClassifyGlobalInvalidation/verify/1/row/5"></a>`(trust: SnapshotTrust.GlobalizationChanged, forceFresh: false)` == CheckInvalidationKind.ChangedSettings _[verified]_ — returned a value
  - <a id="/functions/ClassifyGlobalInvalidation/verify/1/row/6"></a>`(trust: SnapshotTrust.ExternImplChanged, forceFresh: false)` == CheckInvalidationKind.ChangedSettings _[verified]_ — returned a value
  - <a id="/functions/ClassifyGlobalInvalidation/verify/1/row/7"></a>`(trust: SnapshotTrust.Missing, forceFresh: false)` == CheckInvalidationKind.MissingResult _[verified]_ — returned a value
  - <a id="/functions/ClassifyGlobalInvalidation/verify/1/row/8"></a>`(trust: SnapshotTrust.Corrupt, forceFresh: false)` == CheckInvalidationKind.Unknown _[verified]_ — returned a value
  - <a id="/functions/ClassifyGlobalInvalidation/verify/1/row/9"></a>`(trust: SnapshotTrust.PartialCoverage, forceFresh: false)` == CheckInvalidationKind.Unknown _[verified]_ — returned a value
  - <a id="/functions/ClassifyGlobalInvalidation/verify/1/row/10"></a>`(trust: SnapshotTrust.StructureUncertain, forceFresh: false)` == CheckInvalidationKind.Unknown _[verified]_ — returned a value
  - <a id="/functions/ClassifyGlobalInvalidation/verify/1/row/11"></a>`(trust: SnapshotTrust.Trusted, forceFresh: false)` == CheckInvalidationKind.Unknown _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 7

**Mutation:** 8 changes · 8 caught by examples

- `if (forceFresh) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 1](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/1), `Trulic.Verification.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 2](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/2)
- `CheckInvalidationKind.ForcedFresh -> CheckInvalidationKind.Unknown` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 1](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/1), `Trulic.Verification.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 2](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/2)
- `CheckInvalidationKind.NewToolchain -> CheckInvalidationKind.MissingResult` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 3](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/3)
- `CheckInvalidationKind.ChangedSettings -> CheckInvalidationKind.NewToolchain` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 4](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/4)
- `CheckInvalidationKind.ChangedSettings -> CheckInvalidationKind.NewToolchain` (occurrence 2) caught by `Trulic.Verification.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 5](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/5)
- `CheckInvalidationKind.ChangedSettings -> CheckInvalidationKind.NewToolchain` (occurrence 3) caught by `Trulic.Verification.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 6](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/6)
- `CheckInvalidationKind.MissingResult -> CheckInvalidationKind.ForcedFresh` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 7](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/7)
- `CheckInvalidationKind.Unknown -> CheckInvalidationKind.Reused` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 10](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/10), `Trulic.Verification.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 11](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/11), `Trulic.Verification.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 8](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/8), `Trulic.Verification.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 9](Trulic.Verification.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/9)

<a id="/declarations/function/436c617373696679456e747279496e76616c69646174696f6e"></a>

### `pure ClassifyEntryInvalidation`(hasPriorEntry: `Boolean`, hasPriorTargetHash: `Boolean`, targetHashChanged: `Boolean`, dependencyLogicHashChanged: `Boolean`, rowOwnHashChanged: `Boolean`, referencedExampleChanged: `Boolean`, blockRenamed: `Boolean`, priorDetailMissing: `Boolean`): [CheckInvalidationKind](Trulic.Verification.CheckPolicy.md#/declarations/enum/436865636b496e76616c69646174696f6e4b696e64)

Classifies why a single example recomputed when comparing against a prior session snapshot.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (!hasPriorEntry) {
        return CheckInvalidationKind.MissingResult
    }
    if (hasPriorTargetHash && targetHashChanged || dependencyLogicHashChanged) {
        return CheckInvalidationKind.ChangedLogicHash
    }
    if (rowOwnHashChanged || referencedExampleChanged || blockRenamed) {
        return CheckInvalidationKind.EditedExample
    }
    if (!hasPriorTargetHash) {
        return CheckInvalidationKind.Unknown
    }
    if (priorDetailMissing) {
        return CheckInvalidationKind.MissingResult
    }
    return CheckInvalidationKind.Unknown
}
```

</details>

**Verified behaviors:**

- **per-entry invalidation reasons** _[verified]_ — listed examples checked
  - <a id="/functions/ClassifyEntryInvalidation/verify/1/row/1"></a>`(hasPriorEntry: false, hasPriorTargetHash: true, targetHashChanged: false, dependencyLogicHashChanged: false, rowOwnHashChanged: false, referencedExampleChanged: false, blockRenamed: false, priorDetailMissing: false)` == CheckInvalidationKind.MissingResult _[verified]_ — returned a value
  - <a id="/functions/ClassifyEntryInvalidation/verify/1/row/2"></a>`(hasPriorEntry: true, hasPriorTargetHash: false, targetHashChanged: false, dependencyLogicHashChanged: false, rowOwnHashChanged: false, referencedExampleChanged: false, blockRenamed: false, priorDetailMissing: false)` == CheckInvalidationKind.Unknown _[verified]_ — returned a value
  - <a id="/functions/ClassifyEntryInvalidation/verify/1/row/3"></a>`(hasPriorEntry: true, hasPriorTargetHash: false, targetHashChanged: true, dependencyLogicHashChanged: false, rowOwnHashChanged: false, referencedExampleChanged: false, blockRenamed: false, priorDetailMissing: false)` == CheckInvalidationKind.Unknown _[verified]_ — returned a value
  - <a id="/functions/ClassifyEntryInvalidation/verify/1/row/4"></a>`(hasPriorEntry: true, hasPriorTargetHash: false, targetHashChanged: false, dependencyLogicHashChanged: true, rowOwnHashChanged: false, referencedExampleChanged: false, blockRenamed: false, priorDetailMissing: false)` == CheckInvalidationKind.ChangedLogicHash _[verified]_ — returned a value
  - <a id="/functions/ClassifyEntryInvalidation/verify/1/row/5"></a>`(hasPriorEntry: true, hasPriorTargetHash: false, targetHashChanged: false, dependencyLogicHashChanged: false, rowOwnHashChanged: true, referencedExampleChanged: false, blockRenamed: false, priorDetailMissing: false)` == CheckInvalidationKind.EditedExample _[verified]_ — returned a value
  - <a id="/functions/ClassifyEntryInvalidation/verify/1/row/6"></a>`(hasPriorEntry: true, hasPriorTargetHash: false, targetHashChanged: false, dependencyLogicHashChanged: false, rowOwnHashChanged: false, referencedExampleChanged: false, blockRenamed: false, priorDetailMissing: true)` == CheckInvalidationKind.Unknown _[verified]_ — returned a value
  - <a id="/functions/ClassifyEntryInvalidation/verify/1/row/7"></a>`(hasPriorEntry: true, hasPriorTargetHash: true, targetHashChanged: true, dependencyLogicHashChanged: false, rowOwnHashChanged: false, referencedExampleChanged: false, blockRenamed: false, priorDetailMissing: false)` == CheckInvalidationKind.ChangedLogicHash _[verified]_ — returned a value
  - <a id="/functions/ClassifyEntryInvalidation/verify/1/row/8"></a>`(hasPriorEntry: true, hasPriorTargetHash: true, targetHashChanged: true, dependencyLogicHashChanged: false, rowOwnHashChanged: true, referencedExampleChanged: false, blockRenamed: false, priorDetailMissing: false)` == CheckInvalidationKind.ChangedLogicHash _[verified]_ — returned a value
  - <a id="/functions/ClassifyEntryInvalidation/verify/1/row/9"></a>`(hasPriorEntry: true, hasPriorTargetHash: true, targetHashChanged: false, dependencyLogicHashChanged: true, rowOwnHashChanged: false, referencedExampleChanged: false, blockRenamed: false, priorDetailMissing: false)` == CheckInvalidationKind.ChangedLogicHash _[verified]_ — returned a value
  - <a id="/functions/ClassifyEntryInvalidation/verify/1/row/10"></a>`(hasPriorEntry: true, hasPriorTargetHash: true, targetHashChanged: false, dependencyLogicHashChanged: false, rowOwnHashChanged: true, referencedExampleChanged: false, blockRenamed: false, priorDetailMissing: false)` == CheckInvalidationKind.EditedExample _[verified]_ — returned a value
  - <a id="/functions/ClassifyEntryInvalidation/verify/1/row/11"></a>`(hasPriorEntry: true, hasPriorTargetHash: true, targetHashChanged: false, dependencyLogicHashChanged: false, rowOwnHashChanged: false, referencedExampleChanged: true, blockRenamed: false, priorDetailMissing: false)` == CheckInvalidationKind.EditedExample _[verified]_ — returned a value
  - <a id="/functions/ClassifyEntryInvalidation/verify/1/row/12"></a>`(hasPriorEntry: true, hasPriorTargetHash: true, targetHashChanged: false, dependencyLogicHashChanged: false, rowOwnHashChanged: false, referencedExampleChanged: false, blockRenamed: true, priorDetailMissing: false)` == CheckInvalidationKind.EditedExample _[verified]_ — returned a value
  - <a id="/functions/ClassifyEntryInvalidation/verify/1/row/13"></a>`(hasPriorEntry: true, hasPriorTargetHash: true, targetHashChanged: false, dependencyLogicHashChanged: false, rowOwnHashChanged: false, referencedExampleChanged: false, blockRenamed: false, priorDetailMissing: true)` == CheckInvalidationKind.MissingResult _[verified]_ — returned a value
  - <a id="/functions/ClassifyEntryInvalidation/verify/1/row/14"></a>`(hasPriorEntry: true, hasPriorTargetHash: true, targetHashChanged: false, dependencyLogicHashChanged: false, rowOwnHashChanged: false, referencedExampleChanged: false, blockRenamed: false, priorDetailMissing: false)` == CheckInvalidationKind.Unknown _[verified]_ — returned a value

**Evidence:** 22 outcomes · 22 by rows · CC 10

**Mutation:** 24 changes · 22 caught by examples · 2 proved equivalent

- `(hasPriorEntry: Boolean, hasPriorTargetHash: Boolean) -> (hasPriorTargetHash: Boolean, hasPriorEntry: Boolean)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 1](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/1), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 2](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/2), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 3](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/3), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 4](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/4), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 5](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/5), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 6](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/6)
- `(hasPriorTargetHash: Boolean, targetHashChanged: Boolean) -> (targetHashChanged: Boolean, hasPriorTargetHash: Boolean)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 13](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/13)
- `(targetHashChanged: Boolean, dependencyLogicHashChanged: Boolean) -> (dependencyLogicHashChanged: Boolean, targetHashChanged: Boolean)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 3](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/3), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 4](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/4)
- `(dependencyLogicHashChanged: Boolean, rowOwnHashChanged: Boolean) -> (rowOwnHashChanged: Boolean, dependencyLogicHashChanged: Boolean)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 10](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/10), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 4](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/4), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 5](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/5), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 9](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/9)
- `(blockRenamed: Boolean, priorDetailMissing: Boolean) -> (priorDetailMissing: Boolean, blockRenamed: Boolean)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 12](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/12), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 13](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/13), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 6](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/6)
- `if (!hasPriorEntry) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 1](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/1)
- `!hasPriorEntry -> hasPriorEntry` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 1](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/1), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 10](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/10), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 11](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/11), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 12](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/12), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 14](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/14), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 2](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/2), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 3](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/3), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 4](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/4), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 5](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/5), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 6](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/6), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 7](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/7), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 8](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/8), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 9](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/9)
- `CheckInvalidationKind.MissingResult -> CheckInvalidationKind.ForcedFresh` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 1](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/1)
- `if (hasPriorTargetHash && targetHashChanged || dependencyLogicHashChanged) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 4](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/4), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 7](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/7), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 8](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/8), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 9](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/9)
- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 4](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/4), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 7](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/7), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 8](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/8), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 9](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/9)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 10](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/10), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 11](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/11), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 12](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/12), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 13](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/13), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 14](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/14), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 3](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/3)
- `CheckInvalidationKind.ChangedLogicHash -> CheckInvalidationKind.EditedExample` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 4](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/4), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 7](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/7), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 8](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/8), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 9](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/9)
- `if (rowOwnHashChanged || referencedExampleChanged || blockRenamed) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 10](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/10), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 11](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/11), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 12](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/12), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 5](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/5)
- `|| -> &&` (occurrence 2) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 10](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/10), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 11](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/11), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 12](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/12), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 5](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/5)
- `|| -> &&` (occurrence 3) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 10](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/10), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 11](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/11), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 5](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/5)
- `CheckInvalidationKind.EditedExample -> CheckInvalidationKind.ChangedSettings` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 10](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/10), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 11](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/11), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 12](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/12), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 5](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/5)
- `if (!hasPriorTargetHash) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 6](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/6)
- `!hasPriorTargetHash -> hasPriorTargetHash` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 13](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/13), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 6](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/6)
- `CheckInvalidationKind.Unknown -> CheckInvalidationKind.Reused` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 2](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/2), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 3](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/3), `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 6](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/6)
- `if (priorDetailMissing) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 13](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/13)
- `CheckInvalidationKind.MissingResult -> CheckInvalidationKind.ForcedFresh` (occurrence 2) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 13](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/13)
- `CheckInvalidationKind.Unknown -> CheckInvalidationKind.Reused` (occurrence 2) caught by `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 14](Trulic.Verification.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/14)

<a id="/declarations/function/476c6f62616c44657461696c"></a>

### `pure GlobalDetail`(trust: [SnapshotTrust](Trulic.Verification.CheckPolicy.md#/declarations/enum/536e617073686f745472757374), forceFresh: `Boolean`): `String`

Detail after a reason that applies to the whole run.

**Rule:** conditional

forceFresh is true (`forceFresh`) — shown by ["what changed", row 1](Trulic.Verification.CheckPolicy.md#/functions/GlobalDetail/verify/1/row/1):

`"--fresh"`

forceFresh is false — shown by ["what changed", row 10](Trulic.Verification.CheckPolicy.md#/functions/GlobalDetail/verify/1/row/10), ["what changed", row 2](Trulic.Verification.CheckPolicy.md#/functions/GlobalDetail/verify/1/row/2), ["what changed", row 3](Trulic.Verification.CheckPolicy.md#/functions/GlobalDetail/verify/1/row/3), ["what changed", row 4](Trulic.Verification.CheckPolicy.md#/functions/GlobalDetail/verify/1/row/4), ["what changed", row 5](Trulic.Verification.CheckPolicy.md#/functions/GlobalDetail/verify/1/row/5), ["what changed", row 6](Trulic.Verification.CheckPolicy.md#/functions/GlobalDetail/verify/1/row/6), ["what changed", row 7](Trulic.Verification.CheckPolicy.md#/functions/GlobalDetail/verify/1/row/7), ["what changed", row 8](Trulic.Verification.CheckPolicy.md#/functions/GlobalDetail/verify/1/row/8), ["what changed", row 9](Trulic.Verification.CheckPolicy.md#/functions/GlobalDetail/verify/1/row/9):

```trulic
match trust {
    ConfigChanged => "project configuration"
    GlobalizationChanged => "runtime globalization"
    ExternImplChanged => "host extern implementation"
    Missing => "no prior result"
    Corrupt => "prior snapshot could not be read"
    StructureUncertain => "module or declaration structure is uncertain"
    _ => ""
}
```

**Verified behaviors:**

- **what changed** _[verified]_ — listed examples checked
  - <a id="/functions/GlobalDetail/verify/1/row/1"></a>`(SnapshotTrust.Missing, true)` == "--fresh" _[verified]_ — returned `"--fresh"`
  - <a id="/functions/GlobalDetail/verify/1/row/2"></a>`(SnapshotTrust.Missing, false)` == "no prior result" _[verified]_ — returned a value
  - <a id="/functions/GlobalDetail/verify/1/row/3"></a>`(SnapshotTrust.Corrupt, false)` == "prior snapshot could not be read" _[verified]_ — returned a value
  - <a id="/functions/GlobalDetail/verify/1/row/4"></a>`(SnapshotTrust.ConfigChanged, false)` == "project configuration" _[verified]_ — returned a value
  - <a id="/functions/GlobalDetail/verify/1/row/5"></a>`(SnapshotTrust.GlobalizationChanged, false)` == "runtime globalization" _[verified]_ — returned a value
  - <a id="/functions/GlobalDetail/verify/1/row/6"></a>`(SnapshotTrust.ExternImplChanged, false)` == "host extern implementation" _[verified]_ — returned a value
  - <a id="/functions/GlobalDetail/verify/1/row/7"></a>`(SnapshotTrust.StructureUncertain, false)` == "module or declaration structure is uncertain" _[verified]_ — returned a value
  - <a id="/functions/GlobalDetail/verify/1/row/8"></a>`(SnapshotTrust.ToolchainChanged, false)` == "" _[verified]_ — returned a value
  - <a id="/functions/GlobalDetail/verify/1/row/9"></a>`(SnapshotTrust.Trusted, false)` == "" _[verified]_ — returned a value
  - <a id="/functions/GlobalDetail/verify/1/row/10"></a>`(SnapshotTrust.PartialCoverage, false)` == "" _[verified]_ — returned a value

**Evidence:** 9 outcomes · 9 by rows · CC 8

**Mutation:** 1 change · 1 caught by examples

- `if (forceFresh) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.GlobalDetail` ["what changed", row 1](Trulic.Verification.CheckPolicy.md#/functions/GlobalDetail/verify/1/row/1)

<a id="/declarations/function/456e74727944657461696c"></a>

### `pure EntryDetail`(kind: [CheckInvalidationKind](Trulic.Verification.CheckPolicy.md#/declarations/enum/436865636b496e76616c69646174696f6e4b696e64), inputs: [EntryInputs](Trulic.Verification.CheckPolicy.md#/declarations/shape/456e747279496e70757473)): `String`

Explain the most specific change that the prior entry can establish.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (kind == CheckInvalidationKind.ChangedLogicHash && inputs.DependencyPath != "") {
        return "via " + inputs.DependencyPath
    }
    if (kind == CheckInvalidationKind.EditedExample) {
        if (inputs.EarlierStepEdited) {
            return "earlier step"
        }
        if (!inputs.OwnRowChanged && !inputs.BlockRenamed && inputs.ExampleOwner != "") {
            return "referenced example " + inputs.ExampleOwner
        }
    }
    if (kind == CheckInvalidationKind.MissingResult) {
        return inputs.PriorEntry ? "prior failure detail not cached" : "no prior result"
    }
    if (kind == CheckInvalidationKind.Unknown) {
        if (inputs.Partial && !inputs.RowChanged) {
            return "prior snapshot lacked full inputs"
        }
        if (!inputs.PriorTarget) {
            return "prior Logic Hash unavailable"
        }
        if (!inputs.RowChanged && !inputs.SameTags && !inputs.Verified) {
            return "result protection rechecked"
        }
        if (inputs.RowChanged && inputs.DependsOnExtern) {
            return "extern-dependent source changed"
        }
        if (inputs.RowChanged && inputs.FlowRow) {
            return "flow handlers changed"
        }
    }
    return ""
}
```

</details>

**Reads constants:** [Trulic.Verification.CheckPolicy.Unchanged](Trulic.Verification.CheckPolicy.md#/declarations/const/556e6368616e676564)

**Verified behaviors:**

- **the example or its inputs** _[verified]_ — listed examples checked
  - <a id="/functions/EntryDetail/verify/1/row/1"></a>`(CheckInvalidationKind.ChangedLogicHash, Unchanged with { DependencyPath: "Fee -> Rate" })` == "via Fee -> Rate" — inferred: `Unchanged with { DependencyPath: "Fee -> Rate" }: EntryInputs` _[verified]_ — returned a value
  - <a id="/functions/EntryDetail/verify/1/row/2"></a>`(CheckInvalidationKind.EditedExample, Unchanged with { DependencyPath: "Fee -> Rate" })` == "" — inferred: `Unchanged with { DependencyPath: "Fee -> Rate" }: EntryInputs` _[verified]_ — returned a value
  - <a id="/functions/EntryDetail/verify/1/row/3"></a>`(CheckInvalidationKind.EditedExample, Unchanged with { EarlierStepEdited: true, OwnRowChanged: true })` == "earlier step" — inferred: `Unchanged with { EarlierStepEdited: true, OwnRowChanged: true }: EntryInputs` _[verified]_ — returned a value
  - <a id="/functions/EntryDetail/verify/1/row/4"></a>`(CheckInvalidationKind.EditedExample, Unchanged with { ExampleOwner: "Order" })` == "referenced example Order" — inferred: `Unchanged with { ExampleOwner: "Order" }: EntryInputs` _[verified]_ — returned a value
  - <a id="/functions/EntryDetail/verify/1/row/5"></a>`(CheckInvalidationKind.EditedExample, Unchanged with { ExampleOwner: "Order", OwnRowChanged: true })` == "" — inferred: `Unchanged with { ExampleOwner: "Order", OwnRowChanged: true }: EntryInputs` _[verified]_ — returned a value
  - <a id="/functions/EntryDetail/verify/1/row/6"></a>`(CheckInvalidationKind.EditedExample, Unchanged with { ExampleOwner: "Order", BlockRenamed: true })` == "" — inferred: `Unchanged with { ExampleOwner: "Order", BlockRenamed: true }: EntryInputs` _[verified]_ — returned a value
  - <a id="/functions/EntryDetail/verify/1/row/7"></a>`(CheckInvalidationKind.EditedExample, Unchanged)` == "" — inferred: `Unchanged: EntryInputs` _[verified]_ — returned a value
  - <a id="/functions/EntryDetail/verify/1/row/8"></a>`(CheckInvalidationKind.MissingResult, Unchanged)` == "prior failure detail not cached" — inferred: `Unchanged: EntryInputs` _[verified]_ — returned a value
  - <a id="/functions/EntryDetail/verify/1/row/9"></a>`(CheckInvalidationKind.MissingResult, Unchanged with { PriorEntry: false })` == "no prior result" — inferred: `Unchanged with { PriorEntry: false }: EntryInputs` _[verified]_ — returned a value
  - <a id="/functions/EntryDetail/verify/1/row/10"></a>`(CheckInvalidationKind.ChangedLogicHash, Unchanged with { PriorTarget: false })` == "" — inferred: `Unchanged with { PriorTarget: false }: EntryInputs` _[verified]_ — returned a value
- **limits on what the check can tell** _[verified]_ — listed examples checked
  - <a id="/functions/EntryDetail/verify/2/row/1"></a>`(CheckInvalidationKind.Unknown, Unchanged)` == "" — inferred: `Unchanged: EntryInputs` _[verified]_ — returned a value
  - <a id="/functions/EntryDetail/verify/2/row/2"></a>`(CheckInvalidationKind.Unknown, Unchanged with { Partial: true, PriorTarget: false })` == "prior snapshot lacked full inputs" — inferred: `Unchanged with { Partial: true, PriorTarget: false }: EntryInputs` _[verified]_ — returned a value
  - <a id="/functions/EntryDetail/verify/2/row/3"></a>`(CheckInvalidationKind.Unknown, Unchanged with { PriorTarget: false })` == "prior Logic Hash unavailable" — inferred: `Unchanged with { PriorTarget: false }: EntryInputs` _[verified]_ — returned a value
  - <a id="/functions/EntryDetail/verify/2/row/4"></a>`(CheckInvalidationKind.Unknown, Unchanged with { SameTags: false, Verified: false })` == "result protection rechecked" — inferred: `Unchanged with { SameTags: false, Verified: false }: EntryInputs` _[verified]_ — returned a value
  - <a id="/functions/EntryDetail/verify/2/row/5"></a>`(CheckInvalidationKind.Unknown, Unchanged with { SameTags: false })` == "" — inferred: `Unchanged with { SameTags: false }: EntryInputs` _[verified]_ — returned a value
  - <a id="/functions/EntryDetail/verify/2/row/6"></a>`(CheckInvalidationKind.Unknown, Unchanged with { Verified: false })` == "" — inferred: `Unchanged with { Verified: false }: EntryInputs` _[verified]_ — returned a value
  - <a id="/functions/EntryDetail/verify/2/row/7"></a>`(CheckInvalidationKind.Unknown, Unchanged with { RowChanged: true, Partial: true, SameTags: false, Verified: false })` == "" — inferred: `Unchanged with { RowChanged: true, Partial: true, SameTags: false, Verified: false }: EntryInputs` _[verified]_ — returned a value
  - <a id="/functions/EntryDetail/verify/2/row/8"></a>`(CheckInvalidationKind.Unknown, Unchanged with { DependsOnExtern: true, FlowRow: true })` == "" — inferred: `Unchanged with { DependsOnExtern: true, FlowRow: true }: EntryInputs` _[verified]_ — returned a value
  - <a id="/functions/EntryDetail/verify/2/row/9"></a>`(CheckInvalidationKind.Unknown, Unchanged with { RowChanged: true, DependsOnExtern: true, FlowRow: true })` == "extern-dependent source changed" — inferred: `Unchanged with { RowChanged: true, DependsOnExtern: true, FlowRow: true }: EntryInputs` _[verified]_ — returned a value
  - <a id="/functions/EntryDetail/verify/2/row/10"></a>`(CheckInvalidationKind.Unknown, Unchanged with { RowChanged: true, FlowRow: true })` == "flow handlers changed" — inferred: `Unchanged with { RowChanged: true, FlowRow: true }: EntryInputs` _[verified]_ — returned a value
  - <a id="/functions/EntryDetail/verify/2/row/11"></a>`(CheckInvalidationKind.Unknown, Unchanged with { RowChanged: true })` == "" — inferred: `Unchanged with { RowChanged: true }: EntryInputs` _[verified]_ — returned a value

**Evidence:** 52 outcomes · 52 by rows · CC 21

**Mutation:** 37 changes · 37 caught by examples

- `if (kind == CheckInvalidationKind.ChangedLogicHash && inputs.DependencyPath != "") { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 1](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/1)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 10](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/10), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 2](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/2)
- `== -> !=` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 1](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/1), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 2](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/2)
- `CheckInvalidationKind.ChangedLogicHash -> CheckInvalidationKind.EditedExample` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 1](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/1), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 2](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/2)
- `!= -> ==` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 1](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/1), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 10](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/10)
- `if (kind == CheckInvalidationKind.EditedExample) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 3](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/3), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 4](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/4)
- `== -> !=` (occurrence 2) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 3](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/3), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 4](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/4)
- `CheckInvalidationKind.EditedExample -> CheckInvalidationKind.ChangedSettings` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 3](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/3), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 4](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/4)
- `if (inputs.EarlierStepEdited) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 3](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/3)
- `if (!inputs.OwnRowChanged && !inputs.BlockRenamed && inputs.ExampleOwner != "") { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 4](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/4)
- `&& -> ||` (occurrence 2) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 2](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/2), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 5](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/5), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 6](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/6), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 7](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/7)
- `&& -> ||` (occurrence 3) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 5](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/5), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 6](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/6)
- `!inputs.OwnRowChanged -> inputs.OwnRowChanged` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 4](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/4), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 5](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/5)
- `!inputs.BlockRenamed -> inputs.BlockRenamed` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 4](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/4), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 6](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/6)
- `!= -> ==` (occurrence 2) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 2](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/2), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 4](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/4), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 7](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/7)
- `if (kind == CheckInvalidationKind.MissingResult) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 8](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/8), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 9](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/9)
- `== -> !=` (occurrence 3) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 1](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/1), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 10](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/10), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 11](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/11), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 2](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/2), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 3](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/3), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 4](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/4), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 5](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/5), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 6](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/6), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 7](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/7), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 8](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/8), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 9](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/9), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 10](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/10), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 2](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/2), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 5](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/5), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 6](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/6), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 7](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/7), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 8](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/8), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 9](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/9)
- `CheckInvalidationKind.MissingResult -> CheckInvalidationKind.ForcedFresh` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 8](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/8), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 9](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/9)
- `inputs.PriorEntry ? … -> !inputs.PriorEntry ? …` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 8](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/8), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 9](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/9)
- `if (kind == CheckInvalidationKind.Unknown) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 10](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/10), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 2](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/2), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 3](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/3), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 4](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/4), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 9](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/9)
- `== -> !=` (occurrence 4) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 10](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/10), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 2](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/2), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 3](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/3), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 4](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/4), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 9](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/9), `Trulic.Verification.CheckPolicy.EntryDetail` ["the example or its inputs", row 10](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/1/row/10)
- `CheckInvalidationKind.Unknown -> CheckInvalidationKind.Reused` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 10](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/10), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 2](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/2), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 3](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/3), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 4](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/4), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 9](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/9)
- `if (inputs.Partial && !inputs.RowChanged) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 2](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/2)
- `&& -> ||` (occurrence 4) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 1](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/1), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 3](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/3), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 4](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/4), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 5](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/5), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 6](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/6), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 7](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/7), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 8](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/8)
- `!inputs.RowChanged -> inputs.RowChanged` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 2](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/2), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 7](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/7)
- `if (!inputs.PriorTarget) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 3](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/3)
- `!inputs.PriorTarget -> inputs.PriorTarget` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 1](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/1), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 10](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/10), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 11](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/11), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 3](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/3), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 4](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/4), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 5](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/5), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 6](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/6), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 7](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/7), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 8](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/8), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 9](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/9)
- `if (!inputs.RowChanged && !inputs.SameTags && !inputs.Verified) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 4](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/4)
- `&& -> ||` (occurrence 5) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 5](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/5), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 6](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/6), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 7](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/7)
- `&& -> ||` (occurrence 6) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 6](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/6), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 7](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/7)
- `!inputs.RowChanged -> inputs.RowChanged` (occurrence 2) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 4](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/4), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 7](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/7)
- `!inputs.SameTags -> inputs.SameTags` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 4](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/4), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 6](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/6)
- `!inputs.Verified -> inputs.Verified` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 4](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/4), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 5](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/5)
- `if (inputs.RowChanged && inputs.DependsOnExtern) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 9](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/9)
- `&& -> ||` (occurrence 7) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 10](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/10), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 11](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/11), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 7](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/7), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 8](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/8)
- `if (inputs.RowChanged && inputs.FlowRow) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 10](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/10)
- `&& -> ||` (occurrence 8) caught by `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 11](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/11), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 7](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/7), `Trulic.Verification.CheckPolicy.EntryDetail` ["limits on what the check can tell", row 8](Trulic.Verification.CheckPolicy.md#/functions/EntryDetail/verify/2/row/8)

## Constants

<a id="/declarations/const/43757272656e74"></a>

### `Current`

**Type:** [SnapshotInputs](Trulic.Verification.CheckPolicy.md#/declarations/shape/536e617073686f74496e70757473)

**Defined as:** `SnapshotInputs { Status: SnapshotLoadStatus.Ok, SameToolchain: true, SameGlobalization: true, SameConfig: true, SameLibrary: true, SameImplementations: true, UncertainStructure: false, Complete: true }`

<a id="/declarations/const/556e6368616e676564"></a>

### `Unchanged`

**Type:** [EntryInputs](Trulic.Verification.CheckPolicy.md#/declarations/shape/456e747279496e70757473)

**Defined as:** `EntryInputs { PriorEntry: true, PriorTarget: true, Partial: false, RowChanged: false, OwnRowChanged: false, EarlierStepEdited: false, BlockRenamed: false, ExampleOwner: "", SameTags: true, Verified: true, DependsOnExtern: false, FlowRow: false, DependencyPath: "" }`

## Unions

<a id="/declarations/union/436865636b4f7074696f6e734973737565"></a>

### `CheckOptionsIssue`

Validation result for `trulic check` command-line options.

- **`Valid`**
- **`ErrorsOnlyWithExecutionOptions`**
- **`CallersWithoutTarget`**
- **`AllWithTargets`**
- **`InvalidLine`**
- **`BlankTarget`**
- **`BlankExample`**

## Enums

<a id="/declarations/enum/536e617073686f745472757374"></a>

### `SnapshotTrust`

Trust state of the warm check snapshot on disk.

| Member | Value | Wire string |
|---|---|---|
| `Trusted` | 0 | `Trusted` |
| `Missing` | 1 | `Missing` |
| `Corrupt` | 2 | `Corrupt` |
| `PartialCoverage` | 3 | `PartialCoverage` |
| `ToolchainChanged` | 4 | `ToolchainChanged` |
| `GlobalizationChanged` | 5 | `GlobalizationChanged` |
| `ConfigChanged` | 6 | `ConfigChanged` |
| `ExternImplChanged` | 7 | `ExternImplChanged` |
| `StructureUncertain` | 8 | `StructureUncertain` |

<a id="/declarations/enum/536e617073686f744c6f6164537461747573"></a>

### `SnapshotLoadStatus`

| Member | Value | Wire string |
|---|---|---|
| `Corrupt` | 0 | `Corrupt` |
| `Missing` | 1 | `Missing` |
| `Ok` | 2 | `Ok` |

<a id="/declarations/enum/436865636b496e76616c69646174696f6e4b696e64"></a>

### `CheckInvalidationKind`

Reason a verification example was reused or recomputed in a CLI check session.

| Member | Value | Wire string |
|---|---|---|
| `Reused` | 0 | `Reused` |
| `ChangedLogicHash` | 1 | `ChangedLogicHash` |
| `EditedExample` | 2 | `EditedExample` |
| `ChangedSettings` | 3 | `ChangedSettings` |
| `NewToolchain` | 4 | `NewToolchain` |
| `MissingResult` | 5 | `MissingResult` |
| `ForcedFresh` | 6 | `ForcedFresh` |
| `Unknown` | 7 | `Unknown` |

## Shapes

<a id="/declarations/shape/536e617073686f74496e70757473"></a>

### `SnapshotInputs`

| Field | Type |
|-------|------|
| `Status` | [SnapshotLoadStatus](Trulic.Verification.CheckPolicy.md#/declarations/enum/536e617073686f744c6f6164537461747573) |
| `SameToolchain` | `Boolean` |
| `SameGlobalization` | `Boolean` |
| `SameConfig` | `Boolean` |
| `SameLibrary` | `Boolean` |
| `SameImplementations` | `Boolean` |
| `UncertainStructure` | `Boolean` |
| `Complete` | `Boolean` |

<a id="/declarations/shape/456e747279496e70757473"></a>

### `EntryInputs`

| Field | Type |
|-------|------|
| `PriorEntry` | `Boolean` |
| `PriorTarget` | `Boolean` |
| `Partial` | `Boolean` |
| `RowChanged` | `Boolean` |
| `OwnRowChanged` | `Boolean` |
| `EarlierStepEdited` | `Boolean` |
| `BlockRenamed` | `Boolean` |
| `ExampleOwner` | `String` |
| `SameTags` | `Boolean` |
| `Verified` | `Boolean` |
| `DependsOnExtern` | `Boolean` |
| `FlowRow` | `Boolean` |
| `DependencyPath` | `String` |

## Verification work

- `Trulic.Verification.CheckPolicy.ValidateCheckOptions` arguments · changed rule · reached the input budget. Population 1024 before admission. Distinct inputs 25 of 25, checked 25, excluded 0, lost 0. Evaluator calls 25. Evaluator only. Sources Example 15, Boundary 8, Draw 2. Independent draws 2. Generator 5, seed 42.
- `Trulic.Verification.CheckPolicy.EvaluateTrust` arguments · changed rule · reached the input budget. Population 1536 before admission. Distinct inputs 25 of 25, checked 25, excluded 0, lost 0. Evaluator calls 25. Evaluator only. Sources Example 12, Boundary 11, Draw 2. Independent draws 2. Generator 5, seed 42.
- `Trulic.Verification.CheckPolicy.CheckExitCode` arguments · changed rule · reached the input budget. Distinct inputs 25 of 25, checked 25, excluded 0, lost 0. Evaluator calls 25. Evaluator only. Sources Example 8, Boundary 15, Draw 2. Independent draws 2. Generator 5, seed 42.
- `Trulic.Verification.CheckPolicy.ClassifyEntryInvalidation` arguments · changed rule · reached the input budget. Population 256 before admission. Distinct inputs 25 of 25, checked 25, excluded 0, lost 0. Evaluator calls 25. Evaluator only. Sources Example 14, Boundary 9, Draw 3. Independent draws 2. Generator 5, seed 42.
- `Trulic.Verification.CheckPolicy.EntryDetail` arguments · changed rule · reached the input budget. Distinct inputs 25 of 25, checked 25, excluded 0, lost 0. Evaluator calls 25. Evaluator only. Sources Example 21, Boundary 2, Draw 2. Independent draws 2. Generator 5, seed 42.
- `Trulic.Verification.CheckPolicy.Compatible` arguments · changed rule · checked the full admitted domain. Population 9 before admission. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.CheckPolicy.MustWiden` arguments · changed rule · checked the full admitted domain. Population 9 before admission. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.CheckPolicy.WideningReason` arguments · changed rule · checked the full admitted domain. Population 9 before admission. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.CheckPolicy.InvalidationReasonText` arguments · changed rule · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.CheckPolicy.ClassifyGlobalInvalidation` arguments · changed rule · checked the full admitted domain. Population 18 before admission. Distinct inputs 18 of 18, checked 18, excluded 0, lost 0. Evaluator calls 18. Evaluator only. Sources Example 11, Enumeration 18, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.CheckPolicy.GlobalDetail` arguments · changed rule · checked the full admitted domain. Population 18 before admission. Distinct inputs 18 of 18, checked 18, excluded 0, lost 0. Evaluator calls 18. Evaluator only. Sources Example 10, Enumeration 18, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 11, failures 0, unresolved 5.
- Inputs from the budget 196. Evaluator calls 196, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 190 outcomes · 190 by rows · CC 101

**Mutation:** 154 changes · 150 caught by examples · 4 proved equivalent

## Trust

No trust entries.

