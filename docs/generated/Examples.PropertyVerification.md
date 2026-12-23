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

- concrete case · `Double` · verified
- concrete case · `Sum` · verified
- negative input flips sign · `Abs` · verified
- 10% off 100 · `ApplyDiscount` · verified
- both bounds belong to the range · `Amount` · verified

**Evidence in this build** · source `641e91b10b8e`

- **Build:** passed
- **Examples:** 8 passed ([Double](Examples.PropertyVerification.md#/declarations/function/446f75626c65) 1, [Sum](Examples.PropertyVerification.md#/declarations/function/53756d) 1, [Abs](Examples.PropertyVerification.md#/declarations/function/416273) 1, [ApplyDiscount](Examples.PropertyVerification.md#/declarations/function/4170706c79446973636f756e74) 1, [Amount](Examples.PropertyVerification.md#/declarations/alias/416d6f756e74) 4)
- **Forall claims:** 6 proven: [Double “doubling equals self addition”](Examples.PropertyVerification.md#/functions/Double/forall/1) `forall (n) where n >= -1000000000 && n <= 1000000000`, [Sum “addition commutes”](Examples.PropertyVerification.md#/functions/Sum/forall/1) `forall (a, b)`, [Sum “adding zero reaches no defect”](Examples.PropertyVerification.md#/functions/Sum/forall/2) `forall (a)`, [Abs “non-negative input passes through unchanged”](Examples.PropertyVerification.md#/functions/Abs/forall/1) `forall (n: Integer) where n >= 0`, [ApplyDiscount “zero rate is the identity”](Examples.PropertyVerification.md#/functions/ApplyDiscount/forall/1) `forall (amount)`, [ApplyDiscount “non-negative rate never inflates a non-negative amount”](Examples.PropertyVerification.md#/functions/ApplyDiscount/forall/2) `forall (amount, rate) where amount >= 0.0 && rate >= 0.0 && rate <= 1.0`
- **Outcomes:** 6 of 6 with passing evidence (5 by examples: [Amount](Examples.PropertyVerification.md#/declarations/alias/416d6f756e74) 4, [Abs](Examples.PropertyVerification.md#/declarations/function/416273) 1 · 1 by proof: [Abs](Examples.PropertyVerification.md#/declarations/function/416273) 1)
- **Mutations:** [12 variants](Examples.PropertyVerification.md#/evidence) · 11 detected · 1 equivalent
- **Trust:** none

## Verification work

- `Examples.PropertyVerification.Double` at 31:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 6, lost 0. Completed checks per assertion #1 = 194. Evaluator calls 194, reused observations 0.
- `Examples.PropertyVerification.Sum` at 58:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 125, lost 0. Completed checks per assertion #1 = 75. Evaluator calls 150, reused observations 0.
- `Examples.PropertyVerification.Sum` at 61:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 8, lost 0. Completed checks per assertion #1 = 192. Evaluator calls 192, reused observations 0.
- `Examples.PropertyVerification.Abs` at 78:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 103, lost 0. Completed checks per assertion #1 = 97. Evaluator calls 97, reused observations 0.
- `Examples.PropertyVerification.ApplyDiscount` at 92:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 0, lost 0. Completed checks per assertion #1 = 200. Evaluator calls 200, reused observations 0.
- `Examples.PropertyVerification.ApplyDiscount` at 95:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 164, lost 0. Completed checks per assertion #1 = 36. Evaluator calls 36, reused observations 0.
- No exploration results.
- Claim samples 6 · evaluator calls 869, reused observations 0.

## Functions

<a id="/declarations/function/446f75626c65"></a>

### `pure Double`(n: `Integer`): `Integer`

Doubling is the same as adding a number to itself --- a linear
identity SMT discharges in microseconds. The `where` bound is
required for `Verified`: `n * 2` is a checked 64-bit multiply that
overflows (throws) near `Integer`'s extremes, so an unbounded claim
fails: Z3 finds the overflowing input, and the run meets it (ADR-0009).
Bounding the domain proves both the identity and that no defect is reachable.

**Rule:** `n * 2`

**Verified behaviors:**

- **concrete case** _[verified]_ — listed examples checked
  - <a id="/functions/Double/verify/1/row/1"></a>`3` == 6 _[verified]_ — returned a value

**Forall claims:**

- <a id="/functions/Double/forall/1"></a>**doubling equals self addition** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (n) where n >= -1000000000 && n <= 1000000000`
  - `n` == n + n — inferred: `n: Integer`, `n + n: Integer`

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

- `* -> +` (occurrence 1) caught by `Examples.PropertyVerification.Double` ["concrete case", row 1](Examples.PropertyVerification.md#/functions/Double/verify/1/row/1)

<a id="/declarations/function/53756d"></a>

### `pure Sum`(a: [Amount](Examples.PropertyVerification.md#/declarations/alias/416d6f756e74), b: [Amount](Examples.PropertyVerification.md#/declarations/alias/416d6f756e74)): `Rational`

Exact addition commutes and preserves every supplied Decimal digit.
The result remains Rational until an explicit representation conversion.

**Rule:** `a + b`

**Verified behaviors:**

- **concrete case** _[verified]_ — listed examples checked
  - <a id="/functions/Sum/verify/1/row/1"></a>`(a: 1.50, b: 2.50)` == 4.00 _[verified]_ — returned a value

**Forall claims:**

- <a id="/functions/Sum/forall/1"></a>**addition commutes** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (a, b)`
  - `(a, b)` == it(b, a) — inferred: `a: Amount`, `b: Amount`, `it(b, a): Rational`
- <a id="/functions/Sum/forall/2"></a>**adding zero reaches no defect** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (a)`
  - `(a, 0.0)` == a + 0.0 — inferred: `a: Amount`, `a + 0.0: Rational`

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

- `+ -> -` (occurrence 1) caught by `Examples.PropertyVerification.Sum` ["concrete case", row 1](Examples.PropertyVerification.md#/functions/Sum/verify/1/row/1)

<a id="/declarations/function/416273"></a>

### `pure Abs`(n: `Integer`): `Integer`

`where` narrows the universe the claim quantifies over: a
non-negative input must pass through `Abs` unchanged. The
explicitly typed binding form (`n: Integer`) is how to
quantify over a type that isn't a parameter of the function.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| n is less than 0 (`n < 0`) | `0 - n` | ["negative input flips sign", row 1](Examples.PropertyVerification.md#/functions/Abs/verify/1/row/1) |
| n is at least 0 | `n` | no row; ["non-negative input passes through unchanged", proof](Examples.PropertyVerification.md#/functions/Abs/forall/1) |

**Verified behaviors:**

- **negative input flips sign** _[verified]_ — listed examples checked
  - <a id="/functions/Abs/verify/1/row/1"></a>`-5` == 5 _[verified]_ — returned a value

**Forall claims:**

- <a id="/functions/Abs/forall/1"></a>**non-negative input passes through unchanged** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (n: Integer) where n >= 0`
  - `n` == n — inferred: `n: Integer`

**Evidence:** 2 outcomes · 1 by rows · 1 by proof · CC 2

**Mutation:** 2 variants · 1 by rows · 1 equivalent (Z3)

- `- -> +` (occurrence 1) caught by `Examples.PropertyVerification.Abs` ["negative input flips sign", row 1](Examples.PropertyVerification.md#/functions/Abs/verify/1/row/1)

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

**Forall claims:**

- <a id="/functions/ApplyDiscount/forall/1"></a>**zero rate is the identity** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (amount)`
  - `(amount, 0.0)` == amount — inferred: `amount: Decimal`
- <a id="/functions/ApplyDiscount/forall/2"></a>**non-negative rate never inflates a non-negative amount** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (amount, rate) where amount >= 0.0 && rate >= 0.0 && rate <= 1.0`
  - `(amount, rate)` <= amount — inferred: `amount: Decimal`, `rate: Decimal`

**Evidence:** no decision · CC 1

**Mutation:** 3 variants · 2 by rows · 1 by analysis

- `(amount: Decimal, rate: Decimal) -> (rate: Decimal, amount: Decimal)` (occurrence 1) caught by `Examples.PropertyVerification.ApplyDiscount` ["10% off 100", row 1](Examples.PropertyVerification.md#/functions/ApplyDiscount/verify/1/row/1)
- `- -> +` (occurrence 1) caught by `Examples.PropertyVerification.ApplyDiscount` ["10% off 100", row 1](Examples.PropertyVerification.md#/functions/ApplyDiscount/verify/1/row/1)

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

- checks: 4 outcomes · 4 by rows · CC 3; mutation: 5 variants · 3 by rows · 2 by defect

- `&& -> ||` (occurrence 1) caught by `check:Examples.PropertyVerification.Amount` ["both bounds belong to the range", row 1](Examples.PropertyVerification.md#/types/Amount/verify/1/row/1), `check:Examples.PropertyVerification.Amount` ["both bounds belong to the range", row 4](Examples.PropertyVerification.md#/types/Amount/verify/1/row/4)
- `value >= -1000000.0 && value <= 1000000.0 -> value <= 1000000.0` (occurrence 1) caught by `check:Examples.PropertyVerification.Amount` ["both bounds belong to the range", row 1](Examples.PropertyVerification.md#/types/Amount/verify/1/row/1)
- `value >= -1000000.0 && value <= 1000000.0 -> value >= -1000000.0` (occurrence 1) caught by `check:Examples.PropertyVerification.Amount` ["both bounds belong to the range", row 4](Examples.PropertyVerification.md#/types/Amount/verify/1/row/4)

## Errors

<a id="/declarations/error/416d6f756e744572726f72"></a>

### `AmountError`

- **`OutOfRange`**

<a id="/evidence"></a>

## Module evidence

**Evidence:** 6 outcomes · 5 by rows · 1 by proof · CC 8

**Mutation:** 12 variants · 8 by rows · 2 by defect · 1 by analysis · 1 equivalent (Z3)

## Trust

No trust entries.

