# Module: Examples.Shared

## Rationale

> Shared aliases used across examples to demonstrate module imports and avoid repeating core primitives in every file .

## Types

### `Money`

**Base type:** `Decimal`

**Checks:** 1

### `Quantity`

**Base type:** `Integer`

**Checks:** 1

### `Sku`

**Base type:** `String`

**Checks:** 1

### `Email`

**Base type:** `String`

**Checks:** 1

### `ZipCode`

**Base type:** `String`

**Checks:** 1

### `Rate`

**Base type:** `Decimal`

**Checks:** 1

## Functions

### `pure Clamp(value: Integer, min: Integer, max: Integer): Integer`

**Verified behaviors:**

- below minimum is clamped up (1 assertion)
- above maximum is clamped down (1 assertion)
- value in range is unchanged (1 assertion)

