# Module: Trulic.Verification.ExplorationPolicy

[Source file](../../src/Trulic.Verification/ExplorationPolicy.trulic)

_Project: `src/Trulic.Verification`_

## Scenarios

- evidence at the limit · `AfterTraversal` · verified
- two complete observations · `CompareCalls` · verified
- a partial observation cannot establish a difference · `CompareCalls` · verified

**Evidence in this build** · source `326333275f58`

- **Build:** passed
- **Examples:** 10 passed ([AfterTraversal](Trulic.Verification.ExplorationPolicy.md#/declarations/function/416674657254726176657273616c) 5, [CompareCalls](Trulic.Verification.ExplorationPolicy.md#/declarations/function/436f6d7061726543616c6c73) 5)
- **Forall claims:** none
- **Outcomes:** 16 of 16 with passing evidence (16 by examples: [AfterTraversal](Trulic.Verification.ExplorationPolicy.md#/declarations/function/416674657254726176657273616c) 8, [CompareCalls](Trulic.Verification.ExplorationPolicy.md#/declarations/function/436f6d7061726543616c6c73) 8)
- **Mutations:** [24 variants](Trulic.Verification.ExplorationPolicy.md#/evidence) · 24 detected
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

<a id="/declarations/function/436f6d7061726543616c6c73"></a>

### `pure CompareCalls`(lost: `Boolean`, refused: `Boolean`, different: `Boolean`, defect: `Boolean`): [ComparisonState](Trulic.Verification.ExplorationPolicy.md#/declarations/enum/436f6d70617269736f6e5374617465)

Agreement about a defect still gives the author a failure to correct.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (lost) {
        return ComparisonState.ResourceLimit
    }
    if (refused) {
        return ComparisonState.Refused
    }
    if (different) {
        return ComparisonState.Disagreement
    }
    return defect ? ComparisonState.SharedDefect : ComparisonState.Agreement
}
```

</details>

**Verified behaviors:**

- **two complete observations** _[verified]_ — listed examples checked
  - <a id="/functions/CompareCalls/verify/1/row/1"></a>`(lost: false, refused: false, different: false, defect: false)` == ComparisonState.Agreement _[verified]_ — returned a value
  - <a id="/functions/CompareCalls/verify/1/row/2"></a>`(lost: false, refused: false, different: false, defect: true)` == ComparisonState.SharedDefect _[verified]_ — returned a value
  - <a id="/functions/CompareCalls/verify/1/row/3"></a>`(lost: false, refused: false, different: true, defect: true)` == ComparisonState.Disagreement _[verified]_ — returned a value
- **a partial observation cannot establish a difference** _[verified]_ — listed examples checked
  - <a id="/functions/CompareCalls/verify/2/row/1"></a>`(lost: false, refused: true, different: true, defect: true)` == ComparisonState.Refused _[verified]_ — returned a value
  - <a id="/functions/CompareCalls/verify/2/row/2"></a>`(lost: true, refused: true, different: true, defect: true)` == ComparisonState.ResourceLimit _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 5

**Mutation:** 12 variants · 12 by rows

- `(lost: Boolean, refused: Boolean) -> (refused: Boolean, lost: Boolean)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.CompareCalls` ["a partial observation cannot establish a difference", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/CompareCalls/verify/2/row/1)
- `(refused: Boolean, different: Boolean) -> (different: Boolean, refused: Boolean)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.CompareCalls` ["two complete observations", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/CompareCalls/verify/1/row/3)
- `(different: Boolean, defect: Boolean) -> (defect: Boolean, different: Boolean)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.CompareCalls` ["two complete observations", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/CompareCalls/verify/1/row/2)
- `if (lost) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.CompareCalls` ["a partial observation cannot establish a difference", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/CompareCalls/verify/2/row/2)
- `ComparisonState.ResourceLimit -> ComparisonState.Agreement` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.CompareCalls` ["a partial observation cannot establish a difference", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/CompareCalls/verify/2/row/2)
- `if (refused) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.CompareCalls` ["a partial observation cannot establish a difference", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/CompareCalls/verify/2/row/1)
- `ComparisonState.Refused -> ComparisonState.ResourceLimit` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.CompareCalls` ["a partial observation cannot establish a difference", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/CompareCalls/verify/2/row/1)
- `if (different) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.CompareCalls` ["two complete observations", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/CompareCalls/verify/1/row/3)
- `ComparisonState.Disagreement -> ComparisonState.SharedDefect` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.CompareCalls` ["two complete observations", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/CompareCalls/verify/1/row/3)
- `defect ? … -> !defect ? …` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.CompareCalls` ["two complete observations", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/CompareCalls/verify/1/row/1), `Trulic.Verification.ExplorationPolicy.CompareCalls` ["two complete observations", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/CompareCalls/verify/1/row/2)
- `ComparisonState.SharedDefect -> ComparisonState.Refused` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.CompareCalls` ["two complete observations", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/CompareCalls/verify/1/row/2)
- `ComparisonState.Agreement -> ComparisonState.Disagreement` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.CompareCalls` ["two complete observations", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/CompareCalls/verify/1/row/1)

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

<a id="/declarations/enum/436f6d70617269736f6e5374617465"></a>

### `ComparisonState`

| Member | Value | Wire string |
|---|---|---|
| `Agreement` | 0 | `Agreement` |
| `Disagreement` | 1 | `Disagreement` |
| `SharedDefect` | 2 | `SharedDefect` |
| `Refused` | 3 | `Refused` |
| `ResourceLimit` | 4 | `ResourceLimit` |

<a id="/evidence"></a>

## Module evidence

**Evidence:** 16 outcomes · 16 by rows · CC 10

**Mutation:** 24 variants · 24 by rows

## Trust

No trust entries.

