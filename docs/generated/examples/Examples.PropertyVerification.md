# Module: Examples.PropertyVerification

## Rationale

> `proof` and `conjecture` are Trulic's two property-based
> verification surfaces. Both let you state a forall claim over a
> function's inputs; they differ in how the claim is discharged.
> 
> - `proof` is dispatched to the SMT solver under the encoding
>   `Decimal` -> `Real`, `Integer` -> `Int`. A claim is either
>   verified, failed (with a counter-example model), or refused
>   when the body contains a non-exact operation (rounded
>   division, division over Decimal, opaque external call).
> - `conjecture` is dispatched to a randomised sampler with a
>   deterministic seed. A verified conjecture means "no
>   counter-example in N seeded cases", never "proven".
> 
> Together they extend `verify`'s by-row enumeration to whole
> input domains without leaving the language.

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

### `pure Sum(a: Decimal, b: Decimal): Decimal`

Decimal addition is commutative, and zero is the additive identity.
The `where` bound on the first proof is required for `Verified` for
the reason the Integer claim above needs one: `a + b` is a checked
decimal add that overflows (throws) near `Decimal`'s extremes, so an
unbounded claim is `Refused` under ADR-0009 defect-freedom. Adding
zero cannot leave a range `a` is already inside, so the second proof
holds over the entire domain.

**Verified behaviors:**

- **concrete case** _[verified]_
  - `(1.50, 2.50)` == 4.00

**Proofs:**

- **addition commutes** _[verified]_ — `forall (a, b) where a >= -1000000.0 && a <= 1000000.0 && b >= -1000000.0 && b <= 1000000.0`
  - `(a, b)` == it(b, a)
- **zero is the additive identity** _[verified]_ — `forall (a)`
  - `(a, 0.0)` == a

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

