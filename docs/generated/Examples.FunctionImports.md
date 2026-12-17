# Module: Examples.FunctionImports

_Project: `examples`_

**Imports:** [Examples.Shared](Examples.Shared.md) as `Shared` { Clamp, ClampError }

## Rationale

> Demonstrates cross-module function imports and the two call forms
> available after importing: direct call and UFCS (Uniform Function Call
> Syntax), which allows calling a function as if it were a method on its
> first argument.

**Claims:** verified

## Functions

<a id="/declarations/function/426f756e64656456616c7565"></a>

### `pure BoundedValue`(raw: `Integer`, lo: `Integer`, hi: `Integer`): `Integer`

Restricts a raw integer to a valid range using UFCS syntax.

**Rejects:** [ClampError](Examples.Shared.md#/declarations/error/436c616d704572726f72)

**Rule:** `raw.Clamp(lo, hi)`

**Calls:** [Examples.Shared.Clamp](Examples.Shared.md#/declarations/function/436c616d70)

**Verified behaviors:**

- **below range is clamped up** _[verified]_ — listed examples checked
  - `(raw: 0, lo: 10, hi: 100)` == 10 _[verified]_ — returned a value
- **above range is clamped down** _[verified]_ — listed examples checked
  - `(raw: 200, lo: 0, hi: 100)` == 100 _[verified]_ — returned a value
- **value in range is unchanged** _[verified]_ — listed examples checked
  - `(raw: 50, lo: 0, hi: 100)` == 50 _[verified]_ — returned a value
- **equal bounds give that bound** _[verified]_ — listed examples checked
  - `(raw: 0, lo: 0, hi: 0)` == 0 _[verified]_ — returned a value
- **crossed bounds are rejected** _[verified]_ — listed examples checked
  - `(raw: 1, lo: 1, hi: 0)` rejects ClampError.BoundsCrossed _[verified]_ — rejected

**Evidence:** no decision · CC 1

**Mutation:** 4 variants · 4 by rows

<a id="/declarations/function/426f756e64656456616c75655175616c6966696564"></a>

### `pure BoundedValueQualified`(raw: `Integer`, lo: `Integer`, hi: `Integer`): `Integer`

Same semantics using the qualified call form (module alias prefix).

**Rejects:** [ClampError](Examples.Shared.md#/declarations/error/436c616d704572726f72)

**Rule:** `Shared.Clamp(raw, lo, hi)`

**Calls:** [Examples.Shared.Clamp](Examples.Shared.md#/declarations/function/436c616d70)

**Verified behaviors:**

- **qualified call below range** _[verified]_ — listed examples checked
  - `(raw: 0, lo: 10, hi: 100)` == 10 _[verified]_ — returned a value
  - `(raw: 0, lo: 0, hi: 0)` == 0 _[verified]_ — returned a value
  - `(raw: 1, lo: 1, hi: 0)` rejects ClampError.BoundsCrossed _[verified]_ — rejected
- **qualified call above range** _[verified]_ — listed examples checked
  - `(raw: 200, lo: 0, hi: 100)` == 100 _[verified]_ — returned a value

**Evidence:** no decision · CC 1

**Mutation:** 4 variants · 4 by rows

## Module evidence

**Evidence:** no decision · CC 2

**Mutation:** 8 variants · 8 by rows

## Trust

No trust entries.

