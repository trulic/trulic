# Module: Trulic.Lsp.ProgressPolicy

[Source file](../../src/Trulic.Lsp/ProgressPolicy.trulic)

_Project: `src/Trulic.Lsp`_

## Rationale

> When the language server trusts a running build's mutation progress
> snapshot. The editor's progress and the "measuring now" hover call the
> function generated from this module.

## Scenarios

- process and age · `MutationProgressIsLive` · verified
- show changes once · `Refresh` · verified

**Evidence in this build** · source `9d0c53cd7780`

- **Build:** passed
- **Examples:** 9 passed ([MutationProgressIsLive](Trulic.Lsp.ProgressPolicy.md#/declarations/function/4d75746174696f6e50726f677265737349734c697665) 4, [Refresh](Trulic.Lsp.ProgressPolicy.md#/declarations/function/52656672657368) 5)
- **Claims about all inputs:** none
- **Outcomes:** 6 of 6 with passing evidence (6 by examples: [Refresh](Trulic.Lsp.ProgressPolicy.md#/declarations/function/52656672657368) 6)
- **Would we notice a change?** [12 changes](Trulic.Lsp.ProgressPolicy.md#/evidence) · 12 detected
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/4d75746174696f6e50726f677265737349734c697665"></a>

### `pure MutationProgressIsLive`(processRunning: `Boolean`, secondsSinceUpdate: `Integer`): `Boolean`

Whether a build's mutation progress snapshot still describes a running
build. The build rewrites it at least every 5 seconds, so a snapshot
30 seconds old, or one whose process is gone, is left from a build
that crashed or was killed.

**Rule:** `processRunning && secondsSinceUpdate <= 30`

**Verified behaviors:**

- **process and age** _[verified]_ — listed examples checked
  - <a id="/functions/MutationProgressIsLive/verify/1/row/1"></a>`(processRunning: true, secondsSinceUpdate: 0)` == true _[verified]_ — returned a value
  - <a id="/functions/MutationProgressIsLive/verify/1/row/2"></a>`(processRunning: true, secondsSinceUpdate: 30)` == true _[verified]_ — returned a value
  - <a id="/functions/MutationProgressIsLive/verify/1/row/3"></a>`(processRunning: true, secondsSinceUpdate: 31)` == false _[verified]_ — returned a value
  - <a id="/functions/MutationProgressIsLive/verify/1/row/4"></a>`(processRunning: false, secondsSinceUpdate: 0)` == false _[verified]_ — returned a value

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/4d75746174696f6e50726f677265737349734c697665/questions/2DCC7E472205FDAB13CB55073357B716ABDFE391CA6F5000483C1049368AD88E"></a>**Should MutationProgressIsLive return a value when secondsSinceUpdate is -1?**
  `MutationProgressIsLive(true, -1)` returned `true`. Based on ["process and age", row 1](Trulic.Lsp.ProgressPolicy.md#/functions/MutationProgressIsLive/verify/1/row/1).
- <a id="/declarations/function/4d75746174696f6e50726f677265737349734c697665/questions/93292AE313A2BD088045AB5BA191A5886700D6E9BBA4B955A4F5A3CA82D956C2"></a>**What should MutationProgressIsLive do when secondsSinceUpdate is 1?**
  `MutationProgressIsLive(true, 1)` returned `true`. Based on ["process and age", row 1](Trulic.Lsp.ProgressPolicy.md#/functions/MutationProgressIsLive/verify/1/row/1).
- <a id="/declarations/function/4d75746174696f6e50726f677265737349734c697665/questions/FB3C9174383BD6F81F89D9A8027801BC48DCD2D0C12970C5C96C42F91B334F2B"></a>**What should MutationProgressIsLive do when secondsSinceUpdate is 29?**
  `MutationProgressIsLive(true, 29)` returned `true`. Based on ["process and age", row 1](Trulic.Lsp.ProgressPolicy.md#/functions/MutationProgressIsLive/verify/1/row/1).

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 2 changes · 2 caught by examples

- `&& -> ||` (occurrence 1) caught by `Trulic.Lsp.ProgressPolicy.MutationProgressIsLive` ["process and age", row 3](Trulic.Lsp.ProgressPolicy.md#/functions/MutationProgressIsLive/verify/1/row/3), `Trulic.Lsp.ProgressPolicy.MutationProgressIsLive` ["process and age", row 4](Trulic.Lsp.ProgressPolicy.md#/functions/MutationProgressIsLive/verify/1/row/4)
- `<= -> <` (occurrence 1) caught by `Trulic.Lsp.ProgressPolicy.MutationProgressIsLive` ["process and age", row 2](Trulic.Lsp.ProgressPolicy.md#/functions/MutationProgressIsLive/verify/1/row/2)

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/50726f6772657373416374696f6e"></a>

### `private enum ProgressAction`

| Member | Value | Wire string |
|---|---|---|
| `NoOp` | 0 | `NoOp` |
| `Begin` | 1 | `Begin` |
| `Report` | 2 | `Report` |
| `End` | 3 | `End` |

<a id="/declarations/function/52656672657368"></a>

### `private pure Refresh`(shown: `Option<String>`, message: `Option<String>`): [ProgressAction](Trulic.Lsp.ProgressPolicy.md#/declarations/enum/50726f6772657373416374696f6e)

A repeated snapshot keeps the current progress notification.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (shown == message) {
        return ProgressAction.NoOp
    }
    if (message == None) {
        return ProgressAction.End
    }
    return shown == None ? ProgressAction.Begin : ProgressAction.Report
}
```

</details>

**Verified behaviors:**

- **show changes once** _[verified]_ — listed examples checked
  - <a id="/functions/Refresh/verify/1/row/1"></a>`(shown: None, message: None)` == ProgressAction.NoOp — inferred: `None: Option<String>` _[verified]_ — returned a value
  - <a id="/functions/Refresh/verify/1/row/2"></a>`(shown: None, message: Some("1/2"))` == ProgressAction.Begin — inferred: `None: Option<String>` _[verified]_ — returned a value
  - <a id="/functions/Refresh/verify/1/row/3"></a>`(shown: Some("1/2"), message: Some("1/2"))` == ProgressAction.NoOp _[verified]_ — returned a value
  - <a id="/functions/Refresh/verify/1/row/4"></a>`(shown: Some("1/2"), message: Some("2/2"))` == ProgressAction.Report _[verified]_ — returned a value
  - <a id="/functions/Refresh/verify/1/row/5"></a>`(shown: Some("2/2"), message: None)` == ProgressAction.End — inferred: `None: Option<String>` _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 4

**Mutation:** 10 changes · 10 caught by examples

- `(shown: Option<String>, message: Option<String>) -> (message: Option<String>, shown: Option<String>)` (occurrence 1) caught by `Trulic.Lsp.ProgressPolicy.Refresh` ["show changes once", row 2](Trulic.Lsp.ProgressPolicy.md#/functions/Refresh/verify/1/row/2), `Trulic.Lsp.ProgressPolicy.Refresh` ["show changes once", row 5](Trulic.Lsp.ProgressPolicy.md#/functions/Refresh/verify/1/row/5)
- `if (shown == message) { … } -> (removed)` (occurrence 1) caught by `Trulic.Lsp.ProgressPolicy.Refresh` ["show changes once", row 1](Trulic.Lsp.ProgressPolicy.md#/functions/Refresh/verify/1/row/1), `Trulic.Lsp.ProgressPolicy.Refresh` ["show changes once", row 3](Trulic.Lsp.ProgressPolicy.md#/functions/Refresh/verify/1/row/3)
- `== -> !=` (occurrence 1) caught by `Trulic.Lsp.ProgressPolicy.Refresh` ["show changes once", row 1](Trulic.Lsp.ProgressPolicy.md#/functions/Refresh/verify/1/row/1), `Trulic.Lsp.ProgressPolicy.Refresh` ["show changes once", row 2](Trulic.Lsp.ProgressPolicy.md#/functions/Refresh/verify/1/row/2), `Trulic.Lsp.ProgressPolicy.Refresh` ["show changes once", row 3](Trulic.Lsp.ProgressPolicy.md#/functions/Refresh/verify/1/row/3), `Trulic.Lsp.ProgressPolicy.Refresh` ["show changes once", row 4](Trulic.Lsp.ProgressPolicy.md#/functions/Refresh/verify/1/row/4), `Trulic.Lsp.ProgressPolicy.Refresh` ["show changes once", row 5](Trulic.Lsp.ProgressPolicy.md#/functions/Refresh/verify/1/row/5)
- `ProgressAction.NoOp -> ProgressAction.Begin` (occurrence 1) caught by `Trulic.Lsp.ProgressPolicy.Refresh` ["show changes once", row 1](Trulic.Lsp.ProgressPolicy.md#/functions/Refresh/verify/1/row/1), `Trulic.Lsp.ProgressPolicy.Refresh` ["show changes once", row 3](Trulic.Lsp.ProgressPolicy.md#/functions/Refresh/verify/1/row/3)
- `if (message == None) { … } -> (removed)` (occurrence 1) caught by `Trulic.Lsp.ProgressPolicy.Refresh` ["show changes once", row 5](Trulic.Lsp.ProgressPolicy.md#/functions/Refresh/verify/1/row/5)
- `== -> !=` (occurrence 2) caught by `Trulic.Lsp.ProgressPolicy.Refresh` ["show changes once", row 2](Trulic.Lsp.ProgressPolicy.md#/functions/Refresh/verify/1/row/2), `Trulic.Lsp.ProgressPolicy.Refresh` ["show changes once", row 4](Trulic.Lsp.ProgressPolicy.md#/functions/Refresh/verify/1/row/4), `Trulic.Lsp.ProgressPolicy.Refresh` ["show changes once", row 5](Trulic.Lsp.ProgressPolicy.md#/functions/Refresh/verify/1/row/5)
- `ProgressAction.End -> ProgressAction.NoOp` (occurrence 1) caught by `Trulic.Lsp.ProgressPolicy.Refresh` ["show changes once", row 5](Trulic.Lsp.ProgressPolicy.md#/functions/Refresh/verify/1/row/5)
- `== -> !=` (occurrence 3) caught by `Trulic.Lsp.ProgressPolicy.Refresh` ["show changes once", row 2](Trulic.Lsp.ProgressPolicy.md#/functions/Refresh/verify/1/row/2), `Trulic.Lsp.ProgressPolicy.Refresh` ["show changes once", row 4](Trulic.Lsp.ProgressPolicy.md#/functions/Refresh/verify/1/row/4)
- `ProgressAction.Begin -> ProgressAction.Report` (occurrence 1) caught by `Trulic.Lsp.ProgressPolicy.Refresh` ["show changes once", row 2](Trulic.Lsp.ProgressPolicy.md#/functions/Refresh/verify/1/row/2)
- `ProgressAction.Report -> ProgressAction.End` (occurrence 1) caught by `Trulic.Lsp.ProgressPolicy.Refresh` ["show changes once", row 4](Trulic.Lsp.ProgressPolicy.md#/functions/Refresh/verify/1/row/4)

## Verification work

- `Trulic.Lsp.ProgressPolicy.MutationProgressIsLive` arguments · routine check · reached the input budget. Distinct inputs 149 of 149, checked 149, excluded 0, lost 0. Evaluator calls 149. Evaluator only. Sources Example 4, Boundary 14, Draw 145. Independent draws 14. Generator 5, seed 42.
- `Trulic.Lsp.ProgressPolicy.Refresh` arguments · routine check · reached the input budget. Distinct inputs 149 of 149, checked 149, excluded 0, lost 0. Evaluator calls 149. Evaluator only. Sources Example 5, Boundary 5, Draw 145. Independent draws 14. Generator 5, seed 42.
- Exploration · questions 2, failures 0, unresolved 2.
- Inputs from the budget 298. Evaluator calls 298, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 6 outcomes · 6 by rows · CC 5

**Mutation:** 12 changes · 12 caught by examples

## Trust

No trust entries.

