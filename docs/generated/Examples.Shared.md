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

### `Sku`

**Base type:** `String`

**Constraints:**

- `value.length > 0` rejects `InvalidSku("SKU cannot be empty")`

### `Email`

**Base type:** `String`

**Constraints:**

- `value.contains("@")` rejects `InvalidEmail("Invalid email format")`

### `ZipCode`

**Base type:** `String`

**Constraints:**

- `value.length == 5` rejects `InvalidZipCode("ZipCode must be 5 characters")`

### `Rate`

**Base type:** `Decimal`

**Constraints:**

- `value >= 0.0 && value <= 1.0` rejects `InvalidRate("Rate must be between 0.0 and 1.0")`

## Functions

### `pure Clamp(value: Integer, min: Integer, max: Integer): Integer`

**Verified behaviors:**

- **below minimum is clamped up** _[verified]_
  - `(0, 10, 100)` == 10
- **above maximum is clamped down** _[verified]_
  - `(200, 0, 100)` == 100
- **value in range is unchanged** _[verified]_
  - `(50, 0, 100)` == 50

