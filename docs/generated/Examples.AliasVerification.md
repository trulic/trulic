# Module: Examples.AliasVerification

**Claims:** verified

## Types

### `RadiusKm`

**Base type:** `Integer`

**Constraints:**

- <a id="/types/RadiusKm/check/positive-radius"></a>`positive-radius` `value > 0` rejects `RadiusError.NotPositive` — a radius must be positive

**Verified construction:**

- **boundary** _[verified]_
  - `0` rejects RadiusError.NotPositive
  - `1` == 1

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 variants · 2 by rows

## Errors

### `RadiusError`

- **`NotPositive`**

## Module evidence

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 variants · 2 by rows

## Trust

No trust entries.

