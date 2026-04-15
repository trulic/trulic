# Module: Examples.FunctionImports

## Rationale

> Demonstrates cross - module function imports and the two call forms available after importing : direct call and UFCS ( Uniform Function Call Syntax ) , which allows calling a function as if it were a method on its first argument .

## Functions

### `pure BoundedValue(raw: Integer, lo: Integer, hi: Integer): Integer`

Restricts a raw integer to a valid range using UFCS syntax.

**Verified behaviors:**

- below range is clamped up (1 assertion)
- above range is clamped down (1 assertion)
- value in range is unchanged (1 assertion)

### `pure BoundedValueQualified(raw: Integer, lo: Integer, hi: Integer): Integer`

Same semantics using the qualified call form (module alias prefix).

**Verified behaviors:**

- qualified call below range (1 assertion)

