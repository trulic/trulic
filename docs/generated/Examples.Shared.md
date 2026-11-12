# Module: Examples.Shared

_Numeric model: `exact-rational-v1` (language reference §4.8)._

## Rationale

> Shared aliases used across examples to demonstrate module imports
> and avoid repeating core primitives in every file.

## Types

### `Money`

**Base type:** `Rational`

**Constraints:**

- `value >= 0.0` rejects `InvalidMoney("Money cannot be negative")`

**Verified construction:**

- **money admits zero and refuses debt** _[verified]_
  - `-0.01` rejects InvalidMoney — inferred: `InvalidMoney: ValidationError`
  - `0.0` == 0.0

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

**Verified construction:**

- **an address needs its separator** _[verified]_
  - `"local"` rejects InvalidEmail — inferred: `InvalidEmail: ValidationError`
  - `"a@b"` == "a@b"

### `ZipCode`

**Base type:** `String`

**Constraints:**

- `value.Length == 5` rejects `InvalidZipCode("ZipCode must be 5 characters")`

**Verified construction:**

- **a zip code has five characters** _[verified]_
  - `"1234"` rejects InvalidZipCode — inferred: `InvalidZipCode: ValidationError`
  - `"12345"` == "12345"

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

**Evidence:** 6 outcomes · 6 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 4

**Mutation:** 8 variants · 6 by rows · 0 by defect · 0 by analysis · 0 by proof · 2 equivalent (Z3) · 0 equivalent (Sampled)

**Rejects:** `ClampError`

**Preconditions:**

- `min <= max` rejects `ClampError.BoundsCrossed`

**Verified behaviors:**

- **below minimum is clamped up** _[verified]_
  - `(value: 0, min: 10, max: 100)` == 10
- **above maximum is clamped down** _[verified]_
  - `(value: 200, min: 0, max: 100)` == 100
- **value in range is unchanged** _[verified]_
  - `(value: 50, min: 0, max: 100)` == 50
- **equal bounds give that bound** _[verified]_
  - `(value: 0, min: 0, max: 0)` == 0
- **crossed bounds are rejected** _[verified]_
  - `(value: 1, min: 1, max: 0)` rejects ClampError.BoundsCrossed

## Outcome owner evidence

### `check:Examples.Shared.Money`

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 2 variants · 1 by rows · 0 by defect · 1 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

### `check:Examples.Shared.Quantity`

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 2 variants · 0 by rows · 0 by defect · 2 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

### `check:Examples.Shared.Sku`

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

### `check:Examples.Shared.Email`

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

### `check:Examples.Shared.ZipCode`

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 2 variants · 1 by rows · 0 by defect · 1 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

### `check:Examples.Shared.Rate`

**Evidence:** 4 outcomes · 4 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 3

**Mutation:** 5 variants · 1 by rows · 2 by defect · 2 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Module evidence

**Evidence:** 20 outcomes · 20 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 17

**Mutation:** 22 variants · 12 by rows · 2 by defect · 6 by analysis · 0 by proof · 2 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 20 outcomes · 20 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 17; mutation: 22 variants · 12 by rows · 2 by defect · 6 by analysis · 0 by proof · 2 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

