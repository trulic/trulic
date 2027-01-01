# Module: Trulic.Verification.ChangePolicy

[Source file](../../src/Trulic.Verification/ChangePolicy.trulic)

_Project: `src/Trulic.Verification`_

## Scenarios

- every overlap · `Applies` · verified
- the required answer can already hold · `Satisfies` · verified
- a change outside the requirement · `Satisfies` · verified
- a gap rules out success · `Conclude` · verified

**Evidence in this build** · source `3812ced1e10c`

- **Build:** passed
- **Examples:** 16 passed ([Applies](Trulic.Verification.ChangePolicy.md#/declarations/function/4170706c696573) 4, [Satisfies](Trulic.Verification.ChangePolicy.md#/declarations/function/536174697366696573) 8, [Conclude](Trulic.Verification.ChangePolicy.md#/declarations/function/436f6e636c756465) 4)
- **Claims about all inputs:** none
- **Outcomes:** 11 of 11 with passing evidence (11 by examples: [Applies](Trulic.Verification.ChangePolicy.md#/declarations/function/4170706c696573) 4, [Satisfies](Trulic.Verification.ChangePolicy.md#/declarations/function/536174697366696573) 3, [Conclude](Trulic.Verification.ChangePolicy.md#/declarations/function/436f6e636c756465) 4)
- **Would we notice a change?** [15 changes](Trulic.Verification.ChangePolicy.md#/evidence) · 15 detected
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/4170706c696573"></a>

### `pure Applies`(required: `Boolean`, permitted: `Boolean`): [Condition](Trulic.Verification.ChangePolicy.md#/declarations/enum/436f6e646974696f6e)

A permission cannot excuse a missing required result.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| required is true (`required`) | `Condition.Required` | ["every overlap", row 1](Trulic.Verification.ChangePolicy.md#/functions/Applies/verify/1/row/1), ["every overlap", row 2](Trulic.Verification.ChangePolicy.md#/functions/Applies/verify/1/row/2) |
| required is false | `permitted ? Condition.Permitted : Condition.Preserve` | ["every overlap", row 3](Trulic.Verification.ChangePolicy.md#/functions/Applies/verify/1/row/3), ["every overlap", row 4](Trulic.Verification.ChangePolicy.md#/functions/Applies/verify/1/row/4) |

**Verified behaviors:**

- **every overlap** _[verified]_ — listed examples checked
  - <a id="/functions/Applies/verify/1/row/1"></a>`(required: true, permitted: true)` == Condition.Required _[verified]_ — returned a value
  - <a id="/functions/Applies/verify/1/row/2"></a>`(required: true, permitted: false)` == Condition.Required _[verified]_ — returned a value
  - <a id="/functions/Applies/verify/1/row/3"></a>`(required: false, permitted: true)` == Condition.Permitted _[verified]_ — returned a value
  - <a id="/functions/Applies/verify/1/row/4"></a>`(required: false, permitted: false)` == Condition.Preserve _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 6 changes · 6 caught by examples

- `(required: Boolean, permitted: Boolean) -> (permitted: Boolean, required: Boolean)` (occurrence 1) caught by `Trulic.Verification.ChangePolicy.Applies` ["every overlap", row 2](Trulic.Verification.ChangePolicy.md#/functions/Applies/verify/1/row/2), `Trulic.Verification.ChangePolicy.Applies` ["every overlap", row 3](Trulic.Verification.ChangePolicy.md#/functions/Applies/verify/1/row/3)
- `if (required) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ChangePolicy.Applies` ["every overlap", row 1](Trulic.Verification.ChangePolicy.md#/functions/Applies/verify/1/row/1), `Trulic.Verification.ChangePolicy.Applies` ["every overlap", row 2](Trulic.Verification.ChangePolicy.md#/functions/Applies/verify/1/row/2)
- `Condition.Required -> Condition.Permitted` (occurrence 1) caught by `Trulic.Verification.ChangePolicy.Applies` ["every overlap", row 1](Trulic.Verification.ChangePolicy.md#/functions/Applies/verify/1/row/1), `Trulic.Verification.ChangePolicy.Applies` ["every overlap", row 2](Trulic.Verification.ChangePolicy.md#/functions/Applies/verify/1/row/2)
- `permitted ? … -> !permitted ? …` (occurrence 1) caught by `Trulic.Verification.ChangePolicy.Applies` ["every overlap", row 3](Trulic.Verification.ChangePolicy.md#/functions/Applies/verify/1/row/3), `Trulic.Verification.ChangePolicy.Applies` ["every overlap", row 4](Trulic.Verification.ChangePolicy.md#/functions/Applies/verify/1/row/4)
- `Condition.Permitted -> Condition.Preserve` (occurrence 1) caught by `Trulic.Verification.ChangePolicy.Applies` ["every overlap", row 3](Trulic.Verification.ChangePolicy.md#/functions/Applies/verify/1/row/3)
- `Condition.Preserve -> Condition.Required` (occurrence 1) caught by `Trulic.Verification.ChangePolicy.Applies` ["every overlap", row 4](Trulic.Verification.ChangePolicy.md#/functions/Applies/verify/1/row/4)

<a id="/declarations/function/536174697366696573"></a>

### `pure Satisfies`(condition: [Condition](Trulic.Verification.ChangePolicy.md#/declarations/enum/436f6e646974696f6e), expected: `Boolean`, same: `Boolean`, bothReturned: `Boolean`): `Boolean`

Permission covers different successful answers. A rejection must retain every detail.

**Rule:** cases of `condition`

| case | result | shown by |
|---|---|---|
| `Required` | `expected` | ["the required answer can already hold", row 1](Trulic.Verification.ChangePolicy.md#/functions/Satisfies/verify/1/row/1), ["the required answer can already hold", row 2](Trulic.Verification.ChangePolicy.md#/functions/Satisfies/verify/1/row/2), ["the required answer can already hold", row 3](Trulic.Verification.ChangePolicy.md#/functions/Satisfies/verify/1/row/3) |
| `Permitted` | `bothReturned \|\| same` | ["a change outside the requirement", row 1](Trulic.Verification.ChangePolicy.md#/functions/Satisfies/verify/2/row/1), ["a change outside the requirement", row 2](Trulic.Verification.ChangePolicy.md#/functions/Satisfies/verify/2/row/2), ["a change outside the requirement", row 3](Trulic.Verification.ChangePolicy.md#/functions/Satisfies/verify/2/row/3) |
| `Preserve` | `same` | ["a change outside the requirement", row 4](Trulic.Verification.ChangePolicy.md#/functions/Satisfies/verify/2/row/4), ["a change outside the requirement", row 5](Trulic.Verification.ChangePolicy.md#/functions/Satisfies/verify/2/row/5) |

**Verified behaviors:**

- **the required answer can already hold** _[verified]_ — listed examples checked
  - <a id="/functions/Satisfies/verify/1/row/1"></a>`(Condition.Required, expected: true, same: true, bothReturned: true)` == true _[verified]_ — returned a value
  - <a id="/functions/Satisfies/verify/1/row/2"></a>`(Condition.Required, expected: false, same: true, bothReturned: true)` == false _[verified]_ — returned a value
  - <a id="/functions/Satisfies/verify/1/row/3"></a>`(Condition.Required, expected: true, same: false, bothReturned: false)` == true _[verified]_ — returned a value
- **a change outside the requirement** _[verified]_ — listed examples checked
  - <a id="/functions/Satisfies/verify/2/row/1"></a>`(Condition.Permitted, expected: false, same: false, bothReturned: true)` == true _[verified]_ — returned a value
  - <a id="/functions/Satisfies/verify/2/row/2"></a>`(Condition.Permitted, expected: false, same: true, bothReturned: false)` == true _[verified]_ — returned a value
  - <a id="/functions/Satisfies/verify/2/row/3"></a>`(Condition.Permitted, expected: false, same: false, bothReturned: false)` == false _[verified]_ — returned a value
  - <a id="/functions/Satisfies/verify/2/row/4"></a>`(Condition.Preserve, expected: false, same: true, bothReturned: false)` == true _[verified]_ — returned a value
  - <a id="/functions/Satisfies/verify/2/row/5"></a>`(Condition.Preserve, expected: false, same: false, bothReturned: true)` == false _[verified]_ — returned a value

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 3 changes · 3 caught by examples

- `(expected: Boolean, same: Boolean) -> (same: Boolean, expected: Boolean)` (occurrence 1) caught by `Trulic.Verification.ChangePolicy.Satisfies` ["a change outside the requirement", row 2](Trulic.Verification.ChangePolicy.md#/functions/Satisfies/verify/2/row/2), `Trulic.Verification.ChangePolicy.Satisfies` ["a change outside the requirement", row 4](Trulic.Verification.ChangePolicy.md#/functions/Satisfies/verify/2/row/4), `Trulic.Verification.ChangePolicy.Satisfies` ["the required answer can already hold", row 2](Trulic.Verification.ChangePolicy.md#/functions/Satisfies/verify/1/row/2), `Trulic.Verification.ChangePolicy.Satisfies` ["the required answer can already hold", row 3](Trulic.Verification.ChangePolicy.md#/functions/Satisfies/verify/1/row/3)
- `(same: Boolean, bothReturned: Boolean) -> (bothReturned: Boolean, same: Boolean)` (occurrence 1) caught by `Trulic.Verification.ChangePolicy.Satisfies` ["a change outside the requirement", row 4](Trulic.Verification.ChangePolicy.md#/functions/Satisfies/verify/2/row/4), `Trulic.Verification.ChangePolicy.Satisfies` ["a change outside the requirement", row 5](Trulic.Verification.ChangePolicy.md#/functions/Satisfies/verify/2/row/5)
- `|| -> &&` (occurrence 1) caught by `Trulic.Verification.ChangePolicy.Satisfies` ["a change outside the requirement", row 1](Trulic.Verification.ChangePolicy.md#/functions/Satisfies/verify/2/row/1), `Trulic.Verification.ChangePolicy.Satisfies` ["a change outside the requirement", row 2](Trulic.Verification.ChangePolicy.md#/functions/Satisfies/verify/2/row/2)

<a id="/declarations/function/436f6e636c756465"></a>

### `pure Conclude`(violation: `Boolean`, complete: `Boolean`): [Verdict](Trulic.Verification.ChangePolicy.md#/declarations/enum/56657264696374)

A replayed violation stands even if another check could not finish.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| violation is true (`violation`) | `Verdict.Violated` | ["a gap rules out success", row 1](Trulic.Verification.ChangePolicy.md#/functions/Conclude/verify/1/row/1), ["a gap rules out success", row 2](Trulic.Verification.ChangePolicy.md#/functions/Conclude/verify/1/row/2) |
| violation is false | `complete ? Verdict.Satisfied : Verdict.Unresolved` | ["a gap rules out success", row 3](Trulic.Verification.ChangePolicy.md#/functions/Conclude/verify/1/row/3), ["a gap rules out success", row 4](Trulic.Verification.ChangePolicy.md#/functions/Conclude/verify/1/row/4) |

**Verified behaviors:**

- **a gap rules out success** _[verified]_ — listed examples checked
  - <a id="/functions/Conclude/verify/1/row/1"></a>`(violation: true, complete: true)` == Verdict.Violated _[verified]_ — returned a value
  - <a id="/functions/Conclude/verify/1/row/2"></a>`(violation: true, complete: false)` == Verdict.Violated _[verified]_ — returned a value
  - <a id="/functions/Conclude/verify/1/row/3"></a>`(violation: false, complete: true)` == Verdict.Satisfied _[verified]_ — returned a value
  - <a id="/functions/Conclude/verify/1/row/4"></a>`(violation: false, complete: false)` == Verdict.Unresolved _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 6 changes · 6 caught by examples

- `(violation: Boolean, complete: Boolean) -> (complete: Boolean, violation: Boolean)` (occurrence 1) caught by `Trulic.Verification.ChangePolicy.Conclude` ["a gap rules out success", row 2](Trulic.Verification.ChangePolicy.md#/functions/Conclude/verify/1/row/2), `Trulic.Verification.ChangePolicy.Conclude` ["a gap rules out success", row 3](Trulic.Verification.ChangePolicy.md#/functions/Conclude/verify/1/row/3)
- `if (violation) { … } -> (removed)` (occurrence 1) caught by `Trulic.Verification.ChangePolicy.Conclude` ["a gap rules out success", row 1](Trulic.Verification.ChangePolicy.md#/functions/Conclude/verify/1/row/1), `Trulic.Verification.ChangePolicy.Conclude` ["a gap rules out success", row 2](Trulic.Verification.ChangePolicy.md#/functions/Conclude/verify/1/row/2)
- `Verdict.Violated -> Verdict.Unresolved` (occurrence 1) caught by `Trulic.Verification.ChangePolicy.Conclude` ["a gap rules out success", row 1](Trulic.Verification.ChangePolicy.md#/functions/Conclude/verify/1/row/1), `Trulic.Verification.ChangePolicy.Conclude` ["a gap rules out success", row 2](Trulic.Verification.ChangePolicy.md#/functions/Conclude/verify/1/row/2)
- `complete ? … -> !complete ? …` (occurrence 1) caught by `Trulic.Verification.ChangePolicy.Conclude` ["a gap rules out success", row 3](Trulic.Verification.ChangePolicy.md#/functions/Conclude/verify/1/row/3), `Trulic.Verification.ChangePolicy.Conclude` ["a gap rules out success", row 4](Trulic.Verification.ChangePolicy.md#/functions/Conclude/verify/1/row/4)
- `Verdict.Satisfied -> Verdict.Violated` (occurrence 1) caught by `Trulic.Verification.ChangePolicy.Conclude` ["a gap rules out success", row 3](Trulic.Verification.ChangePolicy.md#/functions/Conclude/verify/1/row/3)
- `Verdict.Unresolved -> Verdict.Satisfied` (occurrence 1) caught by `Trulic.Verification.ChangePolicy.Conclude` ["a gap rules out success", row 4](Trulic.Verification.ChangePolicy.md#/functions/Conclude/verify/1/row/4)

## Enums

<a id="/declarations/enum/436f6e646974696f6e"></a>

### `Condition`

| Member | Value | Wire string |
|---|---|---|
| `Required` | 0 | `Required` |
| `Permitted` | 1 | `Permitted` |
| `Preserve` | 2 | `Preserve` |

<a id="/declarations/enum/56657264696374"></a>

### `Verdict`

| Member | Value | Wire string |
|---|---|---|
| `Satisfied` | 0 | `Satisfied` |
| `Violated` | 1 | `Violated` |
| `Unresolved` | 2 | `Unresolved` |

## Verification work

- `Trulic.Verification.ChangePolicy.Applies` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Verification.ChangePolicy.Satisfies` arguments · routine check · checked the full admitted domain. Population 24 before admission. Distinct inputs 24 of 24, checked 24, excluded 0, lost 0. Evaluator calls 24. Evaluator only. Sources Example 8, Enumeration 24, Draw 2. Independent draws 2. Generator 5, seed 42.
- `Trulic.Verification.ChangePolicy.Conclude` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 3, failures 0, unresolved 0.
- Inputs from the budget 32. Evaluator calls 32, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 11 outcomes · 11 by rows · CC 9

**Mutation:** 15 changes · 15 caught by examples

## Trust

No trust entries.

