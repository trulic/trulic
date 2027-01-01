# Module: Examples.PropertyVerification

[Source file](../../examples/PropertyVerification.trulic)

_Project: `examples`_

## Rationale

> A `verify` block with `forall` is Trulic's property-based
> verification surface. It states a claim over a function's
> inputs, and two tiers answer it, in order.
> 
> - Z3 tries exact typed arithmetic first. Rational uses an
>   overapproximation in Real; Integer and Decimal retain their
>   representation constraints. Concrete failures require exact
>   Rational witnesses. Checked overflow and explicit conversion
>   failures prevent a claim from being proved (ADR-0009).
> - When Z3 refuses, a randomised sampler with a deterministic
>   seed tries it. A sampled claim means "no counter-example in
>   N seeded cases", never "proven", and the refusal still warns.
> 
> Together they extend `verify`'s by-row enumeration to whole
> input domains without leaving the language.

## Guarantees

- doubling equals self addition · `Double` · proven
- addition commutes · `Sum` · proven
- adding zero reaches no defect · `Sum` · proven
- non-negative input passes through unchanged · `Abs` · proven
- zero rate is the identity · `ApplyDiscount` · proven
- non-negative rate never inflates a non-negative amount · `ApplyDiscount` · proven

## Scenarios

- limits of a doubled integer · `Double` · verified
- concrete case · `Sum` · verified
- only the smallest integer has no positive counterpart · `Abs` · verified
- 10% off 100 · `ApplyDiscount` · verified
- both bounds belong to the range · `Amount` · verified

**Evidence in this build** · source `de2b5908e2fc`

