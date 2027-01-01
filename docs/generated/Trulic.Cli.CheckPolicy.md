# Module: Trulic.Cli.CheckPolicy

[Source file](../../src/Trulic.Cli/CheckPolicy.trulic)

_Project: `src/Trulic.Cli`_

## Rationale

> Pure decision rules for `trulic check`: option validation, snapshot trust
> and widening reasons, and exit-code calculation. The command calls these
> generated functions instead of duplicating the rules in C#.

## Scenarios

- option combinations · `ValidateCheckOptions` · verified
- trust widening · `MustWiden` · verified
- every widening reason · `WideningReason` · verified
- exit codes · `CheckExitCode` · verified
- every invalidation phrase · `InvalidationReasonText` · verified
- global invalidation reasons · `ClassifyGlobalInvalidation` · verified
- per-entry invalidation reasons · `ClassifyEntryInvalidation` · verified

**Evidence in this build** · source `e2d290759c12`

- **Build:** passed
- **Examples:** 74 passed ([ValidateCheckOptions](Trulic.Cli.CheckPolicy.md#/declarations/function/56616c6964617465436865636b4f7074696f6e73) 15, [MustWiden](Trulic.Cli.CheckPolicy.md#/declarations/function/4d757374576964656e) 9, [WideningReason](Trulic.Cli.CheckPolicy.md#/declarations/function/576964656e696e67526561736f6e) 9, [CheckExitCode](Trulic.Cli.CheckPolicy.md#/declarations/function/436865636b45786974436f6465) 8, [InvalidationReasonText](Trulic.Cli.CheckPolicy.md#/declarations/function/496e76616c69646174696f6e526561736f6e54657874) 8, [ClassifyGlobalInvalidation](Trulic.Cli.CheckPolicy.md#/declarations/function/436c617373696679476c6f62616c496e76616c69646174696f6e) 11, [ClassifyEntryInvalidation](Trulic.Cli.CheckPolicy.md#/declarations/function/436c617373696679456e747279496e76616c69646174696f6e) 14)
- **Claims about all inputs:** none
- **Outcomes:** 103 of 103 with passing evidence (103 by examples: [ValidateCheckOptions](Trulic.Cli.CheckPolicy.md#/declarations/function/56616c6964617465436865636b4f7074696f6e73) 38, [MustWiden](Trulic.Cli.CheckPolicy.md#/declarations/function/4d757374576964656e) 2, [WideningReason](Trulic.Cli.CheckPolicy.md#/declarations/function/576964656e696e67526561736f6e) 9, [CheckExitCode](Trulic.Cli.CheckPolicy.md#/declarations/function/436865636b45786974436f6465) 16, [InvalidationReasonText](Trulic.Cli.CheckPolicy.md#/declarations/function/496e76616c69646174696f6e526561736f6e54657874) 8, [ClassifyGlobalInvalidation](Trulic.Cli.CheckPolicy.md#/declarations/function/436c617373696679476c6f62616c496e76616c69646174696f6e) 8, [ClassifyEntryInvalidation](Trulic.Cli.CheckPolicy.md#/declarations/function/436c617373696679456e747279496e76616c69646174696f6e) 22)
- **Would we notice a change?** [79 changes](Trulic.Cli.CheckPolicy.md#/evidence) · 75 detected · 4 equivalent
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/56616c6964617465436865636b4f7074696f6e73"></a>

### `pure ValidateCheckOptions`(errorsOnly: `Boolean`, hasTargets: `Boolean`, hasBlankTarget: `Boolean`, includeCallers: `Boolean`, hasExample: `Boolean`, hasBlankExample: `Boolean`, hasLine: `Boolean`, validLine: `Boolean`, selectAll: `Boolean`, forceFresh: `Boolean`): [CheckOptionsIssue](Trulic.Cli.CheckPolicy.md#/declarations/union/436865636b4f7074696f6e734973737565)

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

- `(errorsOnly: Boolean, hasTargets: Boolean) -> (hasTargets: Boolean, errorsOnly: Boolean)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 10](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/10), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 11](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/11), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 12](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/12), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 13](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/13), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 15](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/15), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 9](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/9)
- `(hasTargets: Boolean, hasBlankTarget: Boolean) -> (hasBlankTarget: Boolean, hasTargets: Boolean)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 15](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/15), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 8](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/8)
- `(hasBlankTarget: Boolean, includeCallers: Boolean) -> (includeCallers: Boolean, hasBlankTarget: Boolean)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 14](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/14), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 5](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/5), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 9](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/9)
- `(includeCallers: Boolean, hasExample: Boolean) -> (hasExample: Boolean, includeCallers: Boolean)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 14](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/14)
- `(hasExample: Boolean, hasBlankExample: Boolean) -> (hasBlankExample: Boolean, hasExample: Boolean)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 10](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/10), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3)
- `(hasBlankExample: Boolean, hasLine: Boolean) -> (hasLine: Boolean, hasBlankExample: Boolean)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 11](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/11), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 6](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/6), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 7](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/7)
- `(hasLine: Boolean, validLine: Boolean) -> (validLine: Boolean, hasLine: Boolean)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 1](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/1), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 10](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/10), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 12](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/12), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 13](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/13), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 14](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/14), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 15](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/15), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 2](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/2), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 4](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/4), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 7](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/7), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 8](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/8), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 9](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/9)
- `(validLine: Boolean, selectAll: Boolean) -> (selectAll: Boolean, validLine: Boolean)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 11](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/11), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 2](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/2), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3)
- `(selectAll: Boolean, forceFresh: Boolean) -> (forceFresh: Boolean, selectAll: Boolean)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 15](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/15), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3)
- `if (hasBlankTarget) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 5](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/5)
- `CheckOptionsIssue.BlankTarget -> CheckOptionsIssue.BlankExample` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 5](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/5)
- `if (hasBlankExample) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 6](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/6)
- `CheckOptionsIssue.BlankExample -> CheckOptionsIssue.Valid` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 6](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/6)
- `if (hasLine && !validLine) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 7](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/7)
- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 11](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/11), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3)
- `!validLine -> validLine` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 11](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/11), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 7](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/7)
- `CheckOptionsIssue.InvalidLine -> CheckOptionsIssue.BlankTarget` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 7](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/7)
- `if (errorsOnly && (hasTargets || includeCallers || hasExample || hasLine || selectAll || forceFresh)) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 10](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/10), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 11](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/11), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 12](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/12), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 13](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/13), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 8](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/8), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 9](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/9)
- `&& -> ||` (occurrence 2) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 14](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/14), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 15](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/15), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 2](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/2), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 4](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/4)
- `|| -> &&` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 10](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/10), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 11](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/11), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 12](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/12), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 13](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/13), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 8](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/8), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 9](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/9)
- `|| -> &&` (occurrence 2) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 10](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/10), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 11](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/11), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 12](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/12), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 8](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/8), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 9](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/9)
- `|| -> &&` (occurrence 3) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 10](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/10), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 11](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/11), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 8](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/8), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 9](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/9)
- `|| -> &&` (occurrence 4) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 10](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/10), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 8](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/8), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 9](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/9)
- `|| -> &&` (occurrence 5) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 8](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/8), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 9](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/9)
- `CheckOptionsIssue.ErrorsOnlyWithExecutionOptions -> CheckOptionsIssue.CallersWithoutTarget` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 10](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/10), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 11](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/11), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 12](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/12), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 13](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/13), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 8](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/8), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 9](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/9)
- `if (includeCallers && !hasTargets) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 14](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/14)
- `&& -> ||` (occurrence 3) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 1](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/1), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 2](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/2), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 4](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/4)
- `!hasTargets -> hasTargets` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 14](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/14), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3)
- `CheckOptionsIssue.CallersWithoutTarget -> CheckOptionsIssue.AllWithTargets` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 14](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/14)
- `if (selectAll && hasTargets) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 15](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/15)
- `&& -> ||` (occurrence 4) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 4](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/4)
- `CheckOptionsIssue.AllWithTargets -> CheckOptionsIssue.InvalidLine` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 15](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/15)
- `CheckOptionsIssue.Valid -> CheckOptionsIssue.ErrorsOnlyWithExecutionOptions` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 1](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/1), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 2](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/2), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 3](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/3), `Trulic.Cli.CheckPolicy.ValidateCheckOptions` ["option combinations", row 4](Trulic.Cli.CheckPolicy.md#/functions/ValidateCheckOptions/verify/1/row/4)

<a id="/declarations/function/4d757374576964656e"></a>

### `pure MustWiden`(trust: [SnapshotTrust](Trulic.Cli.CheckPolicy.md#/declarations/union/536e617073686f745472757374)): `Boolean`

Whether uncertainty in the warm snapshot requires widening an affected run to all own examples.

**Rule:** cases of `trust`

| case | result | shown by |
|---|---|---|
| `Trusted` | `false` | ["trust widening", row 1](Trulic.Cli.CheckPolicy.md#/functions/MustWiden/verify/1/row/1) |
| `_` | `true` | ["trust widening", row 2](Trulic.Cli.CheckPolicy.md#/functions/MustWiden/verify/1/row/2), ["trust widening", row 3](Trulic.Cli.CheckPolicy.md#/functions/MustWiden/verify/1/row/3), ["trust widening", row 4](Trulic.Cli.CheckPolicy.md#/functions/MustWiden/verify/1/row/4), ["trust widening", row 5](Trulic.Cli.CheckPolicy.md#/functions/MustWiden/verify/1/row/5), ["trust widening", row 6](Trulic.Cli.CheckPolicy.md#/functions/MustWiden/verify/1/row/6), ["trust widening", row 7](Trulic.Cli.CheckPolicy.md#/functions/MustWiden/verify/1/row/7), ["trust widening", row 8](Trulic.Cli.CheckPolicy.md#/functions/MustWiden/verify/1/row/8), ["trust widening", row 9](Trulic.Cli.CheckPolicy.md#/functions/MustWiden/verify/1/row/9) |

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

- `false -> true` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.MustWiden` ["trust widening", row 1](Trulic.Cli.CheckPolicy.md#/functions/MustWiden/verify/1/row/1)
- `true -> false` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.MustWiden` ["trust widening", row 2](Trulic.Cli.CheckPolicy.md#/functions/MustWiden/verify/1/row/2), `Trulic.Cli.CheckPolicy.MustWiden` ["trust widening", row 3](Trulic.Cli.CheckPolicy.md#/functions/MustWiden/verify/1/row/3), `Trulic.Cli.CheckPolicy.MustWiden` ["trust widening", row 4](Trulic.Cli.CheckPolicy.md#/functions/MustWiden/verify/1/row/4), `Trulic.Cli.CheckPolicy.MustWiden` ["trust widening", row 5](Trulic.Cli.CheckPolicy.md#/functions/MustWiden/verify/1/row/5), `Trulic.Cli.CheckPolicy.MustWiden` ["trust widening", row 6](Trulic.Cli.CheckPolicy.md#/functions/MustWiden/verify/1/row/6), `Trulic.Cli.CheckPolicy.MustWiden` ["trust widening", row 7](Trulic.Cli.CheckPolicy.md#/functions/MustWiden/verify/1/row/7), `Trulic.Cli.CheckPolicy.MustWiden` ["trust widening", row 8](Trulic.Cli.CheckPolicy.md#/functions/MustWiden/verify/1/row/8), `Trulic.Cli.CheckPolicy.MustWiden` ["trust widening", row 9](Trulic.Cli.CheckPolicy.md#/functions/MustWiden/verify/1/row/9)

<a id="/declarations/function/576964656e696e67526561736f6e"></a>

### `pure WideningReason`(trust: [SnapshotTrust](Trulic.Cli.CheckPolicy.md#/declarations/union/536e617073686f745472757374)): `String`

Concise explanation of why an affected check widened to all own examples.

**Rule:** cases of `trust`

| case | result | shown by |
|---|---|---|
| `Trusted` | `""` | ["every widening reason", row 1](Trulic.Cli.CheckPolicy.md#/functions/WideningReason/verify/1/row/1) |
| `Missing` | `"no prior check snapshot (cold run)"` | ["every widening reason", row 2](Trulic.Cli.CheckPolicy.md#/functions/WideningReason/verify/1/row/2) |
| `Corrupt` | `"prior check snapshot could not be read"` | ["every widening reason", row 3](Trulic.Cli.CheckPolicy.md#/functions/WideningReason/verify/1/row/3) |
| `PartialCoverage` | `"prior snapshot only covered a partial selection"` | ["every widening reason", row 4](Trulic.Cli.CheckPolicy.md#/functions/WideningReason/verify/1/row/4) |
| `ToolchainChanged` | `"toolchain version changed since last snapshot"` | ["every widening reason", row 5](Trulic.Cli.CheckPolicy.md#/functions/WideningReason/verify/1/row/5) |
| `GlobalizationChanged` | `"runtime globalization changed since last snapshot"` | ["every widening reason", row 6](Trulic.Cli.CheckPolicy.md#/functions/WideningReason/verify/1/row/6) |
| `ConfigChanged` | `"project configuration changed since last snapshot"` | ["every widening reason", row 7](Trulic.Cli.CheckPolicy.md#/functions/WideningReason/verify/1/row/7) |
| `ExternImplChanged` | `"host extern implementation changed since last snapshot"` | ["every widening reason", row 8](Trulic.Cli.CheckPolicy.md#/functions/WideningReason/verify/1/row/8) |
| `StructureUncertain` | `"module or declaration structure is uncertain"` | ["every widening reason", row 9](Trulic.Cli.CheckPolicy.md#/functions/WideningReason/verify/1/row/9) |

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

- <a id="/declarations/function/436865636b45786974436f6465/questions/8CE4EB1FF4666BC4024AF638B3986CC9232A95C03A6895BCD93C7BCEA5D38264"></a>**Should CheckExitCode return a value when failed is -1?**
  `CheckExitCode(false, false, -1, 1, 0, false)` returned `1`. Based on ["exit codes", row 6](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/6).
- <a id="/declarations/function/436865636b45786974436f6465/questions/4DBA868D71ACA11CBE7FE29877BBAEE5FA020EB224C64F1F8DB3DADAA6F935A3"></a>**What should CheckExitCode do when failed is 1?**
  `CheckExitCode(false, false, 1, 1, 0, false)` returned `1`. Based on ["exit codes", row 6](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/6).
- <a id="/declarations/function/436865636b45786974436f6465/questions/6ED403934ED041554957BC3D1C924A9AA31564622454D829CC37BA6D199830D0"></a>**Should CheckExitCode return a value when failed is -1?**
  `CheckExitCode(false, false, -1, 0, 1, false)` returned `0`. Based on ["exit codes", row 8](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/8).
- <a id="/declarations/function/436865636b45786974436f6465/questions/C5064FC05C3ACEE6E3EE139C7EC241F5BB5A09C3B545EA9C99FEA36F1B685ADD"></a>**What should CheckExitCode do when failed is 1?**
  `CheckExitCode(false, false, 1, 0, 1, false)` returned `1`. Based on ["exit codes", row 8](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/8).

**Discovered limits**

Trulic found these limits in the current code. The author does not require them.

- Every result is at most 1.
- Every result is at least 0.

_Proven for every input that the rule accepts, and checked by running 200 inputs. This does not show that any input reaches 1 or 0._

**Evidence:** 16 outcomes · 16 by rows · CC 7

**Mutation:** 12 changes · 10 caught by examples · 2 proved equivalent

- `(unverified: Integer, refused: Integer) -> (refused: Integer, unverified: Integer)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 6](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/6), `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 8](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/8)
- `if (hasSourceErrors || hasSelectionError || failed > 0 || unverified > 0) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 3](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/3), `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 4](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/4), `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 5](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/5), `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 6](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/6)
- `|| -> &&` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 3](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/3), `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 4](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/4), `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 5](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/5), `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 6](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/6)
- `|| -> &&` (occurrence 2) caught by `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 3](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/3), `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 4](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/4), `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 5](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/5)
- `|| -> &&` (occurrence 3) caught by `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 3](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/3), `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 4](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/4)
- `> -> >=` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 1](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/1), `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 2](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/2), `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 8](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/8)
- `> -> >=` (occurrence 2) caught by `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 1](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/1), `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 2](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/2), `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 8](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/8)
- `if (refused > 0 && failOnRefused) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 7](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/7)
- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 2](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/2), `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 8](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/8)
- `> -> >=` (occurrence 3) caught by `Trulic.Cli.CheckPolicy.CheckExitCode` ["exit codes", row 2](Trulic.Cli.CheckPolicy.md#/functions/CheckExitCode/verify/1/row/2)

<a id="/declarations/function/496e76616c69646174696f6e526561736f6e54657874"></a>

### `pure InvalidationReasonText`(kind: [CheckInvalidationKind](Trulic.Cli.CheckPolicy.md#/declarations/union/436865636b496e76616c69646174696f6e4b696e64)): `String`

Canonical author-facing phrase for a per-example reuse or invalidation reason.

**Rule:** cases of `kind`

| case | result | shown by |
|---|---|---|
| `Reused` | `"reused"` | ["every invalidation phrase", row 1](Trulic.Cli.CheckPolicy.md#/functions/InvalidationReasonText/verify/1/row/1) |
| `ChangedLogicHash` | `"changed Logic Hash"` | ["every invalidation phrase", row 2](Trulic.Cli.CheckPolicy.md#/functions/InvalidationReasonText/verify/1/row/2) |
| `EditedExample` | `"edited example"` | ["every invalidation phrase", row 3](Trulic.Cli.CheckPolicy.md#/functions/InvalidationReasonText/verify/1/row/3) |
| `ChangedSettings` | `"changed settings"` | ["every invalidation phrase", row 4](Trulic.Cli.CheckPolicy.md#/functions/InvalidationReasonText/verify/1/row/4) |
| `NewToolchain` | `"new toolchain"` | ["every invalidation phrase", row 5](Trulic.Cli.CheckPolicy.md#/functions/InvalidationReasonText/verify/1/row/5) |
| `MissingResult` | `"missing result"` | ["every invalidation phrase", row 6](Trulic.Cli.CheckPolicy.md#/functions/InvalidationReasonText/verify/1/row/6) |
| `ForcedFresh` | `"forced fresh"` | ["every invalidation phrase", row 7](Trulic.Cli.CheckPolicy.md#/functions/InvalidationReasonText/verify/1/row/7) |
| `Unknown` | `"unknown reason"` | ["every invalidation phrase", row 8](Trulic.Cli.CheckPolicy.md#/functions/InvalidationReasonText/verify/1/row/8) |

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

### `pure ClassifyGlobalInvalidation`(trust: [SnapshotTrust](Trulic.Cli.CheckPolicy.md#/declarations/union/536e617073686f745472757374), forceFresh: `Boolean`): [CheckInvalidationKind](Trulic.Cli.CheckPolicy.md#/declarations/union/436865636b496e76616c69646174696f6e4b696e64)

Classifies why an example recomputed when a run cannot reuse the prior session snapshot as a whole.

**Rule:** conditional

forceFresh is true (`forceFresh`) — shown by ["global invalidation reasons", row 1](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/1), ["global invalidation reasons", row 2](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/2):

`CheckInvalidationKind.ForcedFresh`

forceFresh is false — shown by ["global invalidation reasons", row 10](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/10), ["global invalidation reasons", row 11](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/11), ["global invalidation reasons", row 3](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/3), ["global invalidation reasons", row 4](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/4), ["global invalidation reasons", row 5](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/5), ["global invalidation reasons", row 6](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/6), ["global invalidation reasons", row 7](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/7), ["global invalidation reasons", row 8](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/8), ["global invalidation reasons", row 9](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/9):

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

- `if (forceFresh) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 1](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/1), `Trulic.Cli.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 2](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/2)
- `CheckInvalidationKind.ForcedFresh -> CheckInvalidationKind.Unknown` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 1](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/1), `Trulic.Cli.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 2](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/2)
- `CheckInvalidationKind.NewToolchain -> CheckInvalidationKind.MissingResult` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 3](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/3)
- `CheckInvalidationKind.ChangedSettings -> CheckInvalidationKind.NewToolchain` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 4](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/4)
- `CheckInvalidationKind.ChangedSettings -> CheckInvalidationKind.NewToolchain` (occurrence 2) caught by `Trulic.Cli.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 5](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/5)
- `CheckInvalidationKind.ChangedSettings -> CheckInvalidationKind.NewToolchain` (occurrence 3) caught by `Trulic.Cli.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 6](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/6)
- `CheckInvalidationKind.MissingResult -> CheckInvalidationKind.ForcedFresh` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 7](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/7)
- `CheckInvalidationKind.Unknown -> CheckInvalidationKind.Reused` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 10](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/10), `Trulic.Cli.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 11](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/11), `Trulic.Cli.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 8](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/8), `Trulic.Cli.CheckPolicy.ClassifyGlobalInvalidation` ["global invalidation reasons", row 9](Trulic.Cli.CheckPolicy.md#/functions/ClassifyGlobalInvalidation/verify/1/row/9)

<a id="/declarations/function/436c617373696679456e747279496e76616c69646174696f6e"></a>

### `pure ClassifyEntryInvalidation`(hasPriorEntry: `Boolean`, hasPriorTargetHash: `Boolean`, targetHashChanged: `Boolean`, dependencyLogicHashChanged: `Boolean`, rowOwnHashChanged: `Boolean`, referencedExampleChanged: `Boolean`, blockRenamed: `Boolean`, priorDetailMissing: `Boolean`): [CheckInvalidationKind](Trulic.Cli.CheckPolicy.md#/declarations/union/436865636b496e76616c69646174696f6e4b696e64)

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

- `(hasPriorEntry: Boolean, hasPriorTargetHash: Boolean) -> (hasPriorTargetHash: Boolean, hasPriorEntry: Boolean)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 1](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/1), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 2](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/2), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 3](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/3), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 4](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/4), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 5](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/5), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 6](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/6)
- `(hasPriorTargetHash: Boolean, targetHashChanged: Boolean) -> (targetHashChanged: Boolean, hasPriorTargetHash: Boolean)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 13](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/13)
- `(targetHashChanged: Boolean, dependencyLogicHashChanged: Boolean) -> (dependencyLogicHashChanged: Boolean, targetHashChanged: Boolean)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 3](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/3), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 4](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/4)
- `(dependencyLogicHashChanged: Boolean, rowOwnHashChanged: Boolean) -> (rowOwnHashChanged: Boolean, dependencyLogicHashChanged: Boolean)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 10](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/10), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 4](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/4), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 5](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/5), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 9](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/9)
- `(blockRenamed: Boolean, priorDetailMissing: Boolean) -> (priorDetailMissing: Boolean, blockRenamed: Boolean)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 12](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/12), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 13](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/13), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 6](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/6)
- `if (!hasPriorEntry) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 1](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/1)
- `!hasPriorEntry -> hasPriorEntry` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 1](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/1), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 10](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/10), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 11](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/11), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 12](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/12), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 14](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/14), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 2](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/2), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 3](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/3), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 4](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/4), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 5](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/5), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 6](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/6), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 7](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/7), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 8](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/8), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 9](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/9)
- `CheckInvalidationKind.MissingResult -> CheckInvalidationKind.ForcedFresh` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 1](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/1)
- `if (hasPriorTargetHash && targetHashChanged || dependencyLogicHashChanged) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 4](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/4), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 7](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/7), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 8](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/8), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 9](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/9)
- `|| -> &&` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 4](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/4), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 7](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/7), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 8](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/8), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 9](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/9)
- `&& -> ||` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 10](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/10), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 11](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/11), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 12](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/12), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 13](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/13), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 14](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/14), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 3](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/3)
- `CheckInvalidationKind.ChangedLogicHash -> CheckInvalidationKind.EditedExample` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 4](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/4), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 7](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/7), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 8](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/8), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 9](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/9)
- `if (rowOwnHashChanged || referencedExampleChanged || blockRenamed) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 10](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/10), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 11](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/11), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 12](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/12), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 5](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/5)
- `|| -> &&` (occurrence 2) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 10](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/10), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 11](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/11), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 12](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/12), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 5](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/5)
- `|| -> &&` (occurrence 3) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 10](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/10), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 11](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/11), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 5](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/5)
- `CheckInvalidationKind.EditedExample -> CheckInvalidationKind.ChangedSettings` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 10](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/10), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 11](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/11), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 12](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/12), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 5](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/5)
- `if (!hasPriorTargetHash) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 6](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/6)
- `!hasPriorTargetHash -> hasPriorTargetHash` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 13](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/13), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 6](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/6)
- `CheckInvalidationKind.Unknown -> CheckInvalidationKind.Reused` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 2](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/2), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 3](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/3), `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 6](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/6)
- `if (priorDetailMissing) { … } -> (removed)` (occurrence 1) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 13](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/13)
- `CheckInvalidationKind.MissingResult -> CheckInvalidationKind.ForcedFresh` (occurrence 2) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 13](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/13)
- `CheckInvalidationKind.Unknown -> CheckInvalidationKind.Reused` (occurrence 2) caught by `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` ["per-entry invalidation reasons", row 14](Trulic.Cli.CheckPolicy.md#/functions/ClassifyEntryInvalidation/verify/1/row/14)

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

<a id="/declarations/union/536e617073686f745472757374"></a>

### `SnapshotTrust`

Trust state of the warm check snapshot on disk.

- **`Trusted`**
- **`Missing`**
- **`Corrupt`**
- **`PartialCoverage`**
- **`ToolchainChanged`**
- **`GlobalizationChanged`**
- **`ConfigChanged`**
- **`ExternImplChanged`**
- **`StructureUncertain`**

<a id="/declarations/union/436865636b496e76616c69646174696f6e4b696e64"></a>

### `CheckInvalidationKind`

Reason a verification example was reused or recomputed in a CLI check session.

- **`Reused`**
- **`ChangedLogicHash`**
- **`EditedExample`**
- **`ChangedSettings`**
- **`NewToolchain`**
- **`MissingResult`**
- **`ForcedFresh`**
- **`Unknown`**

## Verification work

- `Trulic.Cli.CheckPolicy.ValidateCheckOptions` arguments · routine check · reached the input budget. Population 1024 before admission. Distinct inputs 69 of 69, checked 69, excluded 0, lost 0. Evaluator calls 69. Evaluator only. Sources Example 15, Boundary 11, Draw 43. Independent draws 6. Generator 5, seed 42.
- `Trulic.Cli.CheckPolicy.CheckExitCode` arguments · routine check · reached the input budget. Distinct inputs 69 of 69, checked 69, excluded 0, lost 0. Evaluator calls 69. Evaluator only. Sources Example 8, Boundary 28, Draw 33. Independent draws 6. Generator 5, seed 42.
- `Trulic.Cli.CheckPolicy.ClassifyEntryInvalidation` arguments · routine check · reached the input budget. Population 256 before admission. Distinct inputs 69 of 69, checked 69, excluded 0, lost 0. Evaluator calls 69. Evaluator only. Sources Example 14, Boundary 9, Draw 49. Independent draws 6. Generator 5, seed 42.
- `Trulic.Cli.CheckPolicy.MustWiden` arguments · routine check · checked the full admitted domain. Population 9 before admission. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.CheckPolicy.WideningReason` arguments · routine check · checked the full admitted domain. Population 9 before admission. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.CheckPolicy.InvalidationReasonText` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Cli.CheckPolicy.ClassifyGlobalInvalidation` arguments · routine check · checked the full admitted domain. Population 18 before admission. Distinct inputs 18 of 18, checked 18, excluded 0, lost 0. Evaluator calls 18. Evaluator only. Sources Example 11, Enumeration 17, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 7, failures 0, unresolved 3.
- Inputs from the budget 251. Evaluator calls 251, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 103 outcomes · 103 by rows · CC 59

**Mutation:** 79 changes · 75 caught by examples · 4 proved equivalent

## Trust

No trust entries.

