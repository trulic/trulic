# Module: Examples.AliasVerification

## Types

### `RadiusKm`

**Base type:** `Integer`

**Constraints:**

- <a id="/types/RadiusKm/check/positive-radius"></a>`positive-radius` `value > 0` rejects `RadiusError.NotPositive` — a radius must be positive

**Verified construction:**

- **boundary** _[verified]_
  - `0` rejects RadiusError.NotPositive
  - `1` == 1

## Errors

### `RadiusError`

- **`NotPositive`**

## Trust

No trust entries.