- **Build:** passed
- **Examples:** 14 passed ([Double](Examples.PropertyVerification.md#/declarations/function/446f75626c65) 5, [Sum](Examples.PropertyVerification.md#/declarations/function/53756d) 1, [Abs](Examples.PropertyVerification.md#/declarations/function/416273) 3, [ApplyDiscount](Examples.PropertyVerification.md#/declarations/function/4170706c79446973636f756e74) 1, [Amount](Examples.PropertyVerification.md#/declarations/alias/416d6f756e74) 4)
- **Claims about all inputs:** 6 proven: [Double “doubling equals self addition”](Examples.PropertyVerification.md#/functions/Double/forall/1) `forall (n) where n >= DoubleMin && n <= DoubleMax`, [Sum “addition commutes”](Examples.PropertyVerification.md#/functions/Sum/forall/1) `forall (a, b)`, [Sum “adding zero reaches no defect”](Examples.PropertyVerification.md#/functions/Sum/forall/2) `forall (a)`, [Abs “non-negative input passes through unchanged”](Examples.PropertyVerification.md#/functions/Abs/forall/1) `forall (n: Integer) where n >= 0`, [ApplyDiscount “zero rate is the identity”](Examples.PropertyVerification.md#/functions/ApplyDiscount/forall/1) `forall (amount)`, [ApplyDiscount “non-negative rate never inflates a non-negative amount”](Examples.PropertyVerification.md#/functions/ApplyDiscount/forall/2) `forall (amount, rate) where amount >= 0.0 && rate >= 0.0 && rate <= 1.0`
- **Outcomes:** 12 of 12 with passing evidence (11 by examples: [Double](Examples.PropertyVerification.md#/declarations/function/446f75626c65) 4, [Amount](Examples.PropertyVerification.md#/declarations/alias/416d6f756e74) 4, [Abs](Examples.PropertyVerification.md#/declarations/function/416273) 3 · 1 by proof: [Abs](Examples.PropertyVerification.md#/declarations/function/416273) 1)
- **Would we notice a change?** [19 changes](Examples.PropertyVerification.md#/evidence) · 18 detected · 1 equivalent
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/446f75626c65"></a>

### `pure Double`(n: `Integer`): `Integer`

Double a number if the result fits in an Integer. The check protects
every call. The claim compares multiplication and addition on that range.

**Rejects:** [IntegerError](Examples.PropertyVerification.md#/declarations/error/496e74656765724572726f72)

**Preconditions:**

- `n >= DoubleMin && n <= DoubleMax` rejects `IntegerError.ResultOutOfRange`

**Rule:** `n * 2`

**Reads constants:** [Examples.PropertyVerification.DoubleMax](Examples.PropertyVerification.md#/declarations/const/446f75626c654d6178) = `4611686018427387903`, [Examples.PropertyVerification.DoubleMin](Examples.PropertyVerification.md#/declarations/const/446f75626c654d696e) = `-4611686018427387904`

**Verified behaviors:**

- **limits of a doubled integer** _[verified]_ — listed examples checked
  - <a id="/functions/Double/verify/1/row/1"></a>`-4611686018427387905` rejects IntegerError.ResultOutOfRange _[verified]_ — rejected
  - <a id="/functions/Double/verify/1/row/2"></a>`-4611686018427387904` == -9223372036854775808 _[verified]_ — returned a value
  - <a id="/functions/Double/verify/1/row/3"></a>`3` == 6 _[verified]_ — returned a value
  - <a id="/functions/Double/verify/1/row/4"></a>`4611686018427387903` == 9223372036854775806 _[verified]_ — returned a value
  - `4611686018427387904` rejects IntegerError.ResultOutOfRange _[verified]_ — rejected

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/446f75626c65/questions/C8047950C32457DA8A35F5B77B2CA2F789E01564C84F7E8E240452E000C35271"></a>**Should Double return a value when n is -1?**
  `Double(-1)` returned `-2`. Based on ["limits of a doubled integer", row 1](Examples.PropertyVerification.md#/functions/Double/verify/1/row/1).
- <a id="/declarations/function/446f75626c65/questions/58702FADD6A495A9FD124873425553CB6A2FB9DE2B656FCD5325659FF28DDFCC"></a>**What should Double do when n is 0?**
  `Double(0)` returned `0`. Based on ["limits of a doubled integer", row 1](Examples.PropertyVerification.md#/functions/Double/verify/1/row/1).
- <a id="/declarations/function/446f75626c65/questions/8766FDEE5CCFED986AA13887AA9D9D5D2769D92E246331A7015C17EEC7BEB44E"></a>**What should Double do when n is 1?**
  `Double(1)` returned `2`. Based on ["limits of a doubled integer", row 1](Examples.PropertyVerification.md#/functions/Double/verify/1/row/1).
- <a id="/declarations/function/446f75626c65/questions/D210FB81EE39C2F51B14FCD08F1586ADBBAE0454E13E23DEE6967C535DC226EB"></a>**Should Double return a value when n is -4611686018427387903?**
  `Double(-4611686018427387903)` returned `-9223372036854775806`. Based on ["limits of a doubled integer", row 1](Examples.PropertyVerification.md#/functions/Double/verify/1/row/1).

**Claims about all inputs:**

- <a id="/functions/Double/forall/1"></a>**doubling equals self addition** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (n) where n >= DoubleMin && n <= DoubleMax`
  - Row 1 excludes inputs that `Examples.PropertyVerification.Double` rejects (line 45, column 5).
  - `n` == n + n — inferred: `n: Integer`, `n + n: Integer`

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 6 changes · 3 caught by examples · 3 caused runtime errors

- `>= -> >` (occurrence 1) caught by `Examples.PropertyVerification.Double` ["limits of a doubled integer", row 2](Examples.PropertyVerification.md#/functions/Double/verify/1/row/2)
- `<= -> <` (occurrence 1) caught by `Examples.PropertyVerification.Double` ["limits of a doubled integer", row 4](Examples.PropertyVerification.md#/functions/Double/verify/1/row/4)
- `* -> +` (occurrence 1) caught by `Examples.PropertyVerification.Double` ["limits of a doubled integer", row 2](Examples.PropertyVerification.md#/functions/Double/verify/1/row/2), `Examples.PropertyVerification.Double` ["limits of a doubled integer", row 3](Examples.PropertyVerification.md#/functions/Double/verify/1/row/3), `Examples.PropertyVerification.Double` ["limits of a doubled integer", row 4](Examples.PropertyVerification.md#/functions/Double/verify/1/row/4)

<a id="/declarations/function/53756d"></a>

### `pure Sum`(a: [Amount](Examples.PropertyVerification.md#/declarations/alias/416d6f756e74), b: [Amount](Examples.PropertyVerification.md#/declarations/alias/416d6f756e74)): `Rational`

Exact addition commutes and preserves every supplied Decimal digit.
The result remains Rational until an explicit representation conversion.

**Rule:** `a + b`

**Verified behaviors:**

- **concrete case** _[verified]_ — listed examples checked
  - <a id="/functions/Sum/verify/1/row/1"></a>`(a: 1.50, b: 2.50)` == 4.00 _[verified]_ — returned a value

**Claims about all inputs:**

- <a id="/functions/Sum/forall/1"></a>**addition commutes** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (a, b)`
  - `(a, b)` == it(b, a) — inferred: `a: Amount`, `b: Amount`, `it(b, a): Rational`
- <a id="/functions/Sum/forall/2"></a>**adding zero reaches no defect** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (a)`
  - `(a, 0.0)` == a + 0.0 — inferred: `a: Amount`, `a + 0.0: Rational`

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 caught by examples

- `+ -> -` (occurrence 1) caught by `Examples.PropertyVerification.Sum` ["concrete case", row 1](Examples.PropertyVerification.md#/functions/Sum/verify/1/row/1)

<a id="/declarations/function/416273"></a>

### `pure Abs`(n: `Integer`): `Integer`

`where` narrows the universe the claim quantifies over: a
non-negative input must pass through `Abs` unchanged. The
explicitly typed binding form (`n: Integer`) is how to
quantify over a type that isn't a parameter of the function.

**Rejects:** [IntegerError](Examples.PropertyVerification.md#/declarations/error/496e74656765724572726f72)

**Preconditions:**

- `n != -9223372036854775808` rejects `IntegerError.ResultOutOfRange`

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| n is less than 0 (`n < 0`) | `0 - n` | ["only the smallest integer has no positive counterpart", row 2](Examples.PropertyVerification.md#/functions/Abs/verify/1/row/2), ["only the smallest integer has no positive counterpart", row 3](Examples.PropertyVerification.md#/functions/Abs/verify/1/row/3) |
| n is at least 0 | `n` | no row; ["non-negative input passes through unchanged", proof](Examples.PropertyVerification.md#/functions/Abs/forall/1) |

**Verified behaviors:**

- **only the smallest integer has no positive counterpart** _[verified]_ — listed examples checked
  - <a id="/functions/Abs/verify/1/row/1"></a>`-9223372036854775808` rejects IntegerError.ResultOutOfRange _[verified]_ — rejected
  - <a id="/functions/Abs/verify/1/row/2"></a>`-9223372036854775807` == 9223372036854775807 _[verified]_ — returned a value
  - <a id="/functions/Abs/verify/1/row/3"></a>`-5` == 5 _[verified]_ — returned a value

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/416273/questions/29A6313734D55D8482B5AB78A7C9C5EFAF35BDB95A50E2CD312E4B36E538D366"></a>**Should Abs return a value when n is -1?**
  `Abs(-1)` returned `1`. Based on ["only the smallest integer has no positive counterpart", row 1](Examples.PropertyVerification.md#/functions/Abs/verify/1/row/1).
- <a id="/declarations/function/416273/questions/CDD74E24D1ECF01D49CA9BCA5D98E1B9317C1FC2C850F11E62ECDEFC10496477"></a>**What should Abs do when n is 0?**
  `Abs(0)` returned `0`. Based on ["only the smallest integer has no positive counterpart", row 1](Examples.PropertyVerification.md#/functions/Abs/verify/1/row/1).
- <a id="/declarations/function/416273/questions/404C515303E4674C73E586C6D991F796A1058C705C6789F8FE02DDE7F857DB6E"></a>**What should Abs do when n is 1?**
  `Abs(1)` returned `1`. Based on ["only the smallest integer has no positive counterpart", row 1](Examples.PropertyVerification.md#/functions/Abs/verify/1/row/1).

**Claims about all inputs:**

- <a id="/functions/Abs/forall/1"></a>**non-negative input passes through unchanged** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (n: Integer) where n >= 0`
  - Row 1 excludes inputs that `Examples.PropertyVerification.Abs` rejects (line 99, column 5).
  - `n` == n — inferred: `n: Integer`

**Evidence:** 4 outcomes · 3 by rows · 1 by proof · CC 3

**Mutation:** 4 changes · 1 caught by examples · 2 caused runtime errors · 1 proved equivalent

- `!= -> ==` (occurrence 1) caught by `Examples.PropertyVerification.Abs` ["only the smallest integer has no positive counterpart", row 2](Examples.PropertyVerification.md#/functions/Abs/verify/1/row/2), `Examples.PropertyVerification.Abs` ["only the smallest integer has no positive counterpart", row 3](Examples.PropertyVerification.md#/functions/Abs/verify/1/row/3)
- `- -> +` (occurrence 1) caught by `Examples.PropertyVerification.Abs` ["only the smallest integer has no positive counterpart", row 2](Examples.PropertyVerification.md#/functions/Abs/verify/1/row/2), `Examples.PropertyVerification.Abs` ["only the smallest integer has no positive counterpart", row 3](Examples.PropertyVerification.md#/functions/Abs/verify/1/row/3)

<a id="/declarations/function/4170706c79446973636f756e74"></a>

### `pure ApplyDiscount`(amount: `Decimal`, rate: `Decimal`): `Rational`

A discount never inflates a non-negative amount when the rate sits
in `[0.0, 1.0]`. Z3 proves both claims here. Had it refused one,
the sampler would answer instead, with a seed derived from the
module, function, and block name so the same counter-example
surfaces on reruns.

**Rule:** `amount * (1.0 - rate)`

**Verified behaviors:**

- **10% off 100** _[verified]_ — listed examples checked
  - <a id="/functions/ApplyDiscount/verify/1/row/1"></a>`(amount: 100.00, rate: 0.10)` == 90.00 _[verified]_ — returned a value

**Claims about all inputs:**

- <a id="/functions/ApplyDiscount/forall/1"></a>**zero rate is the identity** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (amount)`
  - `(amount, 0.0)` == amount — inferred: `amount: Decimal`
- <a id="/functions/ApplyDiscount/forall/2"></a>**non-negative rate never inflates a non-negative amount** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (amount, rate) where amount >= 0.0 && rate >= 0.0 && rate <= 1.0`
  - `(amount, rate)` <= amount — inferred: `amount: Decimal`, `rate: Decimal`

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 3 changes · 2 caught by examples · 1 rejected by the compiler

- `(amount: Decimal, rate: Decimal) -> (rate: Decimal, amount: Decimal)` (occurrence 1) caught by `Examples.PropertyVerification.ApplyDiscount` ["10% off 100", row 1](Examples.PropertyVerification.md#/functions/ApplyDiscount/verify/1/row/1)
- `- -> +` (occurrence 1) caught by `Examples.PropertyVerification.ApplyDiscount` ["10% off 100", row 1](Examples.PropertyVerification.md#/functions/ApplyDiscount/verify/1/row/1)

## Constants

<a id="/declarations/const/446f75626c654d696e"></a>

### `DoubleMin`

**Type:** `Integer`

**Value:** `-4611686018427387904`

<a id="/declarations/const/446f75626c654d6178"></a>

### `DoubleMax`

**Type:** `Integer`

**Value:** `4611686018427387903`

## Types

<a id="/declarations/alias/416d6f756e74"></a>

### `Amount`

A ledger input amount. The type check states its accepted range.
Fractional arithmetic returns Rational; a result must prove a new
domain check before it can become another Amount.

**Base type:** `Decimal`

**Constraints:**

- `value >= -1000000.0 && value <= 1000000.0` rejects `AmountError.OutOfRange`

**Verified construction:**

- **both bounds belong to the range** _[verified]_ — listed examples checked
  - <a id="/types/Amount/verify/1/row/1"></a>`-1000000.1` rejects AmountError.OutOfRange _[verified]_ — execution unknown
  - `-1000000.0` == -1000000.0 _[verified]_ — execution unknown
  - `1000000.0` == 1000000.0 _[verified]_ — execution unknown
  - <a id="/types/Amount/verify/1/row/4"></a>`1000000.1` rejects AmountError.OutOfRange _[verified]_ — execution unknown

**Evidence:**

- checks: 4 outcomes · 4 by rows · CC 3; mutation: 5 changes · 3 caught by examples · 2 caused runtime errors

- `&& -> ||` (occurrence 1) caught by `check:Examples.PropertyVerification.Amount` ["both bounds belong to the range", row 1](Examples.PropertyVerification.md#/types/Amount/verify/1/row/1), `check:Examples.PropertyVerification.Amount` ["both bounds belong to the range", row 4](Examples.PropertyVerification.md#/types/Amount/verify/1/row/4)
- `value >= -1000000.0 && value <= 1000000.0 -> value <= 1000000.0` (occurrence 1) caught by `check:Examples.PropertyVerification.Amount` ["both bounds belong to the range", row 1](Examples.PropertyVerification.md#/types/Amount/verify/1/row/1)
- `value >= -1000000.0 && value <= 1000000.0 -> value >= -1000000.0` (occurrence 1) caught by `check:Examples.PropertyVerification.Amount` ["both bounds belong to the range", row 4](Examples.PropertyVerification.md#/types/Amount/verify/1/row/4)

## Errors

<a id="/declarations/error/496e74656765724572726f72"></a>

### `IntegerError`

- **`ResultOutOfRange`**

<a id="/declarations/error/416d6f756e744572726f72"></a>

### `AmountError`

- **`OutOfRange`**

## Verification work

- `Examples.PropertyVerification.Double` at 44:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 4, lost 0. Completed checks per assertion #1 = 196. Evaluator calls 196, reused observations 0.
- `Examples.PropertyVerification.Sum` at 71:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 0, lost 0. Completed checks per assertion #1 = 200. Evaluator calls 400, reused observations 0.
- `Examples.PropertyVerification.Sum` at 74:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 0, lost 0. Completed checks per assertion #1 = 200. Evaluator calls 200, reused observations 0.
- `Examples.PropertyVerification.Abs` at 98:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 105, lost 0. Completed checks per assertion #1 = 95. Evaluator calls 95, reused observations 0.
- `Examples.PropertyVerification.ApplyDiscount` at 112:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 0, lost 0. Completed checks per assertion #1 = 200. Evaluator calls 200, reused observations 0.
- `Examples.PropertyVerification.ApplyDiscount` at 115:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 164, lost 0. Completed checks per assertion #1 = 36. Evaluator calls 36, reused observations 0.
- `Examples.PropertyVerification.Double` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 5, Boundary 16, Draw 1. Independent draws 1. Generator 5, seed withheld.
- `Examples.PropertyVerification.Sum` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 1, Boundary 15, Draw 1. Independent draws 1. Generator 5, seed withheld.
- `Examples.PropertyVerification.Abs` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 3, Boundary 8, Draw 11. Independent draws 1. Generator 5, seed withheld.
- `Examples.PropertyVerification.ApplyDiscount` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 1, Boundary 15, Draw 1. Independent draws 1. Generator 5, seed withheld.
- `Examples.PropertyVerification.Double` claim at 44:3, assertion 1 bindings · proof control on prior inputs only · checked only the available bindings. Distinct inputs 17 of 17, checked 12, excluded 5, lost 0. Evaluator calls 12. Evaluator only. Sources Example 5, Boundary 16, Draw 1. Independent draws 0. Generator 5, seed withheld.
- `Examples.PropertyVerification.Sum` claim at 71:3, assertion 1 bindings · proof control on prior inputs only · checked only the available bindings. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 34. Evaluator only. Sources Example 1, Boundary 15, Draw 1. Independent draws 0. Generator 5, seed withheld.
- `Examples.PropertyVerification.Sum` claim at 74:3, assertion 1 bindings · proof control on prior inputs only · checked only the available bindings. Distinct inputs 10 of 17, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 1, Boundary 8, Draw 1. Independent draws 0. Generator 5, seed withheld.
- `Examples.PropertyVerification.Abs` claim at 98:3, assertion 1 bindings · proof control on prior inputs only · checked only the available bindings. Distinct inputs 17 of 17, checked 6, excluded 11, lost 0. Evaluator calls 6. Evaluator only. Sources Example 3, Boundary 8, Draw 11. Independent draws 0. Generator 5, seed withheld.
- `Examples.PropertyVerification.ApplyDiscount` claim at 112:3, assertion 1 bindings · proof control on prior inputs only · checked only the available bindings. Distinct inputs 10 of 17, checked 10, excluded 0, lost 0. Evaluator calls 10. Evaluator only. Sources Example 1, Boundary 8, Draw 1. Independent draws 0. Generator 5, seed withheld.
- `Examples.PropertyVerification.ApplyDiscount` claim at 115:3, assertion 1 bindings · proof control on prior inputs only · checked only the available bindings. Distinct inputs 17 of 17, checked 8, excluded 9, lost 0. Evaluator calls 8. Evaluator only. Sources Example 1, Boundary 15, Draw 1. Independent draws 0. Generator 5, seed withheld.
- Exploration · questions 10, failures 0, unresolved 4.
- Inputs from the budget 68. Evaluator calls 148, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.
- Claim samples 6 · evaluator calls 1127, reused observations 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 12 outcomes · 11 by rows · 1 by proof · CC 11

**Mutation:** 19 changes · 10 caught by examples · 7 caused runtime errors · 1 rejected by the compiler · 1 proved equivalent

## Trust

No trust entries.

