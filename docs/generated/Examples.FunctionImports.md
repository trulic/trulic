# Module: Examples.FunctionImports

_Numeric model: `exact-rational-v1` (language reference §4.8)._

## Rationale

> Demonstrates cross-module function imports and the two call forms
> available after importing: direct call and UFCS (Uniform Function Call
> Syntax), which allows calling a function as if it were a method on its
> first argument.

## Functions

### `pure BoundedValue(raw: Integer, lo: Integer, hi: Integer): Integer`

Restricts a raw integer to a valid range using UFCS syntax.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 4 variants · 4 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Rejects:** `ClampError`

**Verified behaviors:**

- **below range is clamped up** _[verified]_
  - `(raw: 0, lo: 10, hi: 100)` == 10
- **above range is clamped down** _[verified]_
  - `(raw: 200, lo: 0, hi: 100)` == 100
- **value in range is unchanged** _[verified]_
  - `(raw: 50, lo: 0, hi: 100)` == 50
- **equal bounds give that bound** _[verified]_
  - `(raw: 0, lo: 0, hi: 0)` == 0
- **crossed bounds are rejected** _[verified]_
  - `(raw: 1, lo: 1, hi: 0)` rejects ClampError.BoundsCrossed

### `pure BoundedValueQualified(raw: Integer, lo: Integer, hi: Integer): Integer`

Same semantics using the qualified call form (module alias prefix).

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 4 variants · 4 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Rejects:** `ClampError`

**Verified behaviors:**

- **qualified call below range** _[verified]_
  - `(raw: 0, lo: 10, hi: 100)` == 10
  - `(raw: 0, lo: 0, hi: 0)` == 0
  - `(raw: 1, lo: 1, hi: 0)` rejects ClampError.BoundsCrossed
- **qualified call above range** _[verified]_
  - `(raw: 200, lo: 0, hi: 100)` == 100

## Module evidence

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 8 variants · 8 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2; mutation: 8 variants · 8 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

