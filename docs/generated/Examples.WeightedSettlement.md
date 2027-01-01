# Module: Examples.WeightedSettlement

[Source file](../../examples/WeightedSettlement.trulic)

_Project: `examples`_

## Rationale

> A two-recipient payment shares a total according to supplied weights.
> The first recipient receives its exact entitlement rounded down to cents.
> The second receives the balance and absorbs the first settlement remainder.
> This ordered remainder policy preserves the total and the settlement grid.

## Guarantees

- variable divisor · `Entitlement` · proven
- conservation · `Allocate` · proven
- storage preserves value · `ToStorage` · proven

## Scenarios

- exact variable divisor · `Entitlement` · verified
- weighted settlement and final balance · `Allocate` · verified
- exact stored cents · `ToStorage` · verified
- storage boundary · `AllocateStored` · verified
- money · `Money` · verified

**Evidence in this build** · source `6fbde467a6ef`

- **Build:** passed
- **Examples:** 26 passed ([Entitlement](Examples.WeightedSettlement.md#/declarations/function/456e7469746c656d656e74) 6, [Allocate](Examples.WeightedSettlement.md#/declarations/function/416c6c6f63617465) 9, [ToStorage](Examples.WeightedSettlement.md#/declarations/function/546f53746f72616765) 1, [AllocateStored](Examples.WeightedSettlement.md#/declarations/function/416c6c6f6361746553746f726564) 3, [Money](Examples.WeightedSettlement.md#/declarations/alias/4d6f6e6579) 7)
- **Claims about all inputs:** 3 proven: [Entitlement “variable divisor”](Examples.WeightedSettlement.md#/functions/Entitlement/forall/1) `forall (total, weight, totalWeight)`, [Allocate “conservation”](Examples.WeightedSettlement.md#/functions/Allocate/forall/1) `forall (total, firstWeight, secondWeight)`, [ToStorage “storage preserves value”](Examples.WeightedSettlement.md#/functions/ToStorage/forall/1) `forall (amount)`
- **Outcomes:** 14 of 14 with passing evidence (14 by examples: [Money](Examples.WeightedSettlement.md#/declarations/alias/4d6f6e6579) 6, [Entitlement](Examples.WeightedSettlement.md#/declarations/function/456e7469746c656d656e74) 4, [Allocate](Examples.WeightedSettlement.md#/declarations/function/416c6c6f63617465) 4)
- **Would we notice a change?** [33 changes](Examples.WeightedSettlement.md#/evidence) · 32 detected · 1 equivalent
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/456e7469746c656d656e74"></a>

### `pure Entitlement`(total: [Money](Examples.WeightedSettlement.md#/declarations/alias/4d6f6e6579), weight: `Rational`, totalWeight: `Rational`): `Rational`

The exact entitlement remains available for accounting and audit.

**Rejects:** [AllocationError](Examples.WeightedSettlement.md#/declarations/error/416c6c6f636174696f6e4572726f72)

**Preconditions:**

- `weight >= 0.0` rejects `AllocationError.NegativeWeight("weight")`
- `totalWeight > 0.0` rejects `AllocationError.ZeroWeight`

**Rule:** `total * weight / totalWeight`

**Called by Trulic functions:** [Examples.WeightedSettlement.Allocate](Examples.WeightedSettlement.md#/declarations/function/416c6c6f63617465)

**Verified behaviors:**

- **exact variable divisor** _[verified]_ — listed examples checked
  - <a id="/functions/Entitlement/verify/1/row/1"></a>`(10.0, weight: 1.0, totalWeight: 3.0)` == 10.0 / 3.0 — inferred: `10.0 / 3.0: Rational` _[verified]_ — returned a value
  - <a id="/functions/Entitlement/verify/1/row/2"></a>`(0.0, weight: 1.0, totalWeight: 1000003.0)` == 0.0 _[verified]_ — returned a value
  - <a id="/functions/Entitlement/verify/1/row/3"></a>`(10.0, weight: 0.0, totalWeight: 3.0)` == 0.0 _[verified]_ — returned a value
  - <a id="/functions/Entitlement/verify/1/row/4"></a>`(10.0, weight: -1.0, totalWeight: 3.0)` rejects AllocationError.NegativeWeight("weight") _[verified]_ — rejected
    - checks `rejection` (member), `rejection.Message`
  - <a id="/functions/Entitlement/verify/1/row/5"></a>`(10.0, weight: 1.0, totalWeight: 0.0)` rejects AllocationError.ZeroWeight _[verified]_ — rejected
  - <a id="/functions/Entitlement/verify/1/row/6"></a>`(10.0, weight: -1.0, totalWeight: 0.0)` rejects AllocationError.NegativeWeight("weight") _[verified]_ — rejected
    - checks `rejection` (member), `rejection.Message`

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/456e7469746c656d656e74/questions/67A0E299447DC401171930611BC14E6C934CE20428D46D2146CAD5BCBF17CAF3"></a>**What should Entitlement do when weight is 0.00?**
  `Entitlement(0.0, 0.00, 1000003.0)` returned `0`. Based on ["exact variable divisor", row 2](Examples.WeightedSettlement.md#/functions/Entitlement/verify/1/row/2).
- <a id="/declarations/function/456e7469746c656d656e74/questions/028D0E4D4B8E3C94F377780D3EA575558F478361C85641C51A6BEBEBA9F53236"></a>**Should Entitlement return a value when weight is -0.01?**
  `Entitlement(0.0, -0.01, 1000003.0)` rejected with `AllocationError.NegativeWeight`. Based on ["exact variable divisor", row 2](Examples.WeightedSettlement.md#/functions/Entitlement/verify/1/row/2).
- <a id="/declarations/function/456e7469746c656d656e74/questions/ED0411B8AD43686FE234D3B6DCFEABF81C021E7268E1BFB7205B73474556F686"></a>**What should Entitlement do when weight is 0.01?**
  `Entitlement(0.0, 0.01, 1000003.0)` returned `0`. Based on ["exact variable divisor", row 2](Examples.WeightedSettlement.md#/functions/Entitlement/verify/1/row/2).
- <a id="/declarations/function/456e7469746c656d656e74/questions/B2FF859D9F74C36FEFEA3D97089653390ED018F9EAEF54B6B1DEBB1EA7C9E920"></a>**What should Entitlement do when weight is 0.00?**
  `Entitlement(10.0, 0.00, 0.0)` rejected with `AllocationError.ZeroWeight`. Based on ["exact variable divisor", row 5](Examples.WeightedSettlement.md#/functions/Entitlement/verify/1/row/5).
- <a id="/declarations/function/456e7469746c656d656e74/questions/DE5DFF3B9BCDA8F7035F5EEDD63125D2DCCA92DCDB87AB07BE7EC8D9C93FAB0E"></a>**Should Entitlement return a value when weight is -0.01?**
  `Entitlement(10.0, -0.01, 0.0)` rejected with `AllocationError.NegativeWeight`. Based on ["exact variable divisor", row 5](Examples.WeightedSettlement.md#/functions/Entitlement/verify/1/row/5).
- <a id="/declarations/function/456e7469746c656d656e74/questions/1E79C5E038C3BC017A37CA1C01356614ECC1B3C454F03B29C0E292EAA8F1DCAB"></a>**What should Entitlement do when weight is 0.01?**
  `Entitlement(10.0, 0.01, 0.0)` rejected with `AllocationError.ZeroWeight`. Based on ["exact variable divisor", row 5](Examples.WeightedSettlement.md#/functions/Entitlement/verify/1/row/5).

**Claims about all inputs:**

- <a id="/functions/Entitlement/forall/1"></a>**variable divisor** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (total, weight, totalWeight)`
  - Row 1 excludes inputs that `Examples.WeightedSettlement.Entitlement` rejects (line 51, column 12).
  - law `it(total, weight, totalWeight) * totalWeight == total * weight`

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 8 changes · 4 caught by examples · 4 rejected by the compiler

- `check weight >= 0.0; check totalWeight > 0.0 -> check totalWeight > 0.0; check weight >= 0.0` (occurrence 1) caught by `Examples.WeightedSettlement.Entitlement` ["exact variable divisor", row 6](Examples.WeightedSettlement.md#/functions/Entitlement/verify/1/row/6)
- `weight >= 0.0 -> true` (occurrence 1) caught by `Examples.WeightedSettlement.Entitlement` ["exact variable divisor", row 4](Examples.WeightedSettlement.md#/functions/Entitlement/verify/1/row/4), `Examples.WeightedSettlement.Entitlement` ["exact variable divisor", row 6](Examples.WeightedSettlement.md#/functions/Entitlement/verify/1/row/6)
- `>= -> >` (occurrence 1) caught by `Examples.WeightedSettlement.Allocate` ["weighted settlement and final balance", row 4](Examples.WeightedSettlement.md#/functions/Allocate/verify/1/row/4), `Examples.WeightedSettlement.Allocate` ["weighted settlement and final balance", row 9](Examples.WeightedSettlement.md#/functions/Allocate/verify/1/row/9), `Examples.WeightedSettlement.AllocateStored` ["storage boundary", row 3](Examples.WeightedSettlement.md#/functions/AllocateStored/verify/1/row/3), `Examples.WeightedSettlement.Entitlement` ["exact variable divisor", row 3](Examples.WeightedSettlement.md#/functions/Entitlement/verify/1/row/3)
- `/ -> *` (occurrence 1) caught by `Examples.WeightedSettlement.AllocateStored` ["storage boundary", row 1](Examples.WeightedSettlement.md#/functions/AllocateStored/verify/1/row/1), `Examples.WeightedSettlement.Entitlement` ["exact variable divisor", row 1](Examples.WeightedSettlement.md#/functions/Entitlement/verify/1/row/1)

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
    let divisor = firstWeight + secondWeight
    let entitlement = Entitlement(total, firstWeight, divisor)
    let first = entitlement rounded Floor by 0.01
    let second = total - first
    return Settlement { First: first, Second: second, ExactFirst: entitlement }
}
```

</details>

**Calls:** [Examples.WeightedSettlement.Entitlement](Examples.WeightedSettlement.md#/declarations/function/456e7469746c656d656e74)

**Called by Trulic functions:** [Examples.WeightedSettlement.AllocateStored](Examples.WeightedSettlement.md#/declarations/function/416c6c6f6361746553746f726564)

**Verified behaviors:**

- **weighted settlement and final balance** _[verified]_ — listed examples checked
  - <a id="/functions/Allocate/verify/1/row/1"></a>`(10.0, firstWeight: 1.0, secondWeight: 2.0)` is { First: 3.33, Second: 6.67, ExactFirst: 10.0 / 3.0 } _[verified]_ — returned a value
    - checks `result.First`, `result.Second`, `result.ExactFirst`
  - <a id="/functions/Allocate/verify/1/row/2"></a>`(0.01, firstWeight: 1.0, secondWeight: 1.0)` is { First: 0.0, Second: 0.01, ExactFirst: 0.005 } _[verified]_ — returned a value
    - checks `result.First`, `result.Second`, `result.ExactFirst`
  - `(0.0, firstWeight: 1.0, secondWeight: 1.0)` is { First: 0.0, Second: 0.0, ExactFirst: 0.0 } _[verified]_ — returned a value
    - checks `result.First`, `result.Second`, `result.ExactFirst`
  - <a id="/functions/Allocate/verify/1/row/4"></a>`(10.0, firstWeight: 0.0, secondWeight: 1.0)` is { First: 0.0, Second: 10.0, ExactFirst: 0.0 } _[verified]_ — returned a value
    - checks `result.First`, `result.Second`, `result.ExactFirst`
  - <a id="/functions/Allocate/verify/1/row/5"></a>`(10.0, firstWeight: 1.0, secondWeight: 0.0)` is { First: 10.0, Second: 0.0, ExactFirst: 10.0 } _[verified]_ — returned a value
    - checks `result.First`, `result.Second`, `result.ExactFirst`
  - <a id="/functions/Allocate/verify/1/row/6"></a>`(10.0, firstWeight: -1.0, secondWeight: 2.0)` rejects AllocationError.NegativeWeight("1st") _[verified]_ — rejected
    - checks `rejection` (member), `rejection.Message`
  - <a id="/functions/Allocate/verify/1/row/7"></a>`(10.0, firstWeight: 1.0, secondWeight: -1.0)` rejects AllocationError.NegativeWeight("2nd") _[verified]_ — rejected
    - checks `rejection` (member), `rejection.Message`
  - <a id="/functions/Allocate/verify/1/row/8"></a>`(10.0, firstWeight: -1.0, secondWeight: -1.0)` rejects AllocationError.NegativeWeight("1st") _[verified]_ — rejected
    - checks `rejection` (member), `rejection.Message`
  - <a id="/functions/Allocate/verify/1/row/9"></a>`(10.0, firstWeight: 0.0, secondWeight: 0.0)` rejects AllocationError.ZeroWeight _[verified]_ — rejected

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/416c6c6f63617465/questions/63AC8756D086157E3D7C02CC17E98239A312419C9BE0FE2C02114F92F88AE281"></a>**Should Allocate return a value when firstWeight is -0.01?**
  `Allocate(10.0, -0.01, 2.0)` rejected with `AllocationError.NegativeWeight`. Based on ["weighted settlement and final balance", row 1](Examples.WeightedSettlement.md#/functions/Allocate/verify/1/row/1).
- <a id="/declarations/function/416c6c6f63617465/questions/5CB86BE8550F60165A88491CA340577EE2BEFA4E380750D314416C2485E2366C"></a>**Should Allocate return a value when firstWeight is -0.01?**
  `Allocate(10.0, -0.01, 1.0)` rejected with `AllocationError.NegativeWeight`. Based on ["weighted settlement and final balance", row 4](Examples.WeightedSettlement.md#/functions/Allocate/verify/1/row/4).
- <a id="/declarations/function/416c6c6f63617465/questions/7FACDF2ABCF49C694159E688E45A194D64F6B80E46936D43FC55D69C4B7BFF96"></a>**What should Allocate do when firstWeight is 0.00?**
  `Allocate(10.0, 0.00, -1.0)` rejected with `AllocationError.NegativeWeight`. Based on ["weighted settlement and final balance", row 7](Examples.WeightedSettlement.md#/functions/Allocate/verify/1/row/7).
- <a id="/declarations/function/416c6c6f63617465/questions/3446EB024FEECCE8982255AEC9DF3F4B4BAC2DDDCFD756CA716B309F5B30AE55"></a>**Should Allocate return a value when firstWeight is -0.01?**
  `Allocate(10.0, -0.01, -1.0)` rejected with `AllocationError.NegativeWeight`. Based on ["weighted settlement and final balance", row 7](Examples.WeightedSettlement.md#/functions/Allocate/verify/1/row/7).
- <a id="/declarations/function/416c6c6f63617465/questions/1E3E19F563325327091F393EC0F20C09E1501398A7028AB5346079EDC6BA4911"></a>**What should Allocate do when firstWeight is 0.01?**
  `Allocate(10.0, 0.01, -1.0)` rejected with `AllocationError.NegativeWeight`. Based on ["weighted settlement and final balance", row 7](Examples.WeightedSettlement.md#/functions/Allocate/verify/1/row/7).

**Claims about all inputs:**

- <a id="/functions/Allocate/forall/1"></a>**conservation** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (total, firstWeight, secondWeight)`
  - Row 1 excludes inputs that `Examples.WeightedSettlement.Allocate` rejects (line 83, column 5).
  - `(total, firstWeight, secondWeight)` is { First + Second == total.Value } — inferred: `total: Money`, `firstWeight: Rational`, `secondWeight: Rational`

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 12 changes · 7 caught by examples · 5 rejected by the compiler

- `(firstWeight: Rational, secondWeight: Rational) -> (secondWeight: Rational, firstWeight: Rational)` (occurrence 1) caught by `Examples.WeightedSettlement.Allocate` ["weighted settlement and final balance", row 1](Examples.WeightedSettlement.md#/functions/Allocate/verify/1/row/1), `Examples.WeightedSettlement.Allocate` ["weighted settlement and final balance", row 4](Examples.WeightedSettlement.md#/functions/Allocate/verify/1/row/4), `Examples.WeightedSettlement.Allocate` ["weighted settlement and final balance", row 5](Examples.WeightedSettlement.md#/functions/Allocate/verify/1/row/5), `Examples.WeightedSettlement.AllocateStored` ["storage boundary", row 1](Examples.WeightedSettlement.md#/functions/AllocateStored/verify/1/row/1)
- `check firstWeight >= 0.0; check secondWeight >= 0.0 -> check secondWeight >= 0.0; check firstWeight >= 0.0` (occurrence 1) caught by `Examples.WeightedSettlement.Allocate` ["weighted settlement and final balance", row 8](Examples.WeightedSettlement.md#/functions/Allocate/verify/1/row/8)
- `firstWeight >= 0.0 -> true` (occurrence 1) caught by `Examples.WeightedSettlement.Allocate` ["weighted settlement and final balance", row 6](Examples.WeightedSettlement.md#/functions/Allocate/verify/1/row/6), `Examples.WeightedSettlement.Allocate` ["weighted settlement and final balance", row 8](Examples.WeightedSettlement.md#/functions/Allocate/verify/1/row/8), `Examples.WeightedSettlement.AllocateStored` ["storage boundary", row 2](Examples.WeightedSettlement.md#/functions/AllocateStored/verify/1/row/2)
- `>= -> >` (occurrence 1) caught by `Examples.WeightedSettlement.Allocate` ["weighted settlement and final balance", row 4](Examples.WeightedSettlement.md#/functions/Allocate/verify/1/row/4), `Examples.WeightedSettlement.Allocate` ["weighted settlement and final balance", row 9](Examples.WeightedSettlement.md#/functions/Allocate/verify/1/row/9), `Examples.WeightedSettlement.AllocateStored` ["storage boundary", row 3](Examples.WeightedSettlement.md#/functions/AllocateStored/verify/1/row/3)
- `>= -> >` (occurrence 2) caught by `Examples.WeightedSettlement.Allocate` ["weighted settlement and final balance", row 5](Examples.WeightedSettlement.md#/functions/Allocate/verify/1/row/5), `Examples.WeightedSettlement.Allocate` ["weighted settlement and final balance", row 9](Examples.WeightedSettlement.md#/functions/Allocate/verify/1/row/9), `Examples.WeightedSettlement.AllocateStored` ["storage boundary", row 3](Examples.WeightedSettlement.md#/functions/AllocateStored/verify/1/row/3)
- `Floor -> Ceiling` (occurrence 1) caught by `Examples.WeightedSettlement.Allocate` ["weighted settlement and final balance", row 1](Examples.WeightedSettlement.md#/functions/Allocate/verify/1/row/1), `Examples.WeightedSettlement.Allocate` ["weighted settlement and final balance", row 2](Examples.WeightedSettlement.md#/functions/Allocate/verify/1/row/2), `Examples.WeightedSettlement.AllocateStored` ["storage boundary", row 1](Examples.WeightedSettlement.md#/functions/AllocateStored/verify/1/row/1)
- `by 0.01 -> by 0.1` (occurrence 1) caught by `Examples.WeightedSettlement.Allocate` ["weighted settlement and final balance", row 1](Examples.WeightedSettlement.md#/functions/Allocate/verify/1/row/1), `Examples.WeightedSettlement.AllocateStored` ["storage boundary", row 1](Examples.WeightedSettlement.md#/functions/AllocateStored/verify/1/row/1)

<a id="/declarations/function/546f53746f72616765"></a>

### `pure ToStorage`(amount: [Money](Examples.WeightedSettlement.md#/declarations/alias/4d6f6e6579)): `Decimal`

Storage conversion checks the representation after the domain has settled its amounts.

**Rule:** `amount.Value.toDecimalExact()`

**Called by Trulic functions:** [Examples.WeightedSettlement.AllocateStored](Examples.WeightedSettlement.md#/declarations/function/416c6c6f6361746553746f726564)

**Verified behaviors:**

- **exact stored cents** _[verified]_ — listed examples checked
  - `0.33` == 0.33 _[verified]_ — returned a value

**Claims about all inputs:**

- <a id="/functions/ToStorage/forall/1"></a>**storage preserves value** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (amount)`
  - `amount` == amount.Value — inferred: `amount: Money`, `amount.Value: Rational`

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 rejected by the compiler

<a id="/declarations/function/416c6c6f6361746553746f726564"></a>

### `pure AllocateStored`(request: [AllocationRequest](Examples.WeightedSettlement.md#/declarations/shape/416c6c6f636174696f6e52657175657374)): [StoredSettlement](Examples.WeightedSettlement.md#/declarations/shape/53746f726564536574746c656d656e74)

**Rejects:** [AllocationError](Examples.WeightedSettlement.md#/declarations/error/416c6c6f636174696f6e4572726f72)

**Rule:**

<details><summary>Source</summary>

```trulic
{
    let settled = Allocate(request.Total, request.FirstWeight, request.SecondWeight)
    return StoredSettlement {
        First: ToStorage(settled.First)
        Second: ToStorage(settled.Second)
        ExactFirst: settled.ExactFirst
    }
}
```

</details>

**Calls:** [Examples.WeightedSettlement.Allocate](Examples.WeightedSettlement.md#/declarations/function/416c6c6f63617465), [Examples.WeightedSettlement.ToStorage](Examples.WeightedSettlement.md#/declarations/function/546f53746f72616765)

**Verified behaviors:**

- **storage boundary** _[verified]_ — listed examples checked
  - <a id="/functions/AllocateStored/verify/1/row/1"></a>`AllocationRequest { Total: 10.0, FirstWeight: 0.1, SecondWeight: 0.2 }` is { First: 3.33, Second: 6.67, ExactFirst: 10.0 / 3.0 } _[verified]_ — returned a value
    - checks `result.First`, `result.Second`, `result.ExactFirst`
  - <a id="/functions/AllocateStored/verify/1/row/2"></a>`AllocationRequest { Total: 10.0, FirstWeight: -1.0, SecondWeight: 2.0 }` rejects AllocationError.NegativeWeight("1st") _[verified]_ — rejected
    - checks `rejection` (member), `rejection.Message`
  - <a id="/functions/AllocateStored/verify/1/row/3"></a>`AllocationRequest { Total: 10.0, FirstWeight: 0.0, SecondWeight: 0.0 }` rejects AllocationError.ZeroWeight _[verified]_ — rejected

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 caught by examples

- `Allocate(request.Total, request.FirstWeight, request.SecondWeight) -> Allocate(request.Total, request.SecondWeight, request.FirstWeight)` (occurrence 1) caught by `Examples.WeightedSettlement.AllocateStored` ["storage boundary", row 1](Examples.WeightedSettlement.md#/functions/AllocateStored/verify/1/row/1), `Examples.WeightedSettlement.AllocateStored` ["storage boundary", row 2](Examples.WeightedSettlement.md#/functions/AllocateStored/verify/1/row/2)

## Types

<a id="/declarations/alias/4d6f6e6579"></a>

### `Money`

**Base type:** `Rational`

**Constraints:**

- `value >= 0.0 && value <= 1000000.0` rejects `OutOfRange("outside settlement range")`
- `value == value rounded Floor by 0.01` rejects `OffGrid`

**Verified construction:**

- **money** _[verified]_ — listed examples checked
  - `0.0` == 0.0 _[verified]_ — execution unknown
  - `10.0` == 10.0 _[verified]_ — execution unknown
  - `1000000.0` == 1000000.0 _[verified]_ — execution unknown
  - <a id="/types/Money/verify/1/row/4"></a>`-0.01` rejects OutOfRange — inferred: `OutOfRange: ValidationError` _[verified]_ — execution unknown
  - <a id="/types/Money/verify/1/row/5"></a>`1000000.01` rejects OutOfRange — inferred: `OutOfRange: ValidationError` _[verified]_ — execution unknown
  - <a id="/types/Money/verify/1/row/6"></a>`0.001` rejects OffGrid — inferred: `OffGrid: ValidationError` _[verified]_ — execution unknown
  - <a id="/types/Money/verify/1/row/7"></a>`-0.001` rejects OutOfRange — inferred: `OutOfRange: ValidationError` _[verified]_ — execution unknown

**Evidence:**

- checks: 6 outcomes · 6 by rows · CC 4; mutation: 10 changes · 5 caught by examples · 1 caused runtime errors · 3 rejected by the compiler · 1 proved equivalent

- `&& -> ||` (occurrence 1) caught by `check:Examples.WeightedSettlement.Money` ["money", row 4](Examples.WeightedSettlement.md#/types/Money/verify/1/row/4), `check:Examples.WeightedSettlement.Money` ["money", row 5](Examples.WeightedSettlement.md#/types/Money/verify/1/row/5), `check:Examples.WeightedSettlement.Money` ["money", row 7](Examples.WeightedSettlement.md#/types/Money/verify/1/row/7)
- `value >= 0.0 && value <= 1000000.0 -> value <= 1000000.0` (occurrence 1) caught by `check:Examples.WeightedSettlement.Money` ["money", row 4](Examples.WeightedSettlement.md#/types/Money/verify/1/row/4), `check:Examples.WeightedSettlement.Money` ["money", row 7](Examples.WeightedSettlement.md#/types/Money/verify/1/row/7)
- `value >= 0.0 && value <= 1000000.0 -> value >= 0.0` (occurrence 1) caught by `check:Examples.WeightedSettlement.Money` ["money", row 5](Examples.WeightedSettlement.md#/types/Money/verify/1/row/5)
- `value == value rounded Floor by 0.01 -> true` (occurrence 1) caught by `check:Examples.WeightedSettlement.Money` ["money", row 6](Examples.WeightedSettlement.md#/types/Money/verify/1/row/6)
- `by 0.01 -> by 0.001` (occurrence 1) caught by `check:Examples.WeightedSettlement.Money` ["money", row 6](Examples.WeightedSettlement.md#/types/Money/verify/1/row/6)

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

## Verification work

- `Examples.WeightedSettlement.Entitlement` at 50:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 134, lost 0. Completed checks per assertion #1 = 66. Evaluator calls 200, reused observations 0.
- `Examples.WeightedSettlement.Allocate` at 82:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 132, lost 0. Completed checks per assertion #1 = 68. Evaluator calls 200, reused observations 0.
- `Examples.WeightedSettlement.ToStorage` at 92:3 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 0, lost 0. Completed checks per assertion #1 = 200. Evaluator calls 200, reused observations 0.
- `Examples.WeightedSettlement.Entitlement` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 6, Trace 1, Boundary 10, Draw 1. Independent draws 1. Generator 5, seed withheld.
- `Examples.WeightedSettlement.Allocate` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 9, Trace 1, Boundary 6, Draw 1. Independent draws 1. Generator 5, seed withheld.
- `Examples.WeightedSettlement.ToStorage` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 1, Trace 1, Boundary 7, Draw 14. Independent draws 1. Generator 5, seed withheld.
- `Examples.WeightedSettlement.AllocateStored` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 3, Boundary 13, Draw 1. Independent draws 1. Generator 5, seed withheld.
- `Examples.WeightedSettlement.Entitlement` claim at 50:3, assertion 1 bindings · proof control on prior inputs only · checked only the available bindings. Distinct inputs 17 of 17, checked 4, excluded 13, lost 0. Evaluator calls 17. Evaluator only. Sources Example 6, Trace 1, Boundary 10, Draw 1. Independent draws 0. Generator 5, seed withheld.
- `Examples.WeightedSettlement.Allocate` claim at 82:3, assertion 1 bindings · proof control on prior inputs only · checked only the available bindings. Distinct inputs 17 of 17, checked 8, excluded 9, lost 0. Evaluator calls 17. Evaluator only. Sources Example 9, Trace 1, Boundary 6, Draw 1. Independent draws 0. Generator 5, seed withheld.
- `Examples.WeightedSettlement.ToStorage` claim at 92:3, assertion 1 bindings · proof control on prior inputs only · checked only the available bindings. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 1, Trace 1, Boundary 7, Draw 14. Independent draws 0. Generator 5, seed withheld.
- Exploration · questions 7, failures 0, unresolved 4.
- Inputs from the budget 68. Evaluator calls 119, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.
- Claim samples 3 · evaluator calls 600, reused observations 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 14 outcomes · 14 by rows · CC 12

**Mutation:** 33 changes · 18 caught by examples · 1 caused runtime errors · 13 rejected by the compiler · 1 proved equivalent

## Trust

No trust entries.

