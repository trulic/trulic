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

**Evidence in this build** · source `f650773ded99`

- **Build:** passed
- **Examples:** 41 passed ([ValidateCheckOptions](Trulic.Cli.CheckPolicy.md#/declarations/function/56616c6964617465436865636b4f7074696f6e73) 15, [MustWiden](Trulic.Cli.CheckPolicy.md#/declarations/function/4d757374576964656e) 9, [WideningReason](Trulic.Cli.CheckPolicy.md#/declarations/function/576964656e696e67526561736f6e) 9, [CheckExitCode](Trulic.Cli.CheckPolicy.md#/declarations/function/436865636b45786974436f6465) 8)
- **Claims about all inputs:** none
- **Outcomes:** 65 of 65 with passing evidence (65 by examples: [ValidateCheckOptions](Trulic.Cli.CheckPolicy.md#/declarations/function/56616c6964617465436865636b4f7074696f6e73) 38, [MustWiden](Trulic.Cli.CheckPolicy.md#/declarations/function/4d757374576964656e) 2, [WideningReason](Trulic.Cli.CheckPolicy.md#/declarations/function/576964656e696e67526561736f6e) 9, [CheckExitCode](Trulic.Cli.CheckPolicy.md#/declarations/function/436865636b45786974436f6465) 16)
- **Would we notice a change?** [47 changes](Trulic.Cli.CheckPolicy.md#/evidence) · 45 detected · 2 equivalent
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

## Verification work

- `Trulic.Cli.CheckPolicy.ValidateCheckOptions` arguments · routine check · reached the input budget. Population 1024 before admission. Distinct inputs 86 of 86, checked 86, excluded 0, lost 0. Evaluator calls 86. Evaluator only. Sources Example 15, Boundary 11, Draw 61. Independent draws 8. Generator 4, seed 42.
- `Trulic.Cli.CheckPolicy.CheckExitCode` arguments · routine check · reached the input budget. Distinct inputs 86 of 86, checked 86, excluded 0, lost 0. Evaluator calls 86. Evaluator only. Sources Example 8, Boundary 28, Draw 50. Independent draws 8. Generator 4, seed 42.
- `Trulic.Cli.CheckPolicy.MustWiden` arguments · routine check · checked the full admitted domain. Population 9 before admission. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 4, seed 42.
- `Trulic.Cli.CheckPolicy.WideningReason` arguments · routine check · checked the full admitted domain. Population 9 before admission. Distinct inputs 9 of 9, checked 9, excluded 0, lost 0. Evaluator calls 9. Evaluator only. Sources Example 9, Draw 1. Independent draws 1. Generator 4, seed 42.
- Exploration · questions 4, failures 0, unresolved 2.
- Inputs from the budget 190. Evaluator calls 190, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 65 outcomes · 65 by rows · CC 34

**Mutation:** 47 changes · 45 caught by examples · 2 proved equivalent

## Trust

No trust entries.

