# Module: Examples.FunctionImports

## Rationale

> Demonstrates cross-module function imports and the two call forms
> available after importing: direct call and UFCS (Uniform Function Call
> Syntax), which allows calling a function as if it were a method on its
> first argument.

## Functions

### `pure BoundedValue(raw: Integer, lo: Integer, hi: Integer): Integer`

Restricts a raw integer to a valid range using UFCS syntax.

**Verified behaviors:**

- **below range is clamped up** _[verified]_
  - `(0, 10, 100)` == 10
- **above range is clamped down** _[verified]_
  - `(200, 0, 100)` == 100
- **value in range is unchanged** _[verified]_
  - `(50, 0, 100)` == 50

### `pure BoundedValueQualified(raw: Integer, lo: Integer, hi: Integer): Integer`

Same semantics using the qualified call form (module alias prefix).

**Verified behaviors:**

- **qualified call below range** _[verified]_
  - `(0, 10, 100)` == 10

