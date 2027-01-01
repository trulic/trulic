# Module: Trulic.Verification.ExplorationPolicy

[Source file](../../src/Trulic.Verification/ExplorationPolicy.trulic)

_Project: `src/Trulic.Verification`_

**Used by (imports):** [Trulic.Cli.CommandPolicy](Trulic.Cli.CommandPolicy.md)

## Scenarios

- evidence at the limit · `AfterTraversal` · verified
- two complete observations · `CompareCalls` · verified
- a partial observation cannot establish a difference · `CompareCalls` · verified
- fresh evidence · `Confirm` · verified
- the first signal decides · `Prioritize` · verified
- relative shares · `Turns` · verified
- the first missing condition decides · `Replay` · verified
- prefer more gaps, then less text · `PreferDraft` · verified
- a replay and the limits of a sample · `CompareRules` · verified

**Evidence in this build** · source `71198ecc769f`

- **Build:** passed
- **Examples:** 44 passed ([AfterTraversal](Trulic.Verification.ExplorationPolicy.md#/declarations/function/416674657254726176657273616c) 5, [CompareCalls](Trulic.Verification.ExplorationPolicy.md#/declarations/function/436f6d7061726543616c6c73) 5, [Confirm](Trulic.Verification.ExplorationPolicy.md#/declarations/function/436f6e6669726d) 5, [Prioritize](Trulic.Verification.ExplorationPolicy.md#/declarations/function/5072696f726974697a65) 7, [Turns](Trulic.Verification.ExplorationPolicy.md#/declarations/function/5475726e73) 7, [Replay](Trulic.Verification.ExplorationPolicy.md#/declarations/function/5265706c6179) 4, [PreferDraft](Trulic.Verification.ExplorationPolicy.md#/declarations/function/5072656665724472616674) 5, [CompareRules](Trulic.Verification.ExplorationPolicy.md#/declarations/function/436f6d7061726552756c6573) 6)
- **Claims about all inputs:** none
- **Outcomes:** 68 of 68 with passing evidence (68 by examples: [AfterTraversal](Trulic.Verification.ExplorationPolicy.md#/declarations/function/416674657254726176657273616c) 8, [CompareCalls](Trulic.Verification.ExplorationPolicy.md#/declarations/function/436f6d7061726543616c6c73) 8, [Confirm](Trulic.Verification.ExplorationPolicy.md#/declarations/function/436f6e6669726d) 10, [Prioritize](Trulic.Verification.ExplorationPolicy.md#/declarations/function/5072696f726974697a65) 12, [Turns](Trulic.Verification.ExplorationPolicy.md#/declarations/function/5475726e73) 14, [Replay](Trulic.Verification.ExplorationPolicy.md#/declarations/function/5265706c6179) 6, [PreferDraft](Trulic.Verification.ExplorationPolicy.md#/declarations/function/5072656665724472616674) 2, [CompareRules](Trulic.Verification.ExplorationPolicy.md#/declarations/function/436f6d7061726552756c6573) 8)
- **Would we notice a change?** [93 changes](Trulic.Verification.ExplorationPolicy.md#/evidence) · 90 detected · 3 equivalent
- **Assumptions and limits:** none listed in the trust report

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

**Mutation:** 12 changes · 12 caught by examples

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

**Mutation:** 12 changes · 12 caught by examples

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

**Mutation:** 12 changes · 11 caught by examples · 1 proved equivalent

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

<a id="/declarations/function/5072696f726974697a65"></a>

### `pure Prioritize`(disputed: `Boolean`, survivor: `Boolean`, gap: `Boolean`, missed: `Boolean`, history: `Boolean`, changed: `Boolean`): [Focus](Trulic.Verification.ExplorationPolicy.md#/declarations/enum/466f637573)

Use the strongest signal once. Several symptoms can have the same cause.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (disputed) {
        return Focus.Disagreement
    }
    if (survivor) {
        return Focus.Survivor
    }
    if (gap) {
        return Focus.SolverGap
    }
    if (missed) {
        return Focus.MissedOutcome
    }
    if (history) {
        return Focus.History
    }
    return changed ? Focus.Changed : Focus.Routine
}
```

</details>

**Verified behaviors:**

- **the first signal decides** _[verified]_ — listed examples checked
  - <a id="/functions/Prioritize/verify/1/row/1"></a>`(disputed: true, survivor: true, gap: true, missed: true, history: true, changed: true)` == Focus.Disagreement _[verified]_ — returned a value
  - <a id="/functions/Prioritize/verify/1/row/2"></a>`(disputed: false, survivor: true, gap: true, missed: true, history: true, changed: true)` == Focus.Survivor _[verified]_ — returned a value
  - <a id="/functions/Prioritize/verify/1/row/3"></a>`(disputed: false, survivor: false, gap: true, missed: true, history: true, changed: true)` == Focus.SolverGap _[verified]_ — returned a value
  - <a id="/functions/Prioritize/verify/1/row/4"></a>`(disputed: false, survivor: false, gap: false, missed: true, history: true, changed: true)` == Focus.MissedOutcome _[verified]_ — returned a value
  - <a id="/functions/Prioritize/verify/1/row/5"></a>`(disputed: false, survivor: false, gap: false, missed: false, history: true, changed: true)` == Focus.History _[verified]_ — returned a value
  - <a id="/functions/Prioritize/verify/1/row/6"></a>`(disputed: false, survivor: false, gap: false, missed: false, history: false, changed: true)` == Focus.Changed _[verified]_ — returned a value
  - <a id="/functions/Prioritize/verify/1/row/7"></a>`(disputed: false, survivor: false, gap: false, missed: false, history: false, changed: false)` == Focus.Routine _[verified]_ — returned a value

**Evidence:** 12 outcomes · 12 by rows · CC 7

**Mutation:** 18 changes · 18 caught by examples

- `(disputed: Boolean, survivor: Boolean) -> (survivor: Boolean, disputed: Boolean)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Prioritize` ["the first signal decides", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/Prioritize/verify/1/row/2)
- `(survivor: Boolean, gap: Boolean) -> (gap: Boolean, survivor: Boolean)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Prioritize` ["the first signal decides", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/Prioritize/verify/1/row/3)
- `(gap: Boolean, missed: Boolean) -> (missed: Boolean, gap: Boolean)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Prioritize` ["the first signal decides", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/Prioritize/verify/1/row/4)
- `(missed: Boolean, history: Boolean) -> (history: Boolean, missed: Boolean)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Prioritize` ["the first signal decides", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/Prioritize/verify/1/row/5)
- `(history: Boolean, changed: Boolean) -> (changed: Boolean, history: Boolean)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Prioritize` ["the first signal decides", row 6](Trulic.Verification.ExplorationPolicy.md#/functions/Prioritize/verify/1/row/6)
- `if (disputed) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Prioritize` ["the first signal decides", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/Prioritize/verify/1/row/1)
- `Focus.Disagreement -> Focus.Routine` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Prioritize` ["the first signal decides", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/Prioritize/verify/1/row/1)
- `if (survivor) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Prioritize` ["the first signal decides", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/Prioritize/verify/1/row/2)
- `Focus.Survivor -> Focus.Disagreement` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Prioritize` ["the first signal decides", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/Prioritize/verify/1/row/2)
- `if (gap) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Prioritize` ["the first signal decides", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/Prioritize/verify/1/row/3)
- `Focus.SolverGap -> Focus.Survivor` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Prioritize` ["the first signal decides", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/Prioritize/verify/1/row/3)
- `if (missed) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Prioritize` ["the first signal decides", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/Prioritize/verify/1/row/4)
- `Focus.MissedOutcome -> Focus.SolverGap` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Prioritize` ["the first signal decides", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/Prioritize/verify/1/row/4)
- `if (history) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Prioritize` ["the first signal decides", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/Prioritize/verify/1/row/5)
- `Focus.History -> Focus.MissedOutcome` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Prioritize` ["the first signal decides", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/Prioritize/verify/1/row/5)
- `changed ? … -> !changed ? …` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Prioritize` ["the first signal decides", row 6](Trulic.Verification.ExplorationPolicy.md#/functions/Prioritize/verify/1/row/6), `Trulic.Verification.ExplorationPolicy.Prioritize` ["the first signal decides", row 7](Trulic.Verification.ExplorationPolicy.md#/functions/Prioritize/verify/1/row/7)
- `Focus.Changed -> Focus.History` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Prioritize` ["the first signal decides", row 6](Trulic.Verification.ExplorationPolicy.md#/functions/Prioritize/verify/1/row/6)
- `Focus.Routine -> Focus.Changed` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Prioritize` ["the first signal decides", row 7](Trulic.Verification.ExplorationPolicy.md#/functions/Prioritize/verify/1/row/7)

<a id="/declarations/function/5475726e73"></a>

### `pure Turns`(focus: [Focus](Trulic.Verification.ExplorationPolicy.md#/declarations/enum/466f637573)): `Integer`

Each open question gets up to seven turns before the extra turns start.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (focus == Focus.Disagreement || focus == Focus.Survivor) {
        return 4
    }
    if (focus == Focus.SolverGap || focus == Focus.MissedOutcome) {
        return 3
    }
    return focus == Focus.Routine ? 1 : 2
}
```

</details>

**Verified behaviors:**

- **relative shares** _[verified]_ — listed examples checked
  - <a id="/functions/Turns/verify/1/row/1"></a>`Focus.Routine` == 1 _[verified]_ — returned a value
  - <a id="/functions/Turns/verify/1/row/2"></a>`Focus.Changed` == 2 _[verified]_ — returned a value
  - <a id="/functions/Turns/verify/1/row/3"></a>`Focus.History` == 2 _[verified]_ — returned a value
  - <a id="/functions/Turns/verify/1/row/4"></a>`Focus.MissedOutcome` == 3 _[verified]_ — returned a value
  - <a id="/functions/Turns/verify/1/row/5"></a>`Focus.SolverGap` == 3 _[verified]_ — returned a value
  - <a id="/functions/Turns/verify/1/row/6"></a>`Focus.Survivor` == 4 _[verified]_ — returned a value
  - <a id="/functions/Turns/verify/1/row/7"></a>`Focus.Disagreement` == 4 _[verified]_ — returned a value

**Discovered limits**

Trulic found these limits in the current code. The author does not require them.

- Every result is at most 4.
- Every result is at least 1.

_Proven for every input that the rule accepts, and checked by running 1 input. This does not show that any input reaches 4 or 1._

**Evidence:** 14 outcomes · 14 by rows · CC 6

**Mutation:** 14 changes · 14 caught by examples

- `if (focus == Focus.Disagreement || focus == Focus.Survivor) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 6](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/6), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 7](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/7)
- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 6](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/6), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 7](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/7)
- `== -> !=` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/1), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/2), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/3), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/4), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/5), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 7](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/7)
- `Focus.Disagreement -> Focus.Routine` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/1), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 7](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/7)
- `== -> !=` (occurrence 2) caught by `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/1), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/2), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/3), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/4), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/5), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 6](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/6)
- `Focus.Survivor -> Focus.Disagreement` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 6](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/6)
- `if (focus == Focus.SolverGap || focus == Focus.MissedOutcome) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/4), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/5)
- `|| -> &&` (occurrence 2) caught by `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/4), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/5)
- `== -> !=` (occurrence 3) caught by `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/1), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/2), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/3), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/5)
- `Focus.SolverGap -> Focus.Survivor` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/5)
- `== -> !=` (occurrence 4) caught by `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/1), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/2), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/3), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/4)
- `Focus.MissedOutcome -> Focus.SolverGap` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/4)
- `== -> !=` (occurrence 5) caught by `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/1), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/2), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/3)
- `Focus.Routine -> Focus.Changed` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/1), `Trulic.Verification.ExplorationPolicy.Turns` ["relative shares", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/Turns/verify/1/row/2)

<a id="/declarations/function/5265706c6179"></a>

### `pure Replay`(current: `Boolean`, complete: `Boolean`, same: `Boolean`): [Reproduction](Trulic.Verification.ExplorationPolicy.md#/declarations/enum/526570726f64756374696f6e)

Only a fresh observation of the original failure permits a reduction.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (!current) {
        return Reproduction.Stale
    }
    if (!complete) {
        return Reproduction.Incomplete
    }
    return same ? Reproduction.Confirmed : Reproduction.Irreproducible
}
```

