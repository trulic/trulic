# Module: Examples.FunctionImports

## Rationale

> Demonstrates cross-module function imports and the two call forms
> available after importing: direct call and UFCS (Uniform Function Call
> Syntax), which allows calling a function as if it were a method on its
> first argument.

**Claims:** verified

## Functions

### `pure BoundedValue(raw: Integer, lo: Integer, hi: Integer): Integer`

Restricts a raw integer to a valid range using UFCS syntax.

**Rejects:** `ClampError`

**Rule:** `raw.Clamp(lo, hi)`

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

**Evidence:** no decision · CC 1

**Mutation:** 4 variants · 4 by rows

### `pure BoundedValueQualified(raw: Integer, lo: Integer, hi: Integer): Integer`

Same semantics using the qualified call form (module alias prefix).

**Rejects:** `ClampError`

**Rule:** `Shared.Clamp(raw, lo, hi)`

**Verified behaviors:**

- **qualified call below range** _[verified]_
  - `(raw: 0, lo: 10, hi: 100)` == 10
  - `(raw: 0, lo: 0, hi: 0)` == 0
  - `(raw: 1, lo: 1, hi: 0)` rejects ClampError.BoundsCrossed
- **qualified call above range** _[verified]_
  - `(raw: 200, lo: 0, hi: 100)` == 100

**Evidence:** no decision · CC 1

**Mutation:** 4 variants · 4 by rows

## Module evidence

**Evidence:** no decision · CC 2

**Mutation:** 8 variants · 8 by rows

## Trust

No trust entries.

