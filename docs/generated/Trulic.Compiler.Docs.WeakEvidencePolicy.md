# Module: Trulic.Compiler.Docs.WeakEvidencePolicy

[Source file](../../src/Trulic.Compiler/Docs/WeakEvidencePolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Rationale

> The front page of the guide lists the rules that the build checked least.
> Each rule has one row, with its worst cause and one step that helps.

## Guarantees

- a survivor is never left out · `Weakest` · proven

## Scenarios

- the worst cause decides · `Weakest` · verified
- a proof stands in for a search · `Weakest` · verified
- the build reports a failure · `Weakest` · verified
- each reason with its own step · `AfterNoInput` · verified
- any other reason · `AfterNoInput` · verified

**Evidence in this build** · source `9d0c53cd7780`

- **Build:** passed
- **Examples:** 18 passed ([Weakest](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/declarations/function/5765616b657374) 9, [AfterNoInput](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/declarations/function/41667465724e6f496e707574) 9)
- **Claims about all inputs:** 1 proven: [Weakest “a survivor is never left out”](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/forall/1) `forall (failed, uncheckedClaim, checkedInput, proven, atBudget)`
- **Outcomes:** 28 of 28 with passing evidence (28 by examples: [Weakest](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/declarations/function/5765616b657374) 20, [AfterNoInput](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/declarations/function/41667465724e6f496e707574) 8)
- **Would we notice a change?** [21 changes](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/evidence) · 21 detected
- **Assumptions and limits:** none listed in the trust report

## Private

Only this module uses these declarations: another module cannot import them, and the host cannot call or name them.

<a id="/declarations/enum/5765616b6e657373"></a>

### `private enum Weakness`

| Member | Value | Wire string |
|---|---|---|
| `Covered` | 0 | `Covered` |
| `NotChecked` | 1 | `NotChecked` |
| `Survivor` | 2 | `Survivor` |
| `Unfinished` | 3 | `Unfinished` |

<a id="/declarations/function/5765616b657374"></a>

### `private pure Weakest`(failed: `Boolean`, uncheckedClaim: `Boolean`, checkedInput: `Boolean`, survives: `Boolean`, proven: `Boolean`, atBudget: `Boolean`): [Weakness](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/declarations/enum/5765616b6e657373)

A check that never ran says less than a change that every example accepts.
The build already reports a confirmed failure, so only a change that
survives keeps such a rule on the list.

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (!failed && (uncheckedClaim || !checkedInput && !proven)) {
        return Weakness.NotChecked
    }
    if (survives) {
        return Weakness.Survivor
    }
    return atBudget && !failed && !proven ? Weakness.Unfinished : Weakness.Covered
}
```

</details>

**Verified behaviors:**

- **the worst cause decides** _[verified]_ — listed examples checked
  - <a id="/functions/Weakest/verify/1/row/1"></a>`(failed: false, uncheckedClaim: true, checkedInput: true, survives: true, proven: true, atBudget: true)` == Weakness.NotChecked _[verified]_ — returned a value
  - <a id="/functions/Weakest/verify/1/row/2"></a>`(failed: false, uncheckedClaim: false, checkedInput: false, survives: true, proven: false, atBudget: false)` == Weakness.NotChecked _[verified]_ — returned a value
  - <a id="/functions/Weakest/verify/1/row/3"></a>`(failed: false, uncheckedClaim: false, checkedInput: true, survives: true, proven: false, atBudget: true)` == Weakness.Survivor _[verified]_ — returned a value
  - <a id="/functions/Weakest/verify/1/row/4"></a>`(failed: false, uncheckedClaim: false, checkedInput: true, survives: false, proven: false, atBudget: true)` == Weakness.Unfinished _[verified]_ — returned a value
  - <a id="/functions/Weakest/verify/1/row/5"></a>`(failed: false, uncheckedClaim: false, checkedInput: true, survives: false, proven: false, atBudget: false)` == Weakness.Covered _[verified]_ — returned a value
- **a proof stands in for a search** _[verified]_ — listed examples checked
  - <a id="/functions/Weakest/verify/2/row/1"></a>`(failed: false, uncheckedClaim: false, checkedInput: false, survives: false, proven: true, atBudget: false)` == Weakness.Covered _[verified]_ — returned a value
  - <a id="/functions/Weakest/verify/2/row/2"></a>`(failed: false, uncheckedClaim: false, checkedInput: true, survives: false, proven: true, atBudget: true)` == Weakness.Covered _[verified]_ — returned a value
- **the build reports a failure** _[verified]_ — listed examples checked
  - <a id="/functions/Weakest/verify/3/row/1"></a>`(failed: true, uncheckedClaim: true, checkedInput: false, survives: false, proven: false, atBudget: true)` == Weakness.Covered _[verified]_ — returned a value
  - <a id="/functions/Weakest/verify/3/row/2"></a>`(failed: true, uncheckedClaim: true, checkedInput: false, survives: true, proven: false, atBudget: true)` == Weakness.Survivor _[verified]_ — returned a value

**Claims about all inputs:**

- <a id="/functions/Weakest/forall/1"></a>**a survivor is never left out** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (failed, uncheckedClaim, checkedInput, proven, atBudget)`
  - `(failed, uncheckedClaim, checkedInput, true, proven, atBudget)` != Weakness.Covered — inferred: `failed: Boolean`, `uncheckedClaim: Boolean`, `checkedInput: Boolean`, `proven: Boolean`, `atBudget: Boolean`

