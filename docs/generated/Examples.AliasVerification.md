# Module: Examples.AliasVerification

[Source file](../../examples/AliasVerification.trulic)

_Project: `examples`_

**Claims:** verified

## Types

<a id="/declarations/alias/5261646975734b6d"></a>

### `RadiusKm`

**Base type:** `Integer`

**Constraints:**

- <a id="/types/RadiusKm/check/positive-radius"></a>`positive-radius` `value > 0` rejects `RadiusError.NotPositive` — a radius must be positive

**Verified construction:**

- **boundary** _[verified]_ — listed examples checked
  - <a id="/types/RadiusKm/verify/1/row/1"></a>`0` rejects RadiusError.NotPositive _[verified]_ — execution unknown
  - `1` == 1 _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 variants · 2 by rows

- `value > 0 -> true` (occurrence 1) caught by `check:Examples.AliasVerification.RadiusKm` ["boundary", row 1](Examples.AliasVerification.md#/types/RadiusKm/verify/1/row/1)
- `> -> >=` (occurrence 1) caught by `check:Examples.AliasVerification.RadiusKm` ["boundary", row 1](Examples.AliasVerification.md#/types/RadiusKm/verify/1/row/1)

## Errors

<a id="/declarations/error/5261646975734572726f72"></a>

### `RadiusError`

- **`NotPositive`**

## Module evidence

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 variants · 2 by rows

## Trust

No trust entries.