</details>

**Verified behaviors:**

- **the first missing condition decides** _[verified]_ — listed examples checked
  - <a id="/functions/Replay/verify/1/row/1"></a>`(current: false, complete: false, same: false)` == Reproduction.Stale _[verified]_ — returned a value
  - <a id="/functions/Replay/verify/1/row/2"></a>`(current: true, complete: false, same: false)` == Reproduction.Incomplete _[verified]_ — returned a value
  - <a id="/functions/Replay/verify/1/row/3"></a>`(current: true, complete: true, same: false)` == Reproduction.Irreproducible _[verified]_ — returned a value
  - <a id="/functions/Replay/verify/1/row/4"></a>`(current: true, complete: true, same: true)` == Reproduction.Confirmed _[verified]_ — returned a value

**Evidence:** 6 outcomes · 6 by rows · CC 4

**Mutation:** 11 changes · 11 caught by examples

- `(current: Boolean, complete: Boolean) -> (complete: Boolean, current: Boolean)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Replay` ["the first missing condition decides", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/Replay/verify/1/row/2)
- `(complete: Boolean, same: Boolean) -> (same: Boolean, complete: Boolean)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Replay` ["the first missing condition decides", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/Replay/verify/1/row/3)
- `if (!current) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Replay` ["the first missing condition decides", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/Replay/verify/1/row/1)
- `!current -> current` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Replay` ["the first missing condition decides", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/Replay/verify/1/row/1), `Trulic.Verification.ExplorationPolicy.Replay` ["the first missing condition decides", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/Replay/verify/1/row/2), `Trulic.Verification.ExplorationPolicy.Replay` ["the first missing condition decides", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/Replay/verify/1/row/3), `Trulic.Verification.ExplorationPolicy.Replay` ["the first missing condition decides", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/Replay/verify/1/row/4)
- `Reproduction.Stale -> Reproduction.Incomplete` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Replay` ["the first missing condition decides", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/Replay/verify/1/row/1)
- `if (!complete) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Replay` ["the first missing condition decides", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/Replay/verify/1/row/2)
- `!complete -> complete` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Replay` ["the first missing condition decides", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/Replay/verify/1/row/2), `Trulic.Verification.ExplorationPolicy.Replay` ["the first missing condition decides", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/Replay/verify/1/row/3), `Trulic.Verification.ExplorationPolicy.Replay` ["the first missing condition decides", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/Replay/verify/1/row/4)
- `Reproduction.Incomplete -> Reproduction.Irreproducible` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Replay` ["the first missing condition decides", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/Replay/verify/1/row/2)
- `same ? … -> !same ? …` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Replay` ["the first missing condition decides", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/Replay/verify/1/row/3), `Trulic.Verification.ExplorationPolicy.Replay` ["the first missing condition decides", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/Replay/verify/1/row/4)
- `Reproduction.Confirmed -> Reproduction.Stale` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Replay` ["the first missing condition decides", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/Replay/verify/1/row/4)
- `Reproduction.Irreproducible -> Reproduction.Confirmed` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.Replay` ["the first missing condition decides", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/Replay/verify/1/row/3)

<a id="/declarations/function/5072656665724472616674"></a>

### `pure PreferDraft`(gain: `Integer`, length: `Integer`, bestGain: `Integer`, bestLength: `Integer`): `Boolean`

Count each open gap once. For equal gains, keep the shorter draft and then the first in source text order.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| `gain != bestGain` | `gain > bestGain` | ["prefer more gaps, then less text", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/1), ["prefer more gaps, then less text", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/2) |
| _otherwise_ | `length < bestLength` | ["prefer more gaps, then less text", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/3), ["prefer more gaps, then less text", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/4), ["prefer more gaps, then less text", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/5) |

**Verified behaviors:**

- **prefer more gaps, then less text** _[verified]_ — listed examples checked
  - <a id="/functions/PreferDraft/verify/1/row/1"></a>`(gain: 2, length: 10, bestGain: 1, bestLength: 5)` == true _[verified]_ — returned a value
  - <a id="/functions/PreferDraft/verify/1/row/2"></a>`(gain: 1, length: 5, bestGain: 2, bestLength: 10)` == false _[verified]_ — returned a value
  - <a id="/functions/PreferDraft/verify/1/row/3"></a>`(gain: 1, length: 5, bestGain: 1, bestLength: 6)` == true _[verified]_ — returned a value
  - <a id="/functions/PreferDraft/verify/1/row/4"></a>`(gain: 1, length: 6, bestGain: 1, bestLength: 6)` == false _[verified]_ — returned a value
  - <a id="/functions/PreferDraft/verify/1/row/5"></a>`(gain: 1, length: 7, bestGain: 1, bestLength: 6)` == false _[verified]_ — returned a value

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/5072656665724472616674/questions/36297F9298D56D422FFAE12D2FB79E68B548E4AC108E06B0ADC1116B368E6099"></a>**Should PreferDraft return a value when gain is -1?**
  `PreferDraft(-1, 10, 1, 5)` returned `false`. Based on ["prefer more gaps, then less text", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/1).
- <a id="/declarations/function/5072656665724472616674/questions/0597FCFB6B9E6242282C887A4310EB1BFBE95ED856E18B24F1C631A47E1859D2"></a>**What should PreferDraft do when gain is 0?**
  `PreferDraft(0, 10, 1, 5)` returned `false`. Based on ["prefer more gaps, then less text", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/1).
- <a id="/declarations/function/5072656665724472616674/questions/47590630A44790F91935F7AC43C142F59F43AD7324ED6F9C5D8C8B319476196C"></a>**What should PreferDraft do when gain is 1?**
  `PreferDraft(1, 10, 1, 5)` returned `false`. Based on ["prefer more gaps, then less text", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/1).
- <a id="/declarations/function/5072656665724472616674/questions/4547A06C9E3C508CACE62532A1AF73462F8EEA3AFFBAA91290C15570DEB7A14C"></a>**What should PreferDraft do when gain is 2?**
  `PreferDraft(2, 5, 1, 6)` returned `true`. Based on ["prefer more gaps, then less text", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/3).
- <a id="/declarations/function/5072656665724472616674/questions/F4A5D8FC01AE0A4D1CD18BB23254F2C08C3B93A30A879E7DF1FAE350A0C522C8"></a>**Should PreferDraft return a value when gain is -1?**
  `PreferDraft(-1, 5, 1, 6)` returned `false`. Based on ["prefer more gaps, then less text", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/3).

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 7 changes · 6 caught by examples · 1 proved equivalent

- `(gain: Integer, length: Integer) -> (length: Integer, gain: Integer)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.PreferDraft` ["prefer more gaps, then less text", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/2), `Trulic.Verification.ExplorationPolicy.PreferDraft` ["prefer more gaps, then less text", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/4), `Trulic.Verification.ExplorationPolicy.PreferDraft` ["prefer more gaps, then less text", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/5)
- `(length: Integer, bestGain: Integer) -> (bestGain: Integer, length: Integer)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.PreferDraft` ["prefer more gaps, then less text", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/1), `Trulic.Verification.ExplorationPolicy.PreferDraft` ["prefer more gaps, then less text", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/3)
- `(bestGain: Integer, bestLength: Integer) -> (bestLength: Integer, bestGain: Integer)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.PreferDraft` ["prefer more gaps, then less text", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/1), `Trulic.Verification.ExplorationPolicy.PreferDraft` ["prefer more gaps, then less text", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/3)
- `if (gain != bestGain) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.PreferDraft` ["prefer more gaps, then less text", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/1), `Trulic.Verification.ExplorationPolicy.PreferDraft` ["prefer more gaps, then less text", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/2)
- `!= -> ==` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.PreferDraft` ["prefer more gaps, then less text", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/1), `Trulic.Verification.ExplorationPolicy.PreferDraft` ["prefer more gaps, then less text", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/2), `Trulic.Verification.ExplorationPolicy.PreferDraft` ["prefer more gaps, then less text", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/3)
- `< -> <=` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.PreferDraft` ["prefer more gaps, then less text", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/PreferDraft/verify/1/row/4)

<a id="/declarations/function/436f6d7061726552756c6573"></a>

### `pure CompareRules`(confirmed: `Boolean`, finished: `Boolean`, observed: `Boolean`): [RuleComparison](Trulic.Verification.ExplorationPolicy.md#/declarations/enum/52756c65436f6d70617269736f6e)

One replay can establish a difference. Agreement needs a completed search with at least one observation.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| confirmed is true (`confirmed`) | `RuleComparison.Difference` | ["a replay and the limits of a sample", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/CompareRules/verify/1/row/1), ["a replay and the limits of a sample", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/CompareRules/verify/1/row/2) |
| confirmed is false | `finished && observed ? RuleComparison.SampleAgreement : RuleComparison.Incomplete` | ["a replay and the limits of a sample", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/CompareRules/verify/1/row/3), ["a replay and the limits of a sample", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/CompareRules/verify/1/row/4), ["a replay and the limits of a sample", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/CompareRules/verify/1/row/5), ["a replay and the limits of a sample", row 6](Trulic.Verification.ExplorationPolicy.md#/functions/CompareRules/verify/1/row/6) |

**Verified behaviors:**

- **a replay and the limits of a sample** _[verified]_ — listed examples checked
  - <a id="/functions/CompareRules/verify/1/row/1"></a>`(confirmed: true, finished: false, observed: false)` == RuleComparison.Difference _[verified]_ — returned a value
  - <a id="/functions/CompareRules/verify/1/row/2"></a>`(confirmed: true, finished: true, observed: true)` == RuleComparison.Difference _[verified]_ — returned a value
  - <a id="/functions/CompareRules/verify/1/row/3"></a>`(confirmed: false, finished: true, observed: true)` == RuleComparison.SampleAgreement _[verified]_ — returned a value
  - <a id="/functions/CompareRules/verify/1/row/4"></a>`(confirmed: false, finished: true, observed: false)` == RuleComparison.Incomplete _[verified]_ — returned a value
  - <a id="/functions/CompareRules/verify/1/row/5"></a>`(confirmed: false, finished: false, observed: true)` == RuleComparison.Incomplete _[verified]_ — returned a value
  - <a id="/functions/CompareRules/verify/1/row/6"></a>`(confirmed: false, finished: false, observed: false)` == RuleComparison.Incomplete _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 4

**Mutation:** 7 changes · 6 caught by examples · 1 proved equivalent

- `(confirmed: Boolean, finished: Boolean) -> (finished: Boolean, confirmed: Boolean)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.CompareRules` ["a replay and the limits of a sample", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/CompareRules/verify/1/row/1), `Trulic.Verification.ExplorationPolicy.CompareRules` ["a replay and the limits of a sample", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/CompareRules/verify/1/row/3), `Trulic.Verification.ExplorationPolicy.CompareRules` ["a replay and the limits of a sample", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/CompareRules/verify/1/row/4)
- `if (confirmed) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.CompareRules` ["a replay and the limits of a sample", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/CompareRules/verify/1/row/1), `Trulic.Verification.ExplorationPolicy.CompareRules` ["a replay and the limits of a sample", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/CompareRules/verify/1/row/2)
- `RuleComparison.Difference -> RuleComparison.Incomplete` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.CompareRules` ["a replay and the limits of a sample", row 1](Trulic.Verification.ExplorationPolicy.md#/functions/CompareRules/verify/1/row/1), `Trulic.Verification.ExplorationPolicy.CompareRules` ["a replay and the limits of a sample", row 2](Trulic.Verification.ExplorationPolicy.md#/functions/CompareRules/verify/1/row/2)
- `&& -> ||` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.CompareRules` ["a replay and the limits of a sample", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/CompareRules/verify/1/row/4), `Trulic.Verification.ExplorationPolicy.CompareRules` ["a replay and the limits of a sample", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/CompareRules/verify/1/row/5)
- `RuleComparison.SampleAgreement -> RuleComparison.Difference` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.CompareRules` ["a replay and the limits of a sample", row 3](Trulic.Verification.ExplorationPolicy.md#/functions/CompareRules/verify/1/row/3)
- `RuleComparison.Incomplete -> RuleComparison.SampleAgreement` (occurrence 1) caught by `Trulic.Verification.ExplorationPolicy.CompareRules` ["a replay and the limits of a sample", row 4](Trulic.Verification.ExplorationPolicy.md#/functions/CompareRules/verify/1/row/4), `Trulic.Verification.ExplorationPolicy.CompareRules` ["a replay and the limits of a sample", row 5](Trulic.Verification.ExplorationPolicy.md#/functions/CompareRules/verify/1/row/5), `Trulic.Verification.ExplorationPolicy.CompareRules` ["a replay and the limits of a sample", row 6](Trulic.Verification.ExplorationPolicy.md#/functions/CompareRules/verify/1/row/6)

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

<a id="/declarations/enum/466f637573"></a>

### `Focus`

| Member | Value | Wire string |
|---|---|---|
| `Routine` | 0 | `Routine` |
| `Changed` | 1 | `Changed` |
| `History` | 2 | `History` |
| `MissedOutcome` | 3 | `MissedOutcome` |
| `SolverGap` | 4 | `SolverGap` |
| `Survivor` | 5 | `Survivor` |
| `Disagreement` | 6 | `Disagreement` |

<a id="/declarations/enum/526570726f64756374696f6e"></a>

### `Reproduction`

**Used by:** [Trulic.Cli.CommandPolicy](Trulic.Cli.CommandPolicy.md)

| Member | Value | Wire string |
|---|---|---|
| `Stale` | 0 | `Stale` |
| `Incomplete` | 1 | `Incomplete` |
| `Irreproducible` | 2 | `Irreproducible` |
| `Confirmed` | 3 | `Confirmed` |

<a id="/declarations/enum/52756c65436f6d70617269736f6e"></a>

### `RuleComparison`

The exit status of a comparison of two pure rules.

| Member | Value | Wire string |
|---|---|---|
| `SampleAgreement` | 0 | `SampleAgreement` |
| `Difference` | 1 | `Difference` |
| `Incomplete` | 2 | `Incomplete` |

## Verification work

- `Trulic.Verification.ExplorationPolicy.Prioritize` arguments · routine check · reached the input budget. Population 64 before admission. Distinct inputs 20 of 20, checked 20, excluded 0, lost 0. Evaluator calls 20. Evaluator only. Sources Example 7, Boundary 7, Draw 9. Independent draws 2. Generator 5, seed 42.
- `Trulic.Verification.ExplorationPolicy.PreferDraft` arguments · routine check · reached the input budget. Distinct inputs 20 of 20, checked 20, excluded 0, lost 0. Evaluator calls 20. Evaluator only. Sources Example 5, Boundary 13, Draw 2. Independent draws 2. Generator 5, seed 42.
- `Trulic.Verification.ExplorationPolicy.AfterTraversal` arguments · routine check · checked the full admitted domain. Population 16 before admission. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 5, Enumeration 14, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ExplorationPolicy.CompareCalls` arguments · routine check · checked the full admitted domain. Population 16 before admission. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 5, Enumeration 14, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ExplorationPolicy.Confirm` arguments · routine check · checked the full admitted domain. Population 16 before admission. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 5, Enumeration 16, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ExplorationPolicy.Turns` arguments · routine check · checked the full admitted domain. Population 7 before admission. Distinct inputs 7 of 7, checked 7, excluded 0, lost 0. Evaluator calls 7. Evaluator only. Sources Example 7, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ExplorationPolicy.Replay` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 4, Enumeration 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ExplorationPolicy.CompareRules` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 6, Enumeration 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 8, failures 0, unresolved 2.
- Inputs from the budget 111. Evaluator calls 111, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 68 outcomes · 68 by rows · CC 38

**Mutation:** 93 changes · 90 caught by examples · 3 proved equivalent

## Trust

No trust entries.

