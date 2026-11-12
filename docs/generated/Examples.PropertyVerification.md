# Module: Examples.PropertyVerification

_Numeric model: `exact-rational-v1` (language reference §4.8)._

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

## Types

### `Amount`

A ledger input amount. The type check states its accepted range.
Fractional arithmetic returns Rational; a result must prove a new
domain check before it can become another Amount.

**Base type:** `Decimal`

**Constraints:**

- `value >= -1000000.0 && value <= 1000000.0` rejects `AmountError.OutOfRange`

**Verified construction:**

- **both bounds belong to the range** _[verified]_
  - `-1000000.1` rejects AmountError.OutOfRange
  - `-1000000.0` == -1000000.0
  - `1000000.0` == 1000000.0
  - `1000000.1` rejects AmountError.OutOfRange

## Errors

### `AmountError`

- **`OutOfRange`**

## Functions

### `pure Double(n: Integer): Integer`

Doubling is the same as adding a number to itself --- a linear
identity SMT discharges in microseconds. The `where` bound is
required for `Verified`: `n * 2` is a checked 64-bit multiply that
overflows (throws) near `Integer`'s extremes, so an unbounded claim
fails: Z3 finds the overflowing input, and the run meets it (ADR-0009).
Bounding the domain proves both the identity and that no defect is reachable.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** no variants

**Verified behaviors:**

- **concrete case** _[verified]_
  - `3` == 6

**Forall claims:**

- **doubling equals self addition** _[proven]_ — `forall (n) where n >= -1000000000 && n <= 1000000000`
  - `n` == n + n — inferred: `n: Integer`, `n + n: Integer`

### `pure Sum(a: Amount, b: Amount): Rational`

Exact addition commutes and preserves every supplied Decimal digit.
The result remains Rational until an explicit representation conversion.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **concrete case** _[verified]_
  - `(a: 1.50, b: 2.50)` == 4.00

**Forall claims:**

- **addition commutes** _[proven]_ — `forall (a, b)`
  - `(a, b)` == it(b, a) — inferred: `a: Amount`, `b: Amount`, `it(b, a): Rational`
- **adding zero reaches no defect** _[proven]_ — `forall (a)`
  - `(a, 0.0)` == a + 0.0 — inferred: `a: Amount`, `a + 0.0: Rational`

### `pure Abs(n: Integer): Integer`

`where` narrows the universe the claim quantifies over: a
non-negative input must pass through `Abs` unchanged. The
explicitly typed binding form (`n: Integer`) is how to
quantify over a type that isn't a parameter of the function.

**Evidence:** 2 outcomes · 1 by rows · 1 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 2 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 1 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **negative input flips sign** _[verified]_
  - `-5` == 5

**Forall claims:**

- **non-negative input passes through unchanged** _[proven]_ — `forall (n: Integer) where n >= 0`
  - `n` == n — inferred: `n: Integer`

### `pure ApplyDiscount(amount: Decimal, rate: Decimal): Rational`

A discount never inflates a non-negative amount when the rate sits
in `[0.0, 1.0]`. Z3 proves both claims here. Had it refused one,
the sampler would answer instead, with a seed derived from the
module, function, and block name so the same counter-example
surfaces on reruns.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 3 variants · 2 by rows · 0 by defect · 1 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **10% off 100** _[verified]_
  - `(amount: 100.00, rate: 0.10)` == 90.00

**Forall claims:**

- **zero rate is the identity** _[proven]_ — `forall (amount)`
  - `(amount, 0.0)` == amount — inferred: `amount: Decimal`
- **non-negative rate never inflates a non-negative amount** _[proven]_ — `forall (amount, rate) where amount >= 0.0 && rate >= 0.0 && rate <= 1.0`
  - `(amount, rate)` <= amount — inferred: `amount: Decimal`, `rate: Decimal`

## Outcome owner evidence

### `check:Examples.PropertyVerification.Amount`

**Evidence:** 4 outcomes · 4 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 3

**Mutation:** 5 variants · 3 by rows · 2 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Module evidence

**Evidence:** 6 outcomes · 5 by rows · 1 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 8

**Mutation:** 11 variants · 7 by rows · 2 by defect · 1 by analysis · 0 by proof · 1 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 6 outcomes · 5 by rows · 1 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 8; mutation: 11 variants · 7 by rows · 2 by defect · 1 by analysis · 0 by proof · 1 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

