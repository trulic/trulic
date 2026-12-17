# Module: Examples.Shared

_Project: `examples`_

**Used by (imports):** [Examples.AdvancedPatterns](Examples.AdvancedPatterns.md), [Examples.Core](Examples.Core.md), [Examples.EventsAndProjections](Examples.EventsAndProjections.md), [Examples.FunctionImports](Examples.FunctionImports.md), [Examples.Governance](Examples.Governance.md)

## Rationale

> Shared aliases used across examples to demonstrate module imports
> and avoid repeating core primitives in every file.

**Claims:** verified

## Functions

<a id="/declarations/function/436c616d70"></a>

### `pure Clamp`(value: `Integer`, min: `Integer`, max: `Integer`): `Integer`

**Rejects:** [ClampError](Examples.Shared.md#/declarations/error/436c616d704572726f72)

**Preconditions:**

- `min <= max` rejects `ClampError.BoundsCrossed`

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (value < min) {
        return min
    }
    if (value > max) {
        return max
    }
    return value
}
```

</details>

**Used by:** [Examples.FunctionImports](Examples.FunctionImports.md)

**Called by Trulic functions:** [Examples.FunctionImports.BoundedValue](Examples.FunctionImports.md#/declarations/function/426f756e64656456616c7565), [Examples.FunctionImports.BoundedValueQualified](Examples.FunctionImports.md#/declarations/function/426f756e64656456616c75655175616c6966696564)

**Verified behaviors:**

- **below minimum is clamped up** _[verified]_ — listed examples checked
  - `(value: 0, min: 10, max: 100)` == 10 _[verified]_ — returned a value
- **above maximum is clamped down** _[verified]_ — listed examples checked
  - `(value: 200, min: 0, max: 100)` == 100 _[verified]_ — returned a value
- **value in range is unchanged** _[verified]_ — listed examples checked
  - `(value: 50, min: 0, max: 100)` == 50 _[verified]_ — returned a value
- **equal bounds give that bound** _[verified]_ — listed examples checked
  - `(value: 0, min: 0, max: 0)` == 0 _[verified]_ — returned a value
- **crossed bounds are rejected** _[verified]_ — listed examples checked
  - `(value: 1, min: 1, max: 0)` rejects ClampError.BoundsCrossed _[verified]_ — rejected

**Evidence:** 6 outcomes · 6 by rows · CC 4

**Mutation:** 8 variants · 6 by rows · 2 equivalent (Z3)

## Types

<a id="/declarations/alias/4d6f6e6579"></a>

### `Money`

**Used by:** [Examples.AdvancedPatterns](Examples.AdvancedPatterns.md), [Examples.Core](Examples.Core.md), [Examples.EventsAndProjections](Examples.EventsAndProjections.md)

**Base type:** `Rational`

**Constraints:**

- `value >= 0.0` rejects `InvalidMoney("Money cannot be negative")`

**Verified construction:**

- **money admits zero and refuses debt** _[verified]_ — listed examples checked
  - `-0.01` rejects InvalidMoney — inferred: `InvalidMoney: ValidationError` _[verified]_ — execution unknown
  - `0.0` == 0.0 _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 variants · 1 by rows · 1 by analysis

<a id="/declarations/alias/5175616e74697479"></a>

### `Quantity`

**Used by:** [Examples.Core](Examples.Core.md), [Examples.EventsAndProjections](Examples.EventsAndProjections.md)

**Base type:** `Integer`

**Constraints:**

- `value > 0` rejects `InvalidQuantity("Quantity must be positive")`

**Verified construction:**

- **positive** _[verified]_ — listed examples checked
  - `0` rejects InvalidQuantity — inferred: `InvalidQuantity: ValidationError` _[verified]_ — execution unknown
  - `1` == 1 _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 variants · 2 by analysis

<a id="/declarations/alias/536b75"></a>

### `Sku`

**Used by:** [Examples.Core](Examples.Core.md)

**Base type:** `String`

**Constraints:**

- `value.Length > 0` rejects `InvalidSku("SKU cannot be empty")`

**Verified construction:**

- **not empty** _[verified]_ — listed examples checked
  - `""` rejects InvalidSku — inferred: `InvalidSku: ValidationError` _[verified]_ — execution unknown
  - `"A"` == "A" _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 variants · 2 by rows

<a id="/declarations/alias/456d61696c"></a>

### `Email`

**Used by:** [Examples.AdvancedPatterns](Examples.AdvancedPatterns.md), [Examples.Core](Examples.Core.md), [Examples.Governance](Examples.Governance.md)

**Base type:** `String`

**Constraints:**

- `value.contains("@")` rejects `InvalidEmail("Invalid email format")`

**Verified construction:**

- **an address needs its separator** _[verified]_ — listed examples checked
  - `"local"` rejects InvalidEmail — inferred: `InvalidEmail: ValidationError` _[verified]_ — execution unknown
  - `"a@b"` == "a@b" _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 1 variants · 1 by rows

<a id="/declarations/alias/5a6970436f6465"></a>

### `ZipCode`

**Used by:** [Examples.Core](Examples.Core.md)

**Base type:** `String`

**Constraints:**

- `value.Length == 5` rejects `InvalidZipCode("ZipCode must be 5 characters")`

**Verified construction:**

- **a zip code has five characters** _[verified]_ — listed examples checked
  - `"1234"` rejects InvalidZipCode — inferred: `InvalidZipCode: ValidationError` _[verified]_ — execution unknown
  - `"12345"` == "12345" _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 variants · 1 by rows · 1 by analysis

<a id="/declarations/alias/52617465"></a>

### `Rate`

**Used by:** [Examples.Core](Examples.Core.md), [Examples.EventsAndProjections](Examples.EventsAndProjections.md)

**Base type:** `Decimal`

**Constraints:**

- `value >= 0.0 && value <= 1.0` rejects `InvalidRate("Rate must be between 0.0 and 1.0")`

**Verified construction:**

- **both bounds belong to the range** _[verified]_ — listed examples checked
  - `-0.1` rejects InvalidRate — inferred: `InvalidRate: ValidationError` _[verified]_ — execution unknown
  - `0.0` == 0.0 _[verified]_ — execution unknown
  - `1.0` == 1.0 _[verified]_ — execution unknown
  - `1.1` rejects InvalidRate — inferred: `InvalidRate: ValidationError` _[verified]_ — execution unknown

**Evidence:**

- checks: 4 outcomes · 4 by rows · CC 3; mutation: 5 variants · 1 by rows · 2 by defect · 2 by analysis

## Errors

<a id="/declarations/error/436c616d704572726f72"></a>

### `ClampError`

**Used by:** [Examples.FunctionImports](Examples.FunctionImports.md)

- **`BoundsCrossed`**

## Module evidence

**Evidence:** 20 outcomes · 20 by rows · CC 17

**Mutation:** 22 variants · 12 by rows · 2 by defect · 6 by analysis · 2 equivalent (Z3)

## Trust

No trust entries.

