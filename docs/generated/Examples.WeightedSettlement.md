# Module: Examples.WeightedSettlement

_Numeric model: `exact-rational-v1` (language reference §4.8)._

## Rationale

> A two-recipient payment shares a total according to supplied weights.
> The first recipient receives its exact entitlement rounded down to cents.
> The second receives the balance and absorbs the first settlement remainder.
> This ordered remainder policy preserves the total and the settlement grid.

## Types

### `Money`

**Base type:** `Rational`

**Constraints:**

- `value >= 0.0 && value <= 1000000.0` rejects `OutOfRange("outside settlement range")`
- `value == value rounded Floor by 0.01` rejects `OffGrid`

**Verified construction:**

- **money** _[verified]_
  - `0.0` == 0.0
  - `10.0` == 10.0
  - `1000000.0` == 1000000.0
  - `-0.01` rejects OutOfRange — inferred: `OutOfRange: ValidationError`
  - `1000000.01` rejects OutOfRange — inferred: `OutOfRange: ValidationError`
  - `0.001` rejects OffGrid — inferred: `OffGrid: ValidationError`

## Errors

### `AllocationError`

- **`NegativeWeight`(Message: String)**
- **`ZeroWeight`**

## Shapes

### `Settlement`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `First` | `Money` | — | — |
| `Second` | `Money` | — | — |
| `ExactFirst` | `Rational` | — | — |

### `AllocationRequest`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Total` | `Money` | — | — |
| `FirstWeight` | `Rational` | — | — |
| `SecondWeight` | `Rational` | — | — |

### `StoredSettlement`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `First` | `Decimal` | — | — |
| `Second` | `Decimal` | — | — |
| `ExactFirst` | `Rational` | — | — |

## Functions

### `pure Entitlement(total: Money, weight: Rational, totalWeight: Rational): Rational`

The exact entitlement remains available for accounting and audit.

**Evidence:** 4 outcomes · 4 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 3

**Mutation:** 7 variants · 3 by rows · 0 by defect · 4 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Rejects:** `AllocationError`

**Preconditions:**

- `weight >= 0.0` rejects `AllocationError.NegativeWeight("weight")`
- `totalWeight > 0.0` rejects `AllocationError.ZeroWeight`

**Verified behaviors:**

- **exact variable divisor** _[verified]_
  - `(10.0, weight: 1.0, totalWeight: 3.0)` == 10.0 / 3.0 — inferred: `10.0 / 3.0: Rational`
  - `(0.0, weight: 1.0, totalWeight: 1000003.0)` == 0.0
  - `(10.0, weight: 0.0, totalWeight: 3.0)` == 0.0
  - `(10.0, weight: -1.0, totalWeight: 3.0)` rejects AllocationError.NegativeWeight("weight")
  - `(10.0, weight: 1.0, totalWeight: 0.0)` rejects AllocationError.ZeroWeight

### `pure Allocate(total: Money, firstWeight: Rational, secondWeight: Rational): Settlement`

Recipient order decides who receives the remainder; domain checks run on both outputs.

**Evidence:** 4 outcomes · 4 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 3

**Mutation:** 11 variants · 5 by rows · 0 by defect · 6 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Rejects:** `AllocationError`

**Preconditions:**

- `firstWeight >= 0.0` rejects `AllocationError.NegativeWeight("1st")`
- `secondWeight >= 0.0` rejects `AllocationError.NegativeWeight("2nd")`

**Verified behaviors:**

- **weighted settlement and final balance** _[verified]_
  - `(10.0, firstWeight: 1.0, secondWeight: 2.0)` is { First: 3.33, Second: 6.67, ExactFirst: 10.0 / 3.0 }
  - `(0.01, firstWeight: 1.0, secondWeight: 1.0)` is { First: 0.0, Second: 0.01, ExactFirst: 0.005 }
  - `(0.0, firstWeight: 1.0, secondWeight: 1.0)` is { First: 0.0, Second: 0.0, ExactFirst: 0.0 }
  - `(10.0, firstWeight: 0.0, secondWeight: 1.0)` is { First: 0.0, Second: 10.0, ExactFirst: 0.0 }
  - `(10.0, firstWeight: 1.0, secondWeight: 0.0)` is { First: 10.0, Second: 0.0, ExactFirst: 10.0 }
  - `(10.0, firstWeight: -1.0, secondWeight: 2.0)` rejects AllocationError.NegativeWeight("1st")
  - `(10.0, firstWeight: 1.0, secondWeight: -1.0)` rejects AllocationError.NegativeWeight("2nd")
  - `(10.0, firstWeight: 0.0, secondWeight: 0.0)` rejects AllocationError.ZeroWeight

