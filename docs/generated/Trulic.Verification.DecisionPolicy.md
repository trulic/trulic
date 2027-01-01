# Module: Trulic.Verification.DecisionPolicy

[Source file](../../src/Trulic.Verification/DecisionPolicy.trulic)

_Project: `src/Trulic.Verification`_

## Scenarios

- Review precedence · `Status` · verified
- Approval of one example · `Approval` · verified
- Review one target · `CanReview` · verified
- The decision no longer covers the target · `PendingChange` · verified
- Try the side that separates two policies first · `FirstOffset` · verified

**Evidence in this build** · source `1fbf63ef6660`

- **Build:** passed
- **Examples:** 30 passed ([Status](Trulic.Verification.DecisionPolicy.md#/declarations/function/537461747573) 4, [Approval](Trulic.Verification.DecisionPolicy.md#/declarations/function/417070726f76616c) 8, [CanReview](Trulic.Verification.DecisionPolicy.md#/declarations/function/43616e526576696577) 8, [PendingChange](Trulic.Verification.DecisionPolicy.md#/declarations/function/50656e64696e674368616e6765) 4, [FirstOffset](Trulic.Verification.DecisionPolicy.md#/declarations/function/46697273744f6666736574) 6)
- **Claims about all inputs:** none
- **Outcomes:** 17 of 17 with passing evidence (17 by examples: [Status](Trulic.Verification.DecisionPolicy.md#/declarations/function/537461747573) 4, [Approval](Trulic.Verification.DecisionPolicy.md#/declarations/function/417070726f76616c) 6, [PendingChange](Trulic.Verification.DecisionPolicy.md#/declarations/function/50656e64696e674368616e6765) 4, [FirstOffset](Trulic.Verification.DecisionPolicy.md#/declarations/function/46697273744f6666736574) 3)
- **Would we notice a change?** [26 changes](Trulic.Verification.DecisionPolicy.md#/evidence) · 25 detected · 1 equivalent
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

<a id="/declarations/function/417070726f76616c"></a>

### `pure Approval`(approved: `Boolean`, changed: `Boolean`, unavailable: `Boolean`): [ApprovalStatus](Trulic.Verification.DecisionPolicy.md#/declarations/union/417070726f76616c537461747573)

An approval covers one example. A change to the decision's answer does not count as a change here.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (!approved) {
        return ApprovalStatus.NotApproved
    }
    if (changed) {
        return ApprovalStatus.Lost
    }
    return unavailable ? ApprovalStatus.Unconfirmed : ApprovalStatus.Approved
}
```

</details>

**Verified behaviors:**

- **Approval of one example** _[verified]_ — listed examples checked
  - <a id="/functions/Approval/verify/1/row/1"></a>`(approved: false, changed: false, unavailable: false)` == ApprovalStatus.NotApproved _[verified]_ — returned a value
  - <a id="/functions/Approval/verify/1/row/2"></a>`(approved: false, changed: false, unavailable: true)` == ApprovalStatus.NotApproved _[verified]_ — returned a value
  - <a id="/functions/Approval/verify/1/row/3"></a>`(approved: false, changed: true, unavailable: false)` == ApprovalStatus.NotApproved _[verified]_ — returned a value
  - <a id="/functions/Approval/verify/1/row/4"></a>`(approved: false, changed: true, unavailable: true)` == ApprovalStatus.NotApproved _[verified]_ — returned a value
  - <a id="/functions/Approval/verify/1/row/5"></a>`(approved: true, changed: true, unavailable: false)` == ApprovalStatus.Lost _[verified]_ — returned a value
  - <a id="/functions/Approval/verify/1/row/6"></a>`(approved: true, changed: true, unavailable: true)` == ApprovalStatus.Lost _[verified]_ — returned a value
  - <a id="/functions/Approval/verify/1/row/7"></a>`(approved: true, changed: false, unavailable: true)` == ApprovalStatus.Unconfirmed _[verified]_ — returned a value
  - <a id="/functions/Approval/verify/1/row/8"></a>`(approved: true, changed: false, unavailable: false)` == ApprovalStatus.Approved _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 4

**Mutation:** 10 changes · 10 caught by examples

- `(approved: Boolean, changed: Boolean) -> (changed: Boolean, approved: Boolean)` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 3](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/3), `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 4](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/4), `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 7](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/7), `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 8](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/8)
- `(changed: Boolean, unavailable: Boolean) -> (unavailable: Boolean, changed: Boolean)` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 5](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/5), `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 7](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/7)
- `if (!approved) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 1](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/1), `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 2](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/2), `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 3](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/3), `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 4](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/4)
- `!approved -> approved` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 1](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/1), `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 2](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/2), `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 3](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/3), `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 4](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/4), `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 5](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/5), `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 6](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/6), `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 7](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/7), `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 8](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/8)
- `ApprovalStatus.NotApproved -> ApprovalStatus.Lost` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 1](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/1), `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 2](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/2), `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 3](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/3), `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 4](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/4)
- `if (changed) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 5](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/5), `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 6](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/6)
- `ApprovalStatus.Lost -> ApprovalStatus.Unconfirmed` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 5](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/5), `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 6](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/6)
- `unavailable ? … -> !unavailable ? …` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 7](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/7), `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 8](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/8)
- `ApprovalStatus.Unconfirmed -> ApprovalStatus.Approved` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 7](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/7)
- `ApprovalStatus.Approved -> ApprovalStatus.NotApproved` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.Approval` ["Approval of one example", row 8](Trulic.Verification.DecisionPolicy.md#/functions/Approval/verify/1/row/8)

<a id="/declarations/function/43616e526576696577"></a>

### `pure CanReview`(complete: `Boolean`, ambiguous: `Boolean`, failed: `Boolean`): `Boolean`

Approval needs a unique target and all its evidence, even when CI suppresses a warning.

**Rule:** `complete && !ambiguous && !failed`

**Verified behaviors:**

- **Review one target** _[verified]_ — listed examples checked
  - <a id="/functions/CanReview/verify/1/row/1"></a>`(complete: true, ambiguous: false, failed: false)` == true _[verified]_ — returned a value
  - <a id="/functions/CanReview/verify/1/row/2"></a>`(complete: true, ambiguous: true, failed: false)` == false _[verified]_ — returned a value
  - <a id="/functions/CanReview/verify/1/row/3"></a>`(complete: true, ambiguous: false, failed: true)` == false _[verified]_ — returned a value
  - `(complete: true, ambiguous: true, failed: true)` == false _[verified]_ — returned a value
  - <a id="/functions/CanReview/verify/1/row/5"></a>`(complete: false, ambiguous: false, failed: false)` == false _[verified]_ — returned a value
  - <a id="/functions/CanReview/verify/1/row/6"></a>`(complete: false, ambiguous: true, failed: false)` == false _[verified]_ — returned a value
  - `(complete: false, ambiguous: false, failed: true)` == false _[verified]_ — returned a value
  - `(complete: false, ambiguous: true, failed: true)` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 6 changes · 5 caught by examples · 1 proved equivalent

- `(complete: Boolean, ambiguous: Boolean) -> (ambiguous: Boolean, complete: Boolean)` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.CanReview` ["Review one target", row 1](Trulic.Verification.DecisionPolicy.md#/functions/CanReview/verify/1/row/1), `Trulic.Verification.DecisionPolicy.CanReview` ["Review one target", row 6](Trulic.Verification.DecisionPolicy.md#/functions/CanReview/verify/1/row/6)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.CanReview` ["Review one target", row 2](Trulic.Verification.DecisionPolicy.md#/functions/CanReview/verify/1/row/2), `Trulic.Verification.DecisionPolicy.CanReview` ["Review one target", row 3](Trulic.Verification.DecisionPolicy.md#/functions/CanReview/verify/1/row/3), `Trulic.Verification.DecisionPolicy.CanReview` ["Review one target", row 5](Trulic.Verification.DecisionPolicy.md#/functions/CanReview/verify/1/row/5), `Trulic.Verification.DecisionPolicy.CanReview` ["Review one target", row 6](Trulic.Verification.DecisionPolicy.md#/functions/CanReview/verify/1/row/6)
- `&& -> ||` (occurrence 2) caught by `Trulic.Verification.DecisionPolicy.CanReview` ["Review one target", row 2](Trulic.Verification.DecisionPolicy.md#/functions/CanReview/verify/1/row/2), `Trulic.Verification.DecisionPolicy.CanReview` ["Review one target", row 5](Trulic.Verification.DecisionPolicy.md#/functions/CanReview/verify/1/row/5)
- `!ambiguous -> ambiguous` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.CanReview` ["Review one target", row 1](Trulic.Verification.DecisionPolicy.md#/functions/CanReview/verify/1/row/1), `Trulic.Verification.DecisionPolicy.CanReview` ["Review one target", row 2](Trulic.Verification.DecisionPolicy.md#/functions/CanReview/verify/1/row/2)
- `!failed -> failed` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.CanReview` ["Review one target", row 1](Trulic.Verification.DecisionPolicy.md#/functions/CanReview/verify/1/row/1), `Trulic.Verification.DecisionPolicy.CanReview` ["Review one target", row 3](Trulic.Verification.DecisionPolicy.md#/functions/CanReview/verify/1/row/3)

<a id="/declarations/function/50656e64696e674368616e6765"></a>

### `pure PendingChange`(exists: `Boolean`, settled: `Boolean`): `String`

A review stays on file until the reviewer acknowledges the change.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| exists is false (`!exists`) | `"Removal"` | ["The decision no longer covers the target", row 1](Trulic.Verification.DecisionPolicy.md#/functions/PendingChange/verify/1/row/1), ["The decision no longer covers the target", row 2](Trulic.Verification.DecisionPolicy.md#/functions/PendingChange/verify/1/row/2) |
| exists is true | `settled ? "Detachment" : "Reopening"` | ["The decision no longer covers the target", row 3](Trulic.Verification.DecisionPolicy.md#/functions/PendingChange/verify/1/row/3), ["The decision no longer covers the target", row 4](Trulic.Verification.DecisionPolicy.md#/functions/PendingChange/verify/1/row/4) |

**Verified behaviors:**

- **The decision no longer covers the target** _[verified]_ — listed examples checked
  - <a id="/functions/PendingChange/verify/1/row/1"></a>`(exists: false, settled: false)` == "Removal" _[verified]_ — returned `"Removal"`
  - <a id="/functions/PendingChange/verify/1/row/2"></a>`(exists: false, settled: true)` == "Removal" _[verified]_ — returned `"Removal"`
  - <a id="/functions/PendingChange/verify/1/row/3"></a>`(exists: true, settled: false)` == "Reopening" _[verified]_ — returned a value
  - <a id="/functions/PendingChange/verify/1/row/4"></a>`(exists: true, settled: true)` == "Detachment" _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 4 changes · 4 caught by examples

- `(exists: Boolean, settled: Boolean) -> (settled: Boolean, exists: Boolean)` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.PendingChange` ["The decision no longer covers the target", row 2](Trulic.Verification.DecisionPolicy.md#/functions/PendingChange/verify/1/row/2), `Trulic.Verification.DecisionPolicy.PendingChange` ["The decision no longer covers the target", row 3](Trulic.Verification.DecisionPolicy.md#/functions/PendingChange/verify/1/row/3)
- `if (!exists) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.PendingChange` ["The decision no longer covers the target", row 1](Trulic.Verification.DecisionPolicy.md#/functions/PendingChange/verify/1/row/1), `Trulic.Verification.DecisionPolicy.PendingChange` ["The decision no longer covers the target", row 2](Trulic.Verification.DecisionPolicy.md#/functions/PendingChange/verify/1/row/2)
- `!exists -> exists` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.PendingChange` ["The decision no longer covers the target", row 1](Trulic.Verification.DecisionPolicy.md#/functions/PendingChange/verify/1/row/1), `Trulic.Verification.DecisionPolicy.PendingChange` ["The decision no longer covers the target", row 2](Trulic.Verification.DecisionPolicy.md#/functions/PendingChange/verify/1/row/2), `Trulic.Verification.DecisionPolicy.PendingChange` ["The decision no longer covers the target", row 3](Trulic.Verification.DecisionPolicy.md#/functions/PendingChange/verify/1/row/3), `Trulic.Verification.DecisionPolicy.PendingChange` ["The decision no longer covers the target", row 4](Trulic.Verification.DecisionPolicy.md#/functions/PendingChange/verify/1/row/4)
- `settled ? … -> !settled ? …` (occurrence 1) caught by `Trulic.Verification.DecisionPolicy.PendingChange` ["The decision no longer covers the target", row 3](Trulic.Verification.DecisionPolicy.md#/functions/PendingChange/verify/1/row/3), `Trulic.Verification.DecisionPolicy.PendingChange` ["The decision no longer covers the target", row 4](Trulic.Verification.DecisionPolicy.md#/functions/PendingChange/verify/1/row/4)

<a id="/declarations/function/46697273744f6666736574"></a>

### `pure FirstOffset`(comparison: `String`): `Integer`

Exact and minimum agree at the limit. Strict and inclusive differ there.

**Rule:** cases of `comparison`

| case | result | shown by |
|---|---|---|
| `"=="` | `1` | ["Try the side that separates two policies first", row 1](Trulic.Verification.DecisionPolicy.md#/functions/FirstOffset/verify/1/row/1) |
| `"!="` | `1` | ["Try the side that separates two policies first", row 2](Trulic.Verification.DecisionPolicy.md#/functions/FirstOffset/verify/1/row/2) |
| `_` | `0` | ["Try the side that separates two policies first", row 3](Trulic.Verification.DecisionPolicy.md#/functions/FirstOffset/verify/1/row/3), ["Try the side that separates two policies first", row 4](Trulic.Verification.DecisionPolicy.md#/functions/FirstOffset/verify/1/row/4), ["Try the side that separates two policies first", row 5](Trulic.Verification.DecisionPolicy.md#/functions/FirstOffset/verify/1/row/5), ["Try the side that separates two policies first", row 6](Trulic.Verification.DecisionPolicy.md#/functions/FirstOffset/verify/1/row/6) |

**Verified behaviors:**

- **Try the side that separates two policies first** _[verified]_ — listed examples checked
  - <a id="/functions/FirstOffset/verify/1/row/1"></a>`"=="` == 1 _[verified]_ — returned `1`
  - <a id="/functions/FirstOffset/verify/1/row/2"></a>`"!="` == 1 _[verified]_ — returned `1`
  - <a id="/functions/FirstOffset/verify/1/row/3"></a>`">"` == 0 _[verified]_ — returned `0`
  - <a id="/functions/FirstOffset/verify/1/row/4"></a>`">="` == 0 _[verified]_ — returned `0`
  - <a id="/functions/FirstOffset/verify/1/row/5"></a>`"<"` == 0 _[verified]_ — returned `0`
  - <a id="/functions/FirstOffset/verify/1/row/6"></a>`"<="` == 0 _[verified]_ — returned `0`

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** No changes tested

## Unions

<a id="/declarations/union/526576696577537461747573"></a>

### `ReviewStatus`

- **`Current`**
- **`Unconfirmed`**
- **`NeedsReview`**

<a id="/declarations/union/417070726f76616c537461747573"></a>

### `ApprovalStatus`

- **`NotApproved`**
- **`Lost`**
- **`Unconfirmed`**
- **`Approved`**

## Verification work

- `Trulic.Verification.DecisionPolicy.FirstOffset` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 6, Boundary 4, Draw 12. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.DecisionPolicy.Status` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.DecisionPolicy.Approval` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.DecisionPolicy.CanReview` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.DecisionPolicy.PendingChange` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 5, failures 0, unresolved 1.
- Inputs from the budget 40. Evaluator calls 40, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 17 outcomes · 17 by rows · CC 14

**Mutation:** 26 changes · 25 caught by examples · 1 proved equivalent

## Trust

No trust entries.

