# Module: Examples.AliasVerification

_Numeric model: `exact-rational-v1` (language reference §4.8)._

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

## Outcome owner evidence

### `check:Examples.AliasVerification.RadiusKm`

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Module evidence

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2; mutation: 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

