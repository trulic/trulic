# Module: Trulic.Compiler.Analysis.ObligationPolicy

[Source file](../../src/Trulic.Compiler/Analysis/ObligationPolicy.trulic)

_Project: `src/Trulic.Compiler`_

## Rationale

> Single source of truth for the happy-path obligation of a function
> (#302, #1278): every outcome of every recorded decision in its body has
> evidence that meets the obligation, whoever's row took it, and a public
> function also owes one verify row of its own, because it is API surface
> and its page needs a worked example. A private function owes no rows of its own. ContractValidator asks the judgement
> before any row runs, and the outcome-obligation rule after the rows ran,
> through the functions generated from this module and compiled into
> Trulic.Compiler through the checked-in bootstrap snapshot (ADR-0018).
> Which outcomes are untaken is measured in C# by source coverage; the
> judgement lives here. This module also judges whether a function's row
> names an alias or record rejection outside its clause.

## Scenarios

- Own rows per visibility · `OwnRowsOwed` · verified
- Own rows before the run · `JudgeOwnRows` · verified
- Obligation after the rows ran · `JudgeRun` · verified
- Row owner boundary · `RefuseForeignOwnedRow` · verified
- Value rejection boundary · `CarriesRejectionValue` · verified
- Function check member values · `FunctionCheckReadsMemberValue` · verified

**Evidence in this build** · source `d4260b6dd816`

- **Build:** passed
- **Examples:** 26 passed ([OwnRowsOwed](Trulic.Compiler.Analysis.ObligationPolicy.md#/declarations/function/4f776e526f77734f776564) 2, [JudgeOwnRows](Trulic.Compiler.Analysis.ObligationPolicy.md#/declarations/function/4a756467654f776e526f7773) 5, [JudgeRun](Trulic.Compiler.Analysis.ObligationPolicy.md#/declarations/function/4a7564676552756e) 3, [RefuseForeignOwnedRow](Trulic.Compiler.Analysis.ObligationPolicy.md#/declarations/function/526566757365466f726569676e4f776e6564526f77) 8, [CarriesRejectionValue](Trulic.Compiler.Analysis.ObligationPolicy.md#/declarations/function/4361727269657352656a656374696f6e56616c7565) 4, [FunctionCheckReadsMemberValue](Trulic.Compiler.Analysis.ObligationPolicy.md#/declarations/function/46756e6374696f6e436865636b52656164734d656d62657256616c7565) 4)
- **Claims about all inputs:** none
- **Outcomes:** 6 of 6 with passing evidence (6 by examples: [OwnRowsOwed](Trulic.Compiler.Analysis.ObligationPolicy.md#/declarations/function/4f776e526f77734f776564) 2, [JudgeOwnRows](Trulic.Compiler.Analysis.ObligationPolicy.md#/declarations/function/4a756467654f776e526f7773) 2, [JudgeRun](Trulic.Compiler.Analysis.ObligationPolicy.md#/declarations/function/4a7564676552756e) 2)
- **Would we notice a change?** [16 changes](Trulic.Compiler.Analysis.ObligationPolicy.md#/evidence) · 12 detected · 4 equivalent
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/4f776e526f77734f776564"></a>

### `pure OwnRowsOwed`(isPublic: `Boolean`): `Integer`

The verify rows a function owes of its own: one for a public function,
none for a private one.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| isPublic is true (`isPublic`) | `1` | ["Own rows before the run", row 1](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeOwnRows/verify/1/row/1), ["Own rows before the run", row 2](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeOwnRows/verify/1/row/2), ["Own rows before the run", row 3](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeOwnRows/verify/1/row/3), ["Own rows per visibility", row 1](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/OwnRowsOwed/verify/1/row/1) |
| isPublic is false | `0` | ["Own rows before the run", row 4](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeOwnRows/verify/1/row/4), ["Own rows before the run", row 5](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeOwnRows/verify/1/row/5), ["Own rows per visibility", row 2](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/OwnRowsOwed/verify/1/row/2) |

**Called by Trulic functions:** [Trulic.Compiler.Analysis.ObligationPolicy.JudgeOwnRows](Trulic.Compiler.Analysis.ObligationPolicy.md#/declarations/function/4a756467654f776e526f7773)

**Verified behaviors:**

- **Own rows per visibility** _[verified]_ — listed examples checked
  - <a id="/functions/OwnRowsOwed/verify/1/row/1"></a>`true` == 1 _[verified]_ — returned `1`
  - <a id="/functions/OwnRowsOwed/verify/1/row/2"></a>`false` == 0 _[verified]_ — returned `0`

**Discovered limits**

Trulic found these limits in the current code. The author does not require them.

- Every result is at most 1.
- Every result is at least 0.

_Proven for every input that the rule accepts, and checked by running 200 inputs. This does not show that any input reaches 1 or 0._

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 1 change · 1 caught by examples

- `isPublic ? … -> !isPublic ? …` (occurrence 1) caught by `Trulic.Compiler.Analysis.ObligationPolicy.JudgeOwnRows` ["Own rows before the run", row 1](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeOwnRows/verify/1/row/1), `Trulic.Compiler.Analysis.ObligationPolicy.JudgeOwnRows` ["Own rows before the run", row 4](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeOwnRows/verify/1/row/4), `Trulic.Compiler.Analysis.ObligationPolicy.OwnRowsOwed` ["Own rows per visibility", row 1](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/OwnRowsOwed/verify/1/row/1), `Trulic.Compiler.Analysis.ObligationPolicy.OwnRowsOwed` ["Own rows per visibility", row 2](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/OwnRowsOwed/verify/1/row/2)

<a id="/declarations/function/4a756467654f776e526f7773"></a>

### `pure JudgeOwnRows`(isPublic: `Boolean`, ownHappyPaths: `Integer`): [HappyPathObligation](Trulic.Compiler.Analysis.ObligationPolicy.md#/declarations/union/4861707079506174684f626c69676174696f6e)

The judgement before any row runs: a function with fewer happy-path
rows of its own than it owes has nothing guarding it.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| `ownHappyPaths < OwnRowsOwed(isPublic)` | `HappyPathObligation.MissingHappyPath` | ["Own rows before the run", row 1](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeOwnRows/verify/1/row/1) |
| _otherwise_ | `HappyPathObligation.Satisfied` | ["Own rows before the run", row 2](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeOwnRows/verify/1/row/2), ["Own rows before the run", row 3](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeOwnRows/verify/1/row/3), ["Own rows before the run", row 4](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeOwnRows/verify/1/row/4), ["Own rows before the run", row 5](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeOwnRows/verify/1/row/5) |

**Calls:** [Trulic.Compiler.Analysis.ObligationPolicy.OwnRowsOwed](Trulic.Compiler.Analysis.ObligationPolicy.md#/declarations/function/4f776e526f77734f776564)

**Verified behaviors:**

- **Own rows before the run** _[verified]_ — listed examples checked
  - <a id="/functions/JudgeOwnRows/verify/1/row/1"></a>`(true, 0)` == HappyPathObligation.MissingHappyPath _[verified]_ — returned a value
  - <a id="/functions/JudgeOwnRows/verify/1/row/2"></a>`(true, 1)` == HappyPathObligation.Satisfied _[verified]_ — returned a value
  - <a id="/functions/JudgeOwnRows/verify/1/row/3"></a>`(true, 3)` == HappyPathObligation.Satisfied _[verified]_ — returned a value
  - <a id="/functions/JudgeOwnRows/verify/1/row/4"></a>`(false, 0)` == HappyPathObligation.Satisfied _[verified]_ — returned a value
  - <a id="/functions/JudgeOwnRows/verify/1/row/5"></a>`(false, 2)` == HappyPathObligation.Satisfied _[verified]_ — returned a value

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 4 changes · 4 caught by examples

- `if (ownHappyPaths < OwnRowsOwed(isPublic)) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ObligationPolicy.JudgeOwnRows` ["Own rows before the run", row 1](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeOwnRows/verify/1/row/1)
- `< -> <=` (occurrence 1) caught by `Trulic.Compiler.Analysis.ObligationPolicy.JudgeOwnRows` ["Own rows before the run", row 2](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeOwnRows/verify/1/row/2), `Trulic.Compiler.Analysis.ObligationPolicy.JudgeOwnRows` ["Own rows before the run", row 4](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeOwnRows/verify/1/row/4)
- `HappyPathObligation.MissingHappyPath -> HappyPathObligation.Satisfied` (occurrence 1) caught by `Trulic.Compiler.Analysis.ObligationPolicy.JudgeOwnRows` ["Own rows before the run", row 1](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeOwnRows/verify/1/row/1)
- `HappyPathObligation.Satisfied -> HappyPathObligation.MissingHappyPath` (occurrence 1) caught by `Trulic.Compiler.Analysis.ObligationPolicy.JudgeOwnRows` ["Own rows before the run", row 2](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeOwnRows/verify/1/row/2), `Trulic.Compiler.Analysis.ObligationPolicy.JudgeOwnRows` ["Own rows before the run", row 3](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeOwnRows/verify/1/row/3), `Trulic.Compiler.Analysis.ObligationPolicy.JudgeOwnRows` ["Own rows before the run", row 4](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeOwnRows/verify/1/row/4), `Trulic.Compiler.Analysis.ObligationPolicy.JudgeOwnRows` ["Own rows before the run", row 5](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeOwnRows/verify/1/row/5)

<a id="/declarations/function/4a7564676552756e"></a>

### `pure JudgeRun`(untakenOutcomes: `Integer`): [HappyPathObligation](Trulic.Compiler.Analysis.ObligationPolicy.md#/declarations/union/4861707079506174684f626c69676174696f6e)

The judgement after the rows ran: every outcome requires evidence,
regardless of visibility or the number of rows that ran the body.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| untakenOutcomes is greater than 0 (`untakenOutcomes > 0`) | `HappyPathObligation.UntakenOutcomes(untakenOutcomes)` | ["Obligation after the rows ran", row 2](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeRun/verify/1/row/2), ["Obligation after the rows ran", row 3](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeRun/verify/1/row/3) |
| untakenOutcomes is at most 0 | `HappyPathObligation.Satisfied` | ["Obligation after the rows ran", row 1](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeRun/verify/1/row/1) |

**Verified behaviors:**

- **Obligation after the rows ran** _[verified]_ — listed examples checked
  - <a id="/functions/JudgeRun/verify/1/row/1"></a>`0` == HappyPathObligation.Satisfied _[verified]_ — returned a value
  - <a id="/functions/JudgeRun/verify/1/row/2"></a>`1` == HappyPathObligation.UntakenOutcomes(1) _[verified]_ — returned a value
  - <a id="/functions/JudgeRun/verify/1/row/3"></a>`2` == HappyPathObligation.UntakenOutcomes(2) _[verified]_ — returned a value

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/4a7564676552756e/questions/A5A442F64F50A8A26F785564BAF12602922B480EBACC050DA5B3A6E2638FDFCA"></a>**Should JudgeRun return a value when untakenOutcomes is -1?**
  `JudgeRun(-1)` returned `HappyPathObligation.Satisfied`. Based on ["Obligation after the rows ran", row 1](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeRun/verify/1/row/1).

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 3 changes · 3 caught by examples

- `if (untakenOutcomes > 0) { … } -> (removed)` (occurrence 1) caught by `Trulic.Compiler.Analysis.ObligationPolicy.JudgeRun` ["Obligation after the rows ran", row 2](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeRun/verify/1/row/2), `Trulic.Compiler.Analysis.ObligationPolicy.JudgeRun` ["Obligation after the rows ran", row 3](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeRun/verify/1/row/3)
- `> -> >=` (occurrence 1) caught by `Trulic.Compiler.Analysis.ObligationPolicy.JudgeRun` ["Obligation after the rows ran", row 1](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeRun/verify/1/row/1)
- `HappyPathObligation.Satisfied -> HappyPathObligation.MissingHappyPath` (occurrence 1) caught by `Trulic.Compiler.Analysis.ObligationPolicy.JudgeRun` ["Obligation after the rows ran", row 1](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/JudgeRun/verify/1/row/1)

<a id="/declarations/function/526566757365466f726569676e4f776e6564526f77"></a>

### `pure RefuseForeignOwnedRow`(isFunction: `Boolean`, isForeign: `Boolean`, isOwned: `Boolean`): `Boolean`

An alias or record rejection outside a function's clause is not a false claim.

**Rule:** `isFunction && isForeign && isOwned`

**Verified behaviors:**

- **Row owner boundary** _[verified]_ — listed examples checked
  - `(isFunction: false, isForeign: false, isOwned: false)` == false _[verified]_ — returned a value
  - <a id="/functions/RefuseForeignOwnedRow/verify/1/row/2"></a>`(isFunction: false, isForeign: false, isOwned: true)` == false _[verified]_ — returned a value
  - `(isFunction: false, isForeign: true, isOwned: false)` == false _[verified]_ — returned a value
  - <a id="/functions/RefuseForeignOwnedRow/verify/1/row/4"></a>`(isFunction: false, isForeign: true, isOwned: true)` == false _[verified]_ — returned a value
  - `(isFunction: true, isForeign: false, isOwned: false)` == false _[verified]_ — returned a value
  - <a id="/functions/RefuseForeignOwnedRow/verify/1/row/6"></a>`(isFunction: true, isForeign: false, isOwned: true)` == false _[verified]_ — returned a value
  - <a id="/functions/RefuseForeignOwnedRow/verify/1/row/7"></a>`(isFunction: true, isForeign: true, isOwned: false)` == false _[verified]_ — returned a value
  - `(isFunction: true, isForeign: true, isOwned: true)` == true _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 4 changes · 2 caught by examples · 2 proved equivalent

- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Analysis.ObligationPolicy.RefuseForeignOwnedRow` ["Row owner boundary", row 2](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/RefuseForeignOwnedRow/verify/1/row/2), `Trulic.Compiler.Analysis.ObligationPolicy.RefuseForeignOwnedRow` ["Row owner boundary", row 4](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/RefuseForeignOwnedRow/verify/1/row/4), `Trulic.Compiler.Analysis.ObligationPolicy.RefuseForeignOwnedRow` ["Row owner boundary", row 6](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/RefuseForeignOwnedRow/verify/1/row/6), `Trulic.Compiler.Analysis.ObligationPolicy.RefuseForeignOwnedRow` ["Row owner boundary", row 7](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/RefuseForeignOwnedRow/verify/1/row/7)
- `&& -> ||` (occurrence 2) caught by `Trulic.Compiler.Analysis.ObligationPolicy.RefuseForeignOwnedRow` ["Row owner boundary", row 4](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/RefuseForeignOwnedRow/verify/1/row/4), `Trulic.Compiler.Analysis.ObligationPolicy.RefuseForeignOwnedRow` ["Row owner boundary", row 6](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/RefuseForeignOwnedRow/verify/1/row/6)

<a id="/declarations/function/4361727269657352656a656374696f6e56616c7565"></a>

### `pure CarriesRejectionValue`(isError: `Boolean`, carriesEveryMember: `Boolean`): `Boolean`

A rejection value must be an error whose members the clause carries.

**Rule:** `isError && carriesEveryMember`

**Verified behaviors:**

- **Value rejection boundary** _[verified]_ — listed examples checked
  - `(isError: false, carriesEveryMember: false)` == false _[verified]_ — returned a value
  - <a id="/functions/CarriesRejectionValue/verify/1/row/2"></a>`(isError: false, carriesEveryMember: true)` == false _[verified]_ — returned a value
  - <a id="/functions/CarriesRejectionValue/verify/1/row/3"></a>`(isError: true, carriesEveryMember: false)` == false _[verified]_ — returned a value
  - `(isError: true, carriesEveryMember: true)` == true _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 2 changes · 1 caught by examples · 1 proved equivalent

- `&& -> ||` (occurrence 1) caught by `Trulic.Compiler.Analysis.ObligationPolicy.CarriesRejectionValue` ["Value rejection boundary", row 2](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/CarriesRejectionValue/verify/1/row/2), `Trulic.Compiler.Analysis.ObligationPolicy.CarriesRejectionValue` ["Value rejection boundary", row 3](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/CarriesRejectionValue/verify/1/row/3)

<a id="/declarations/function/46756e6374696f6e436865636b52656164734d656d62657256616c7565"></a>

### `pure FunctionCheckReadsMemberValue`(isMemberAccess: `Boolean`, isBoundValuePath: `Boolean`): `Boolean`

Function checks read members of bound values without admitting bare parameter heads.

**Rule:** `isMemberAccess || isBoundValuePath`

**Verified behaviors:**

- **Function check member values** _[verified]_ — listed examples checked
  - `(isMemberAccess: false, isBoundValuePath: false)` == false _[verified]_ — returned a value
  - <a id="/functions/FunctionCheckReadsMemberValue/verify/1/row/2"></a>`(isMemberAccess: false, isBoundValuePath: true)` == true _[verified]_ — returned a value
  - <a id="/functions/FunctionCheckReadsMemberValue/verify/1/row/3"></a>`(isMemberAccess: true, isBoundValuePath: false)` == true _[verified]_ — returned a value
  - `(isMemberAccess: true, isBoundValuePath: true)` == true _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 2 changes · 1 caught by examples · 1 proved equivalent

- `|| -> &&` (occurrence 1) caught by `Trulic.Compiler.Analysis.ObligationPolicy.FunctionCheckReadsMemberValue` ["Function check member values", row 2](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/FunctionCheckReadsMemberValue/verify/1/row/2), `Trulic.Compiler.Analysis.ObligationPolicy.FunctionCheckReadsMemberValue` ["Function check member values", row 3](Trulic.Compiler.Analysis.ObligationPolicy.md#/functions/FunctionCheckReadsMemberValue/verify/1/row/3)

## Unions

<a id="/declarations/union/4861707079506174684f626c69676174696f6e"></a>

### `HappyPathObligation`

What a function's verify rows leave owed.

- **`Satisfied`** — Nothing is owed.
- **`MissingHappyPath`** — No row guards the body (TRULIC3001).
- **`UntakenOutcomes`(Count: `Integer`)** — Outcomes no row, proof or sample takes (one TRULIC3005 each).

## Verification work

- `Trulic.Compiler.Analysis.ObligationPolicy.JudgeOwnRows` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 5, Boundary 10, Draw 6. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.ObligationPolicy.JudgeRun` arguments · routine check · reached the input budget. Distinct inputs 16 of 16, checked 16, excluded 0, lost 0. Evaluator calls 16. Evaluator only. Sources Example 3, Boundary 7, Draw 10. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.ObligationPolicy.OwnRowsOwed` arguments · routine check · checked the full admitted domain. Population 2 before admission. Distinct inputs 2 of 2, checked 2, excluded 0, lost 0. Evaluator calls 2. Evaluator only. Sources Example 2, Trace 1, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.ObligationPolicy.RefuseForeignOwnedRow` arguments · routine check · checked the full admitted domain. Population 8 before admission. Distinct inputs 8 of 8, checked 8, excluded 0, lost 0. Evaluator calls 8. Evaluator only. Sources Example 8, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.ObligationPolicy.CarriesRejectionValue` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- `Trulic.Compiler.Analysis.ObligationPolicy.FunctionCheckReadsMemberValue` arguments · routine check · checked the full admitted domain. Population 4 before admission. Distinct inputs 4 of 4, checked 4, excluded 0, lost 0. Evaluator calls 4. Evaluator only. Sources Example 4, Draw 1. Independent draws 1. Generator 5, seed 42.
- Exploration · questions 6, failures 0, unresolved 2.
- Inputs from the budget 50. Evaluator calls 50, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 6 outcomes · 6 by rows · CC 9

**Mutation:** 16 changes · 12 caught by examples · 4 proved equivalent

## Trust

No trust entries.