### `pure Conserves(total: Money, firstWeight: Rational, secondWeight: Rational): Boolean`

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 4 variants · 4 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Rejects:** `AllocationError`

**Verified behaviors:**

- **remainder preserves the total** _[verified]_
  - `(10.0, firstWeight: 1.0, secondWeight: 2.0)` == true
  - `(0.01, firstWeight: 1.0, secondWeight: 1.0)` == true
  - `(10.0, firstWeight: -1.0, secondWeight: 1.0)` rejects AllocationError.NegativeWeight("1st")
  - `(10.0, firstWeight: 0.0, secondWeight: 0.0)` rejects AllocationError.ZeroWeight

**Forall claims:**

- **conservation** _[proven]_ — `forall (total, firstWeight, secondWeight)`
  - `(total, firstWeight, secondWeight)` == true — inferred: `total: Money`, `firstWeight: Rational`, `secondWeight: Rational`

### `pure EntitlementConserves(total: Money, weight: Rational, totalWeight: Rational): Boolean`

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 5 variants · 3 by rows · 0 by defect · 2 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Rejects:** `AllocationError`

**Verified behaviors:**

- **weighted numerator** _[verified]_
  - `(10.0, weight: 1.0, totalWeight: 3.0)` == true
  - `(10.0, weight: -1.0, totalWeight: 3.0)` rejects AllocationError.NegativeWeight("weight")
  - `(10.0, weight: 1.0, totalWeight: 0.0)` rejects AllocationError.ZeroWeight

**Forall claims:**

- **variable divisor** _[proven]_ — `forall (total, weight, totalWeight)`
  - `(total, weight, totalWeight)` == true — inferred: `total: Money`, `weight: Rational`, `totalWeight: Rational`

### `pure ToStorage(amount: Money): Decimal`

Storage conversion checks the representation after the domain has settled its amounts.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 0 by rows · 0 by defect · 1 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **exact stored cents** _[verified]_
  - `0.33` == 0.33

**Forall claims:**

- **storage preserves value** _[proven]_ — `forall (amount)`
  - `amount` == amount.Value — inferred: `amount: Money`, `amount.Value: Rational`

### `pure AllocateStored(request: AllocationRequest): StoredSettlement`

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Rejects:** `AllocationError`

**Verified behaviors:**

- **storage boundary** _[verified]_
  - `AllocationRequest { Total: 10.0, FirstWeight: 0.1, SecondWeight: 0.2 }` is { First: 3.33, Second: 6.67, ExactFirst: 10.0 / 3.0 }
  - `AllocationRequest { Total: 10.0, FirstWeight: -1.0, SecondWeight: 2.0 }` rejects AllocationError.NegativeWeight("1st")
  - `AllocationRequest { Total: 10.0, FirstWeight: 0.0, SecondWeight: 0.0 }` rejects AllocationError.ZeroWeight

## Outcome owner evidence

### `check:Examples.WeightedSettlement.Money`

**Evidence:** 6 outcomes · 6 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 4

**Mutation:** 10 variants · 4 by rows · 1 by defect · 4 by analysis · 0 by proof · 1 equivalent (Z3) · 0 equivalent (Sampled)

## Module evidence

**Evidence:** 14 outcomes · 14 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 14

**Mutation:** 39 variants · 20 by rows · 1 by defect · 17 by analysis · 0 by proof · 1 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 14 outcomes · 14 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 14; mutation: 39 variants · 20 by rows · 1 by defect · 17 by analysis · 0 by proof · 1 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

