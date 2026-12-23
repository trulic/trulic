# Module: Trulic.Verification.ExplorationPolicy

[Source file](../../src/Trulic.Verification/ExplorationPolicy.trulic)

_Project: `src/Trulic.Verification`_

## Scenarios

- evidence at the limit · `AfterTraversal` · verified

**Evidence in this build** · source `c3d30f018bd7`

- **Build:** passed
- **Examples:** 5 passed ([AfterTraversal](Trulic.Verification.ExplorationPolicy.md#/declarations/function/416674657254726176657273616c) 5)
- **Forall claims:** none
- **Outcomes:** 8 of 8 with passing evidence (8 by examples: [AfterTraversal](Trulic.Verification.ExplorationPolicy.md#/declarations/function/416674657254726176657273616c) 8)
- **Mutations:** [12 variants](Trulic.Verification.ExplorationPolicy.md#/evidence) · 12 detected
- **Trust:** none

## Functions

<a id="/declarations/function/416674657254726176657273616c"></a>

### `pure AfterTraversal`(lost: `Boolean`, complete: `Boolean`, checkedAny: `Boolean`, atLimit: `Boolean`): [SearchStop](Trulic.Verification.ExplorationPolicy.md#/declarations/enum/53656172636853746f70)

Only a complete traversal can establish that a filter excludes every input.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (lost) {
        return SearchStop.Incomplete
    }
    if (complete) {
        return checkedAny ? SearchStop.Exhausted : SearchStop.Empty
    }
    return atLimit ? SearchStop.Budget : SearchStop.Incomplete
}
```

</details>

**Verified behaviors:**

- **evidence at the limit** _[verified]_ — listed examples checked
  - <a id="/functions/AfterTraversal/verify/1/row/1"></a>`(lost: true, complete: true, checkedAny: true, atLimit: true)` == SearchStop.Incomplete _[verified]_ — returned a value
  - <a id="/functions/AfterTraversal/verify/1/row/2"></a>`(lost: false, complete: true, checkedAny: true, atLimit: true)` == SearchStop.Exhausted _[verified]_ — returned a value
  - <a id="/functions/AfterTraversal/verify/1/row/3"></a>`(lost: false, complete: true, checkedAny: false, atLimit: true)` == SearchStop.Empty _[verified]_ — returned a value
  - <a id="/functions/AfterTraversal/verify/1/row/4"></a>`(lost: false, complete: false, checkedAny: false, atLimit: true)` == SearchStop.Budget _[verified]_ — returned a value
  - <a id="/functions/AfterTraversal/verify/1/row/5"></a>`(lost: false, complete: false, checkedAny: true, atLimit: false)` == SearchStop.Incomplete _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 5

**Mutation:** 12 variants · 12 by rows

- `(lost: Boolean, complete: Boolean) -> (complete: Boolean, lost: Boolean)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.AfterTraversal` ["evidence at the limit", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/AfterTraversal/verify/1/row/2), `Trulic.Verification.ExplorationPolicy.AfterTraversal` ["evidence at the limit", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/AfterTraversal/verify/1/row/3)
- `(complete: Boolean, checkedAny: Boolean) -> (checkedAny: Boolean, complete: Boolean)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.AfterTraversal` ["evidence at the limit", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/AfterTraversal/verify/1/row/3), `Trulic.Verification.ExplorationPolicy.AfterTraversal` ["evidence at the limit", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/AfterTraversal/verify/1/row/5)
- `(checkedAny: Boolean, atLimit: Boolean) -> (atLimit: Boolean, checkedAny: Boolean)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.AfterTraversal` ["evidence at the limit", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/AfterTraversal/verify/1/row/3), `Trulic.Verification.ExplorationPolicy.AfterTraversal` ["evidence at the limit", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/AfterTraversal/verify/1/row/4), `Trulic.Verification.ExplorationPolicy.AfterTraversal` ["evidence at the limit", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/AfterTraversal/verify/1/row/5)
- `if (lost) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.AfterTraversal` ["evidence at the limit", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/AfterTraversal/verify/1/row/1)
- `SearchStop.Incomplete -> SearchStop.Distinguished` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.AfterTraversal` ["evidence at the limit", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/AfterTraversal/verify/1/row/1)
- `if (complete) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.AfterTraversal` ["evidence at the limit", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/AfterTraversal/verify/1/row/2), `Trulic.Verification.ExplorationPolicy.AfterTraversal` ["evidence at the limit", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/AfterTraversal/verify/1/row/3)
- `checkedAny ? … -> !checkedAny ? …` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.AfterTraversal` ["evidence at the limit", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/AfterTraversal/verify/1/row/2), `Trulic.Verification.ExplorationPolicy.AfterTraversal` ["evidence at the limit", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/AfterTraversal/verify/1/row/3)
- `SearchStop.Exhausted -> SearchStop.Empty` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.AfterTraversal` ["evidence at the limit", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/AfterTraversal/verify/1/row/2)
- `SearchStop.Empty -> SearchStop.Incomplete` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.AfterTraversal` ["evidence at the limit", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/AfterTraversal/verify/1/row/3)
- `atLimit ? … -> !atLimit ? …` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.AfterTraversal` ["evidence at the limit", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/AfterTraversal/verify/1/row/4), `Trulic.Verification.ExplorationPolicy.AfterTraversal` ["evidence at the limit", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/AfterTraversal/verify/1/row/5)
- `SearchStop.Budget -> SearchStop.Exhausted` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.AfterTraversal` ["evidence at the limit", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/AfterTraversal/verify/1/row/4)
- `SearchStop.Incomplete -> SearchStop.Distinguished` (occurrence 2) caught by `Trulic.Verification.ExplorationPolicy.AfterTraversal` ["evidence at the limit", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/AfterTraversal/verify/1/row/5)

## Enums

<a id="/declarations/enum/53656172636853746f70"></a>

### `SearchStop`

Why a search stopped. An exhausted search can include a failed assertion.

| Member | Value | Wire string |
|---|---|---|
| `Unavailable` | 0 | `Unavailable` |
| `Budget` | 1 | `Budget` |
| `Exhausted` | 2 | `Exhausted` |
| `Empty` | 3 | `Empty` |
| `Incomplete` | 4 | `Incomplete` |
| `Distinguished` | 5 | `Distinguished` |
| `Equivalent` | 6 | `Equivalent` |

<a id="/evidence"></a>

## Module evidence

**Evidence:** 8 outcomes · 8 by rows · CC 5

**Mutation:** 12 variants · 12 by rows

## Trust

No trust entries.

