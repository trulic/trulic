# Module: Examples.WeightedSettlement

## Rationale

> A two-recipient payment shares a total according to supplied weights.
> The first recipient receives its exact entitlement rounded down to cents.
> The second receives the balance and absorbs the first settlement remainder.
> This ordered remainder policy preserves the total and the settlement grid.

**Claims:** verified

## Functions

<a id="/declarations/function/456e7469746c656d656e74"></a>

### `pure Entitlement`(total: [Money](Examples.WeightedSettlement.md#/declarations/alias/4d6f6e6579), weight: `Rational`, totalWeight: `Rational`): `Rational`

The exact entitlement remains available for accounting and audit.

**Rejects:** [AllocationError](Examples.WeightedSettlement.md#/declarations/error/416c6c6f636174696f6e4572726f72)

**Preconditions:**

- `weight >= 0.0` rejects `AllocationError.NegativeWeight("weight")`
- `totalWeight > 0.0` rejects `AllocationError.ZeroWeight`

**Rule:** `total * weight / totalWeight`

**Called by Trulic functions:** [Examples.WeightedSettlement.Allocate](Examples.WeightedSettlement.md#/declarations/function/416c6c6f63617465), [Examples.WeightedSettlement.EntitlementConserves](Examples.WeightedSettlement.md#/declarations/function/456e7469746c656d656e74436f6e736572766573)

**Verified behaviors:**

- **exact variable divisor** _[verified]_ — listed examples checked
  - `(10.0, weight: 1.0, totalWeight: 3.0)` == 10.0 / 3.0 — inferred: `10.0 / 3.0: Rational`
  - `(0.0, weight: 1.0, totalWeight: 1000003.0)` == 0.0
  - `(10.0, weight: 0.0, totalWeight: 3.0)` == 0.0
  - `(10.0, weight: -1.0, totalWeight: 3.0)` rejects AllocationError.NegativeWeight("weight")
  - `(10.0, weight: 1.0, totalWeight: 0.0)` rejects AllocationError.ZeroWeight

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 7 variants · 3 by rows · 4 by analysis

<a id="/declarations/function/416c6c6f63617465"></a>

### `pure Allocate`(total: [Money](Examples.WeightedSettlement.md#/declarations/alias/4d6f6e6579), firstWeight: `Rational`, secondWeight: `Rational`): [Settlement](Examples.WeightedSettlement.md#/declarations/shape/536574746c656d656e74)

Recipient order decides who receives the remainder; domain checks run on both outputs.

**Rejects:** [AllocationError](Examples.WeightedSettlement.md#/declarations/error/416c6c6f636174696f6e4572726f72)

**Preconditions:**

- `firstWeight >= 0.0` rejects `AllocationError.NegativeWeight("1st")`
- `secondWeight >= 0.0` rejects `AllocationError.NegativeWeight("2nd")`

**Rule:**

<details><summary>Source</summary>

```trulic
{
    let divisor = firstWeight + secondWeight;
    let entitlement = Entitlement(total, firstWeight, divisor);
    let first = entitlement rounded Floor by 0.01;
    let second = total - first;
    return Settlement { First: first, Second: second, ExactFirst: entitlement };
}
```

</details>

**Calls:** [Examples.WeightedSettlement.Entitlement](Examples.WeightedSettlement.md#/declarations/function/456e7469746c656d656e74)

**Called by Trulic functions:** [Examples.WeightedSettlement.AllocateStored](Examples.WeightedSettlement.md#/declarations/function/416c6c6f6361746553746f726564), [Examples.WeightedSettlement.Conserves](Examples.WeightedSettlement.md#/declarations/function/436f6e736572766573)

**Verified behaviors:**

- **weighted settlement and final balance** _[verified]_ — listed examples checked
  - `(10.0, firstWeight: 1.0, secondWeight: 2.0)` is { First: 3.33, Second: 6.67, ExactFirst: 10.0 / 3.0 }
  - `(0.01, firstWeight: 1.0, secondWeight: 1.0)` is { First: 0.0, Second: 0.01, ExactFirst: 0.005 }
  - `(0.0, firstWeight: 1.0, secondWeight: 1.0)` is { First: 0.0, Second: 0.0, ExactFirst: 0.0 }
  - `(10.0, firstWeight: 0.0, secondWeight: 1.0)` is { First: 0.0, Second: 10.0, ExactFirst: 0.0 }
  - `(10.0, firstWeight: 1.0, secondWeight: 0.0)` is { First: 10.0, Second: 0.0, ExactFirst: 10.0 }
  - `(10.0, firstWeight: -1.0, secondWeight: 2.0)` rejects AllocationError.NegativeWeight("1st")
  - `(10.0, firstWeight: 1.0, secondWeight: -1.0)` rejects AllocationError.NegativeWeight("2nd")
  - `(10.0, firstWeight: 0.0, secondWeight: 0.0)` rejects AllocationError.ZeroWeight

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 11 variants · 5 by rows · 6 by analysis

<a id="/declarations/function/436f6e736572766573"></a>

### `pure Conserves`(total: [Money](Examples.WeightedSettlement.md#/declarations/alias/4d6f6e6579), firstWeight: `Rational`, secondWeight: `Rational`): `Boolean`

**Rejects:** [AllocationError](Examples.WeightedSettlement.md#/declarations/error/416c6c6f636174696f6e4572726f72)

**Rule:**

<details><summary>Source</summary>

```trulic
{
    let result = Allocate(total, firstWeight, secondWeight);
    return result.First + result.Second == total.Value;
}
```

</details>

**Calls:** [Examples.WeightedSettlement.Allocate](Examples.WeightedSettlement.md#/declarations/function/416c6c6f63617465)

**Verified behaviors:**

- **remainder preserves the total** _[verified]_ — listed examples checked
  - `(10.0, firstWeight: 1.0, secondWeight: 2.0)` == true
  - `(0.01, firstWeight: 1.0, secondWeight: 1.0)` == true
  - `(10.0, firstWeight: -1.0, secondWeight: 1.0)` rejects AllocationError.NegativeWeight("1st")
  - `(10.0, firstWeight: 0.0, secondWeight: 0.0)` rejects AllocationError.ZeroWeight

**Forall claims:**

- **conservation** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (total, firstWeight, secondWeight)`
  - `(total, firstWeight, secondWeight)` == true — inferred: `total: Money`, `firstWeight: Rational`, `secondWeight: Rational`

**Evidence:** no decision · CC 1

**Mutation:** 4 variants · 4 by rows

<a id="/declarations/function/456e7469746c656d656e74436f6e736572766573"></a>

### `pure EntitlementConserves`(total: [Money](Examples.WeightedSettlement.md#/declarations/alias/4d6f6e6579), weight: `Rational`, totalWeight: `Rational`): `Boolean`

**Rejects:** [AllocationError](Examples.WeightedSettlement.md#/declarations/error/416c6c6f636174696f6e4572726f72)

**Rule:** `Entitlement(total, weight, totalWeight) * totalWeight == total * weight`

**Calls:** [Examples.WeightedSettlement.Entitlement](Examples.WeightedSettlement.md#/declarations/function/456e7469746c656d656e74)

**Verified behaviors:**

- **weighted numerator** _[verified]_ — listed examples checked
  - `(10.0, weight: 1.0, totalWeight: 3.0)` == true
  - `(10.0, weight: -1.0, totalWeight: 3.0)` rejects AllocationError.NegativeWeight("weight")
  - `(10.0, weight: 1.0, totalWeight: 0.0)` rejects AllocationError.ZeroWeight

**Forall claims:**

- **variable divisor** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (total, weight, totalWeight)`
  - `(total, weight, totalWeight)` == true — inferred: `total: Money`, `weight: Rational`, `totalWeight: Rational`

**Evidence:** no decision · CC 1

**Mutation:** 5 variants · 3 by rows · 2 by analysis

<a id="/declarations/function/546f53746f72616765"></a>

### `pure ToStorage`(amount: [Money](Examples.WeightedSettlement.md#/declarations/alias/4d6f6e6579)): `Decimal`

Storage conversion checks the representation after the domain has settled its amounts.

**Rule:** `amount.Value.toDecimalExact()`

**Called by Trulic functions:** [Examples.WeightedSettlement.AllocateStored](Examples.WeightedSettlement.md#/declarations/function/416c6c6f6361746553746f726564)

**Verified behaviors:**

- **exact stored cents** _[verified]_ — listed examples checked
  - `0.33` == 0.33

**Forall claims:**

- **storage preserves value** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (amount)`
  - `amount` == amount.Value — inferred: `amount: Money`, `amount.Value: Rational`

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by analysis

<a id="/declarations/function/416c6c6f6361746553746f726564"></a>

### `pure AllocateStored`(request: [AllocationRequest](Examples.WeightedSettlement.md#/declarations/shape/416c6c6f636174696f6e52657175657374)): [StoredSettlement](Examples.WeightedSettlement.md#/declarations/shape/53746f726564536574746c656d656e74)

**Rejects:** [AllocationError](Examples.WeightedSettlement.md#/declarations/error/416c6c6f636174696f6e4572726f72)

**Rule:**

<details><summary>Source</summary>

```trulic
{
    let settled = Allocate(request.Total, request.FirstWeight, request.SecondWeight);
    return StoredSettlement {
        First: ToStorage(settled.First),
        Second: ToStorage(settled.Second),
        ExactFirst: settled.ExactFirst,
    };
}
```

</details>

**Calls:** [Examples.WeightedSettlement.Allocate](Examples.WeightedSettlement.md#/declarations/function/416c6c6f63617465), [Examples.WeightedSettlement.ToStorage](Examples.WeightedSettlement.md#/declarations/function/546f53746f72616765)

**Verified behaviors:**

- **storage boundary** _[verified]_ — listed examples checked
  - `AllocationRequest { Total: 10.0, FirstWeight: 0.1, SecondWeight: 0.2 }` is { First: 3.33, Second: 6.67, ExactFirst: 10.0 / 3.0 }
  - `AllocationRequest { Total: 10.0, FirstWeight: -1.0, SecondWeight: 2.0 }` rejects AllocationError.NegativeWeight("1st")
  - `AllocationRequest { Total: 10.0, FirstWeight: 0.0, SecondWeight: 0.0 }` rejects AllocationError.ZeroWeight

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

## Types

<a id="/declarations/alias/4d6f6e6579"></a>

### `Money`

**Base type:** `Rational`

**Constraints:**

- `value >= 0.0 && value <= 1000000.0` rejects `OutOfRange("outside settlement range")`
- `value == value rounded Floor by 0.01` rejects `OffGrid`

**Verified construction:**

- **money** _[verified]_ — listed examples checked
  - `0.0` == 0.0
  - `10.0` == 10.0
  - `1000000.0` == 1000000.0
  - `-0.01` rejects OutOfRange — inferred: `OutOfRange: ValidationError`
  - `1000000.01` rejects OutOfRange — inferred: `OutOfRange: ValidationError`
  - `0.001` rejects OffGrid — inferred: `OffGrid: ValidationError`

**Evidence:**

- checks: 6 outcomes · 6 by rows · CC 4; mutation: 10 variants · 4 by rows · 1 by defect · 4 by analysis · 1 equivalent (Z3)

## Errors

<a id="/declarations/error/416c6c6f636174696f6e4572726f72"></a>

### `AllocationError`

- **`NegativeWeight`(Message: `String`)**
- **`ZeroWeight`**

## Shapes

<a id="/declarations/shape/536574746c656d656e74"></a>

### `Settlement`

| Field | Type |
|-------|------|
| `First` | [Money](Examples.WeightedSettlement.md#/declarations/alias/4d6f6e6579) |
| `Second` | [Money](Examples.WeightedSettlement.md#/declarations/alias/4d6f6e6579) |
| `ExactFirst` | `Rational` |

<a id="/declarations/shape/416c6c6f636174696f6e52657175657374"></a>

### `AllocationRequest`

| Field | Type |
|-------|------|
| `Total` | [Money](Examples.WeightedSettlement.md#/declarations/alias/4d6f6e6579) |
| `FirstWeight` | `Rational` |
| `SecondWeight` | `Rational` |

<a id="/declarations/shape/53746f726564536574746c656d656e74"></a>

### `StoredSettlement`

| Field | Type |
|-------|------|
| `First` | `Decimal` |
| `Second` | `Decimal` |
| `ExactFirst` | `Rational` |

## Module evidence

**Evidence:** 14 outcomes · 14 by rows · CC 14

**Mutation:** 39 variants · 20 by rows · 1 by defect · 17 by analysis · 1 equivalent (Z3)

## Trust

No trust entries.

