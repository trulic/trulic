# Module: Examples.Shared

## Rationale

> Shared aliases used across examples to demonstrate module imports
> and avoid repeating core primitives in every file.

## Types

### `Money`

**Base type:** `Decimal`

**Constraints:**

- `value >= 0.0` rejects `InvalidMoney("Money cannot be negative")`

### `Quantity`

**Base type:** `Integer`

**Constraints:**

- `value > 0` rejects `InvalidQuantity("Quantity must be positive")`

**Verified construction:**

- **positive** _[verified]_
  - `0` rejects InvalidQuantity — inferred: `InvalidQuantity: ValidationError`
  - `1` == 1

### `Sku`

**Base type:** `String`

**Constraints:**

- `value.Length > 0` rejects `InvalidSku("SKU cannot be empty")`

**Verified construction:**

- **not empty** _[verified]_
  - `""` rejects InvalidSku — inferred: `InvalidSku: ValidationError`
  - `"A"` == "A"

### `Email`

**Base type:** `String`

**Constraints:**

- `value.contains("@")` rejects `InvalidEmail("Invalid email format")`

### `ZipCode`

**Base type:** `String`

**Constraints:**

- `value.Length == 5` rejects `InvalidZipCode("ZipCode must be 5 characters")`

### `Rate`

**Base type:** `Decimal`

**Constraints:**

- `value >= 0.0 && value <= 1.0` rejects `InvalidRate("Rate must be between 0.0 and 1.0")`

**Verified construction:**

- **both bounds belong to the range** _[verified]_
  - `-0.1` rejects InvalidRate — inferred: `InvalidRate: ValidationError`
  - `0.0` == 0.0
  - `1.0` == 1.0
  - `1.1` rejects InvalidRate — inferred: `InvalidRate: ValidationError`

## Errors

### `ClampError`

- **`BoundsCrossed`**

## Functions

### `pure Clamp(value: Integer, min: Integer, max: Integer): Integer`

**Obligations:** Happy paths 1/1 · Rejections 1/1

**Rejects:** `ClampError`

**Preconditions:**

- `min <= max` rejects `ClampError.BoundsCrossed`

**Verified behaviors:**

- **below minimum is clamped up** _[verified]_
  - `(0, 10, 100)` == 10
- **above maximum is clamped down** _[verified]_
  - `(200, 0, 100)` == 100
- **value in range is unchanged** _[verified]_
  - `(50, 0, 100)` == 50
- **equal bounds give that bound** _[verified]_
  - `(0, 0, 0)` == 0
- **crossed bounds are rejected** _[verified]_
  - `(1, 1, 0)` rejects ClampError.BoundsCrossed

## Trust

No trust entries.

