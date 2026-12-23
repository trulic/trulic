# Module: Trulic.Verification.ExplorationPolicy

[Source file](../../src/Trulic.Verification/ExplorationPolicy.trulic)

_Project: `src/Trulic.Verification`_

## Scenarios

- evidence at the limit · `AfterTraversal` · verified
- two complete observations · `CompareCalls` · verified
- a partial observation cannot establish a difference · `CompareCalls` · verified
- fresh evidence · `Confirm` · verified

**Evidence in this build** · source `3bfd4a9bd8fd`

- **Build:** passed
- **Examples:** 15 passed ([AfterTraversal](Trulic.Verification.ExplorationPolicy.md#/declarations/function/416674657254726176657273616c) 5, [CompareCalls](Trulic.Verification.ExplorationPolicy.md#/declarations/function/436f6d7061726543616c6c73) 5, [Confirm](Trulic.Verification.ExplorationPolicy.md#/declarations/function/436f6e6669726d) 5)
- **Forall claims:** none
- **Outcomes:** 26 of 26 with passing evidence (26 by examples: [AfterTraversal](Trulic.Verification.ExplorationPolicy.md#/declarations/function/416674657254726176657273616c) 8, [CompareCalls](Trulic.Verification.ExplorationPolicy.md#/declarations/function/436f6d7061726543616c6c73) 8, [Confirm](Trulic.Verification.ExplorationPolicy.md#/declarations/function/436f6e6669726d) 10)
- **Mutations:** [36 variants](Trulic.Verification.ExplorationPolicy.md#/evidence) · 35 detected · 1 equivalent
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

<a id="/declarations/function/436f6e6669726d"></a>

### `pure Confirm`(reproduced: `Boolean`, disagreement: `Boolean`, proved: `Boolean`, violation: `Boolean`): [Finding](Trulic.Verification.ExplorationPolicy.md#/declarations/enum/46696e64696e67)

A fresh call must reproduce the same failure before it can fail the build.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (!reproduced) {
        return Finding.Incomplete
    }
    if (disagreement || proved) {
        return Finding.ToolchainError
    }
    return violation ? Finding.Violation : Finding.Defect
}
```

</details>

**Verified behaviors:**

- **fresh evidence** _[verified]_ — listed examples checked
  - <a id="/functions/Confirm/verify/1/row/1"></a>`(reproduced: false, disagreement: true, proved: true, violation: true)` == Finding.Incomplete _[verified]_ — returned a value
  - <a id="/functions/Confirm/verify/1/row/2"></a>`(reproduced: true, disagreement: true, proved: false, violation: false)` == Finding.ToolchainError _[verified]_ — returned a value
  - <a id="/functions/Confirm/verify/1/row/3"></a>`(reproduced: true, disagreement: false, proved: true, violation: true)` == Finding.ToolchainError _[verified]_ — returned a value
  - <a id="/functions/Confirm/verify/1/row/4"></a>`(reproduced: true, disagreement: false, proved: false, violation: true)` == Finding.Violation _[verified]_ — returned a value
  - <a id="/functions/Confirm/verify/1/row/5"></a>`(reproduced: true, disagreement: false, proved: false, violation: false)` == Finding.Defect _[verified]_ — returned a value

**Evidence:** 10 outcomes · 10 by rows · CC 5

**Mutation:** 12 variants · 11 by rows · 1 equivalent (Z3)

- `(reproduced: Boolean, disagreement: Boolean) -> (disagreement: Boolean, reproduced: Boolean)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/1), `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/3), `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/4), `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/5)
- `(proved: Boolean, violation: Boolean) -> (violation: Boolean, proved: Boolean)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/4)
- `if (!reproduced) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/1)
- `!reproduced -> reproduced` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/1), `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/2), `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/3), `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/4), `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/5)
- `Finding.Incomplete -> Finding.ToolchainError` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/1)
- `if (disagreement || proved) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/2), `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/3)
- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/2), `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/3)
- `Finding.ToolchainError -> Finding.Defect` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/2), `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/3)
- `violation ? … -> !violation ? …` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/4), `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/5)
- `Finding.Violation -> Finding.Incomplete` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/4)
- `Finding.Defect -> Finding.Violation` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Confirm` ["fresh evidence", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/Confirm/verify/1/row/5)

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

<a id="/declarations/enum/46696e64696e67"></a>

### `Finding`

| Member | Value | Wire string |
|---|---|---|
| `Incomplete` | 0 | `Incomplete` |
| `ToolchainError` | 1 | `ToolchainError` |
| `Defect` | 2 | `Defect` |
| `Violation` | 3 | `Violation` |

<a id="/evidence"></a>

## Module evidence

**Evidence:** 26 outcomes · 26 by rows · CC 15

**Mutation:** 36 variants · 35 by rows · 1 equivalent (Z3)

## Trust

No trust entries.