**Evidence:** 20 outcomes · 20 by rows · CC 9

**Mutation:** 21 changes · 21 caught by examples

- `(failed: Boolean, uncheckedClaim: Boolean) -> (uncheckedClaim: Boolean, failed: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 1](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/1)
- `(uncheckedClaim: Boolean, checkedInput: Boolean) -> (checkedInput: Boolean, uncheckedClaim: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["a proof stands in for a search", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/2/row/2), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 3](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/3), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 4](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/4), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 5](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/5)
- `(checkedInput: Boolean, survives: Boolean) -> (survives: Boolean, checkedInput: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["a proof stands in for a search", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/2/row/2), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the build reports a failure", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/3/row/2), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/2), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 4](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/4), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 5](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/5)
- `(survives: Boolean, proven: Boolean) -> (proven: Boolean, survives: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["a proof stands in for a search", row 1](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/2/row/1), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["a proof stands in for a search", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/2/row/2), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the build reports a failure", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/3/row/2), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/2), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 3](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/3)
- `(proven: Boolean, atBudget: Boolean) -> (atBudget: Boolean, proven: Boolean)` (occurrence 1) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["a proof stands in for a search", row 1](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/2/row/1), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 4](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/4)
- `if (!failed && (uncheckedClaim || !checkedInput && !proven)) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 1](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/1), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/2)
- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["a proof stands in for a search", row 1](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/2/row/1), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["a proof stands in for a search", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/2/row/2), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the build reports a failure", row 1](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/3/row/1), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the build reports a failure", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/3/row/2), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 3](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/3), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 4](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/4), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 5](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/5)
- `!failed -> failed` (occurrence 1) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the build reports a failure", row 1](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/3/row/1), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the build reports a failure", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/3/row/2), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 1](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/1), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/2)
- `|| -> &&` (occurrence 1) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 1](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/1), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/2)
- `&& -> ||` (occurrence 2) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["a proof stands in for a search", row 1](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/2/row/1), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 3](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/3), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 4](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/4), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 5](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/5)
- `!checkedInput -> checkedInput` (occurrence 1) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/2), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 3](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/3), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 4](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/4), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 5](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/5)
- `!proven -> proven` (occurrence 1) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["a proof stands in for a search", row 1](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/2/row/1), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/2)
- `Weakness.NotChecked -> Weakness.Survivor` (occurrence 1) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 1](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/1), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/2)
- `if (survives) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the build reports a failure", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/3/row/2), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 3](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/3)
- `Weakness.Survivor -> Weakness.Unfinished` (occurrence 1) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the build reports a failure", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/3/row/2), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 3](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/3)
- `&& -> ||` (occurrence 3) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["a proof stands in for a search", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/2/row/2), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the build reports a failure", row 1](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/3/row/1), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 5](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/5)
- `&& -> ||` (occurrence 4) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the build reports a failure", row 1](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/3/row/1), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 5](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/5)
- `!failed -> failed` (occurrence 2) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the build reports a failure", row 1](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/3/row/1), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 4](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/4)
- `!proven -> proven` (occurrence 2) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["a proof stands in for a search", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/2/row/2), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 4](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/4)
- `Weakness.Unfinished -> Weakness.Covered` (occurrence 1) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 4](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/4)
- `Weakness.Covered -> Weakness.NotChecked` (occurrence 1) caught by `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["a proof stands in for a search", row 1](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/2/row/1), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["a proof stands in for a search", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/2/row/2), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the build reports a failure", row 1](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/3/row/1), `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` ["the worst cause decides", row 5](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/Weakest/verify/1/row/5)

<a id="/declarations/function/41667465724e6f496e707574"></a>

### `private pure AfterNoInput`(reason: `String`): `String`

The step that lets the search run, by the reason it gave.

**Rule:** cases of `reason`

| case | result | shown by |
|---|---|---|
| `"no initial entry"` | ``"Declare `init`"`` | ["each reason with its own step", row 1](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/AfterNoInput/verify/1/row/1) |
| `"no start value found"` | ``"Add an `example` in the state that `init` names"`` | ["each reason with its own step", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/AfterNoInput/verify/1/row/2) |
| `"no valid value found"` | `"Add a row with a valid value of that type"` | ["each reason with its own step", row 3](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/AfterNoInput/verify/1/row/3) |
| `"no input passes the checks"` | `"Correct the checks. They accept no input"` | ["each reason with its own step", row 4](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/AfterNoInput/verify/1/row/4) |
| `"no budget"` | ``"Increase `verify.explore.budget`"`` | ["each reason with its own step", row 5](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/AfterNoInput/verify/1/row/5) |
| `"the rule emits events"` | `"Move the calculation to a rule that emits no events, or add rows"` | ["each reason with its own step", row 6](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/AfterNoInput/verify/1/row/6) |
| `"host call"` | `"Move the calculation to a rule that calls no host code, or add rows"` | ["each reason with its own step", row 7](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/AfterNoInput/verify/1/row/7) |
| `_` | `"Add rows for more cases. The search cannot run this rule"` | ["any other reason", row 1](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/AfterNoInput/verify/2/row/1), ["any other reason", row 2](Trulic.Compiler.Docs.WeakEvidencePolicy.md#/functions/AfterNoInput/verify/2/row/2) |

**Verified behaviors:**

- **each reason with its own step** _[verified]_ — listed examples checked
  - <a id="/functions/AfterNoInput/verify/1/row/1"></a>`"no initial entry"` == "Declare \`init\`" _[verified]_ — returned ``"Declare `init`"``
  - <a id="/functions/AfterNoInput/verify/1/row/2"></a>`"no start value found"` == "Add an \`example\` in the state that \`init\` names" _[verified]_ — returned ``"Add an `example` in the state that `init` names"``
  - <a id="/functions/AfterNoInput/verify/1/row/3"></a>`"no valid value found"` == "Add a row with a valid value of that type" _[verified]_ — returned `"Add a row with a valid value of that type"`
  - <a id="/functions/AfterNoInput/verify/1/row/4"></a>`"no input passes the checks"` == "Correct the checks. They accept no input" _[verified]_ — returned `"Correct the checks. They accept no input"`
  - <a id="/functions/AfterNoInput/verify/1/row/5"></a>`"no budget"` == "Increase \`verify.explore.budget\`" _[verified]_ — returned ``"Increase `verify.explore.budget`"``
  - <a id="/functions/AfterNoInput/verify/1/row/6"></a>`"the rule emits events"` == "Move the calculation to a rule that emits no events, or add rows" _[verified]_ — returned `"Move the calculation to a rule that emits no events, or add rows"`
  - <a id="/functions/AfterNoInput/verify/1/row/7"></a>`"host call"` == "Move the calculation to a rule that calls no host code, or add rows" _[verified]_ — returned `"Move the calculation to a rule that calls no host code, or add rows"`
- **any other reason** _[verified]_ — listed examples checked
  - <a id="/functions/AfterNoInput/verify/2/row/1"></a>`"unsupported capabilities"` == "Add rows for more cases. The search cannot run this rule" _[verified]_ — returned `"Add rows for more cases. The search cannot run this rule"`
  - <a id="/functions/AfterNoInput/verify/2/row/2"></a>`""` == "Add rows for more cases. The search cannot run this rule" _[verified]_ — returned `"Add rows for more cases. The search cannot run this rule"`

**Evidence:** 8 outcomes · 8 by rows · CC 8

**Mutation:** No changes tested

## Verification work

- `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` at 49:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 0, lost 0. Completed checks per assertion #1 = 200. Evaluator calls 200, reused observations 0.
- `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` arguments · routine check · reached the input budget. Population 64 before admission. Distinct inputs 15 of 15, checked 15, excluded 0, lost 0. Evaluator calls 15. Evaluator only. Sources Example 9, Boundary 5, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Docs.WeakEvidencePolicy.AfterNoInput` arguments · routine check · reached the input budget. Distinct inputs 15 of 15, checked 15, excluded 0, lost 0. Evaluator calls 15. Evaluator only. Sources Example 9, Boundary 6, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Docs.WeakEvidencePolicy.Weakest` claim at 49:3, assertion 1 bindings · proof control on prior inputs only · checked only the available bindings. Population 32 before admission. Distinct inputs 11 of 15, checked 11, excluded 0, lost 0. Evaluator calls 11. Evaluator only. Sources Example 7, Boundary 4, Draw 1. Independent draws 0. Generator 5, seed 42.
- Exploration · questions 3, failures 0, unresolved 2.
- Inputs from the budget 30. Evaluator calls 41, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.
- Claim samples 1 · evaluator calls 200, reused observations 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 28 outcomes · 28 by rows · CC 17

**Mutation:** 21 changes · 21 caught by examples

## Trust

No trust entries.

