# Module: Examples.PropertyVerification

## Rationale

> `proof` and `conjecture` are Trulic's two property-based
> verification surfaces. Both let you state a forall claim over a
> function's inputs; they differ in how the claim is discharged.
> 
> - `proof` is dispatched to the SMT solver under the encoding
>   `Decimal` -> `Real`, `Integer` -> `Int`. A claim is either
>   verified, failed (with a counter-example model), or refused.
>   A refusal has two causes: the body holds a non-exact
>   operation (rounded division, division over Decimal, opaque
>   external call), or the engine cannot show the body reaches
>   no defect over the whole domain -- an arithmetic result that
>   leaves the runtime range of its type throws (ADR-0009), for
>   an `Integer` and a `Decimal` alike.
> - `conjecture` is dispatched to a randomised sampler with a
>   deterministic seed. A verified conjecture means "no
>   counter-example in N seeded cases", never "proven".
> 
> Together they extend `verify`'s by-row enumeration to whole
> input domains without leaving the language.

## Types

### `Amount`

A ledger amount. The bound the proofs below need lives HERE, on the
type, and not in each claim: the engine assumes a refined alias's
`check` clauses for every binding of that type, so one statement of
the domain answers every claim over it. That is the second of the
two remedies a refusal names, and the one that belongs in a domain
model -- a `where` clause narrows one claim, a `check` constrains
the values themselves.

A `check` constrains the values ENTERING a claim, and not the ones
leaving a body. `Sum` returns `Decimal` for that reason: the sum of
two `Amount`s can leave the `Amount` range, and a function that
declared it returned one would be rejected at the boundary for an
input pair no tier reports.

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
is Refused for reachable overflow (ADR-0009 defect-freedom). Bounding
the domain proves both the identity and that no defect is reachable.

**Verified behaviors:**

- **concrete case** _[verified]_
  - `3` == 6

**Proofs:**

- **doubling equals self addition** _[verified]_ — `forall (n) where n >= -1000000000 && n <= 1000000000`
  - `n` == n + n

### `pure Sum(a: Amount, b: Amount): Decimal`

Decimal addition is commutative. Neither proof carries a `where`
bound, and it is the `Amount` type that pays for the first one:
`a + b` throws when the result leaves the `Decimal` range, so over a
raw `Decimal` the claim is `Refused` for reachable overflow
(ADR-0009 defect-freedom), exactly as the unbounded `Integer` claim
above would be.

The second proof is named for what it states, and not for the law it
cannot state. `== a` would be the additive identity, but the return
is the base type and `a` is an `Amount`: comparing an alias with its
base is `TRULIC2094`, since the base operand has not passed the
alias's validation. Written as `== a + 0.0` the goal side inlines to
itself, so what the claim measures is the OTHER side every proof
carries — that `Sum(a, 0.0)` reaches no defect for any `Amount`.
That is worth stating here, because the first proof needs the alias
to say it and this one does not. A claim named for a law it does not
hold would read as that law in the rendered docs.

**Verified behaviors:**

- **concrete case** _[verified]_
  - `(1.50, 2.50)` == 4.00

**Proofs:**

- **addition commutes** _[verified]_ — `forall (a, b)`
  - `(a, b)` == it(b, a)
- **adding zero reaches no defect** _[verified]_ — `forall (a)`
  - `(a, 0.0)` == a + 0.0

### `pure Abs(n: Integer): Integer`

`where` narrows the universe the claim quantifies over: a
non-negative input must pass through `Abs` unchanged. The
explicitly typed binding form (`n: Integer`) is how to
quantify over a type that isn't a parameter of the function.

**Verified behaviors:**

- **negative input flips sign** _[verified]_
  - `-5` == 5

**Proofs:**

- **non-negative input passes through unchanged** _[verified]_ — `forall (n: Integer) where n >= 0`
  - `n` == n

### `pure ApplyDiscount(amount: Decimal, rate: Decimal): Decimal`

Conjecture sampling fits cases where the property is true but
outside the SMT tier --- here, that a discount never inflates a
non-negative amount when the rate sits in `[0.0, 1.0]`. The
seed is derived deterministically from the module, function,
and block name so the same counter-example surfaces on reruns.

**Verified behaviors:**

- **10% off 100** _[verified]_
  - `(100.00, 0.10)` == 90.00

**Proofs:**

- **zero rate is the identity** _[verified]_ — `forall (amount)`
  - `(amount, 0.0)` == amount

**Conjectures:**

- **non-negative rate never inflates a non-negative amount** _[verified]_ — `forall (amount, rate) where amount >= 0.0 && rate >= 0.0 && rate <= 1.0`
  - `(amount, rate)` <= amount

