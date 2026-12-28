# Module: Trulic.Verification.DecisionPolicy

[Source file](../../src/Trulic.Verification/DecisionPolicy.trulic)

_Project: `src/Trulic.Verification`_

## Scenarios

- Review precedence · `Status` · verified

**Evidence in this build** · source `f650773ded99`

- **Build:** passed
- **Examples:** 4 passed ([Status](Trulic.Verification.DecisionPolicy.md#/declarations/function/537461747573) 4)
- **Claims about all inputs:** none
- **Outcomes:** 4 of 4 with passing evidence (4 by examples: [Status](Trulic.Verification.DecisionPolicy.md#/declarations/function/537461747573) 4)
- **Would we notice a change?** [6 changes](Trulic.Verification.DecisionPolicy.md#/evidence) · 6 detected
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/537461747573"></a>

### `pure Status`(changed: `Boolean`, unavailable: `Boolean`): [ReviewStatus](Trulic.Verification.DecisionPolicy.md#/declarations/union/526576696577537461747573)

A known difference still needs review when another target lacks evidence.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (changed) {
        return ReviewStatus.NeedsReview
    }
    if (unavailable) {
        return ReviewStatus.Unconfirmed
    }
    return ReviewStatus.Current
}
```

</details>

**Verified behaviors:**

- **Review precedence** _[verified]_ — listed examples checked
  - <a id="/functions/Status/verify/1/row/1"></a>`(changed: true, unavailable: true)` == ReviewStatus.NeedsReview _[verified]_ — returned a value
  - <a id="/functions/Status/verify/1/row/2"></a>`(changed: true, unavailable: false)` == ReviewStatus.NeedsReview _[verified]_ — returned a value
  - <a id="/functions/Status/verify/1/row/3"></a>`(changed: false, unavailable: true)` == ReviewStatus.Unconfirmed _[verified]_ — returned a value
  - <a id="/functions/Status/verify/1/row/4"></a>`(changed: false, unavailable: false)` == ReviewStatus.Current _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 6 changes · 6 caught by examples

- `(changed: Boolean, unavailable: Boolean) -> (unavailable: Boolean, changed: Boolean)` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.Status` ["Review precedence", row 2](Trulic.Verification.DecisionPolicy.md#/functions/Status/verify/1/row/2), `Trulic.Verification.DecisionPolicy.Status` ["Review precedence", row 3](Trulic.Verification.DecisionPolicy.md#/functions/Status/verify/1/row/3)
- `if (changed) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.Status` ["Review precedence", row 1](Trulic.Verification.DecisionPolicy.md#/functions/Status/verify/1/row/1), `Trulic.Verification.DecisionPolicy.Status` ["Review precedence", row 2](Trulic.Verification.DecisionPolicy.md#/functions/Status/verify/1/row/2)
- `ReviewStatus.NeedsReview -> ReviewStatus.Current` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.Status` ["Review precedence", row 1](Trulic.Verification.DecisionPolicy.md#/functions/Status/verify/1/row/1), `Trulic.Verification.DecisionPolicy.Status` ["Review precedence", row 2](Trulic.Verification.DecisionPolicy.md#/functions/Status/verify/1/row/2)
- `if (unavailable) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.Status` ["Review precedence", row 3](Trulic.Verification.DecisionPolicy.md#/functions/Status/verify/1/row/3)
- `ReviewStatus.Unconfirmed -> ReviewStatus.NeedsReview` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.Status` ["Review precedence", row 3](Trulic.Verification.DecisionPolicy.md#/functions/Status/verify/1/row/3)
- `ReviewStatus.Current -> ReviewStatus.Unconfirmed` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.Status` ["Review precedence", row 4](Trulic.Verification.DecisionPolicy.md#/functions/Status/verify/1/row/4)

## Unions

<a id="/declarations/union/526576696577537461747573"></a>

### `ReviewStatus`

- **`Current`**
- **`Unconfirmed`**
- **`NeedsReview`**

## Verification work

- `Trulic.Verification.DecisionPolicy.Status` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 4, seed 42.
- Exploration · questions 1, failures 0, unresolved 0.
- Inputs from the budget 4. Evaluator calls 4, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 6 changes · 6 caught by examples

## Trust

No trust entries.

