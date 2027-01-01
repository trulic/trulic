# Module: Patterns.Money

[Source file](../../patterns/money.trulic)

_Project: `patterns`_

## Rationale

> Currency-safe monetary arithmetic: every operation either matches
> currencies or rejects, and allocation never creates or destroys a
> minor unit. This module is a copy-ready template (ADR-0015): copy it
> into your domain, rename the module, and adjust the decision points
> marked DECISION below. The verification travels with the source, so
> your own build discharges it from the moment of copy.

## Scenarios

- same currency adds · `Add` · verified
- different currency rejects · `Add` · verified
- subtraction may go negative (signed amounts) · `Subtract` · verified
- different currency rejects · `Subtract` · verified
- scaling by a negative factor flips the sign · `Multiply` · verified
- orders by amount · `LessThan` · verified
- different currency rejects · `LessThan` · verified
- orders by amount · `GreaterThan` · verified
- different currency rejects · `GreaterThan` · verified
- even three-way split gives the extra cent to the first part · `Allocate` · verified
- largest remainder wins the leftover cent · `Allocate` · verified
- negative totals allocate symmetrically · `Allocate` · verified
- zero-weight parts get nothing · `Allocate` · verified
- unusable weights reject · `Allocate` · verified
- off-grid total rejects · `Allocate` · verified
- three-way split distributes the extra cent first · `AllocateEvenly` · verified
- zero parts reject · `AllocateEvenly` · verified
- a split stops at a hundred parts · `AllocateEvenly` · verified
- off-grid total rejects · `AllocateEvenly` · verified
- parts always sum to the whole · `AllocationDrift` · verified
- unusable weights reject · `AllocationDrift` · verified
- off-grid total rejects · `AllocationDrift` · verified

**Evidence in this build** · source `1e4f0e705935`

- **Build:** passed
- **Examples:** 35 passed ([Add](Patterns.Money.md#/declarations/function/416464) 2, [Subtract](Patterns.Money.md#/declarations/function/5375627472616374) 2, [Multiply](Patterns.Money.md#/declarations/function/4d756c7469706c79) 1, [LessThan](Patterns.Money.md#/declarations/function/4c6573735468616e) 3, [GreaterThan](Patterns.Money.md#/declarations/function/477265617465725468616e) 3, [Allocate](Patterns.Money.md#/declarations/function/416c6c6f63617465) 10, [AllocateEvenly](Patterns.Money.md#/declarations/function/416c6c6f636174654576656e6c79) 5, [AllocationDrift](Patterns.Money.md#/declarations/function/416c6c6f636174696f6e4472696674) 9)
- **Claims about all inputs:** none
- **Outcomes:** 22 of 22 with passing evidence (22 by examples: [Add](Patterns.Money.md#/declarations/function/416464) 2, [Subtract](Patterns.Money.md#/declarations/function/5375627472616374) 2, [LessThan](Patterns.Money.md#/declarations/function/4c6573735468616e) 2, [GreaterThan](Patterns.Money.md#/declarations/function/477265617465725468616e) 2, [Allocate](Patterns.Money.md#/declarations/function/416c6c6f63617465) 8, [AllocateEvenly](Patterns.Money.md#/declarations/function/416c6c6f636174654576656e6c79) 4, [AllocationDrift](Patterns.Money.md#/declarations/function/416c6c6f636174696f6e4472696674) 2)
- **Would we notice a change?** [57 changes](Patterns.Money.md#/evidence) · 55 detected · 2 equivalent
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/416464"></a>

### `pure Add`(a: [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565), b: [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565)): [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565)

**Rejects:** [MoneyError](Patterns.Money.md#/declarations/error/4d6f6e65794572726f72)

**Preconditions:**

- `a.Currency == b.Currency` rejects `MoneyError.CurrencyMismatch { Expected: a.Currency, Actual: b.Currency }`

**Rule:**

```trulic
MoneyValue {
    Amount: a.Amount + b.Amount
    Currency: a.Currency
}
```

**Verified behaviors:**

- **same currency adds** _[verified]_ — listed examples checked
  - <a id="/functions/Add/verify/1/row/1"></a>`(a: MoneyValue.TenUsd, b: MoneyValue.TenUsd)` is { Amount: 20.00, Currency: "USD" } _[verified]_ — returned a value
    - checks `result.Amount`, `result.Currency`
- **different currency rejects** _[verified]_ — listed examples checked
  - <a id="/functions/Add/verify/2/row/1"></a>`(a: MoneyValue.TenUsd, b: MoneyValue.FiveEur)` rejects MoneyError.CurrencyMismatch { Expected: "USD", Actual: "EUR" } _[verified]_ — rejected
    - checks `rejection` (member), `rejection.Expected`, `rejection.Actual`

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 4 changes · 3 caught by examples · 1 proved equivalent

- `a.Currency == b.Currency -> true` (occurrence 1) caught by `Patterns.Money.Add` ["different currency rejects", row 1](Patterns.Money.md#/functions/Add/verify/2/row/1)
- `== -> !=` (occurrence 1) caught by `Patterns.Money.Add` ["different currency rejects", row 1](Patterns.Money.md#/functions/Add/verify/2/row/1), `Patterns.Money.Add` ["same currency adds", row 1](Patterns.Money.md#/functions/Add/verify/1/row/1)
- `+ -> -` (occurrence 1) caught by `Patterns.Money.Add` ["same currency adds", row 1](Patterns.Money.md#/functions/Add/verify/1/row/1)

<a id="/declarations/function/5375627472616374"></a>

### `pure Subtract`(a: [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565), b: [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565)): [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565)

**Rejects:** [MoneyError](Patterns.Money.md#/declarations/error/4d6f6e65794572726f72)

**Preconditions:**

- `a.Currency == b.Currency` rejects `MoneyError.CurrencyMismatch { Expected: a.Currency, Actual: b.Currency }`

**Rule:**

```trulic
MoneyValue {
    Amount: a.Amount - b.Amount
    Currency: a.Currency
}
```

**Verified behaviors:**

- **subtraction may go negative (signed amounts)** _[verified]_ — listed examples checked
  - <a id="/functions/Subtract/verify/1/row/1"></a>`(a: MoneyValue.UsdRefund, b: MoneyValue.TenUsd)` is { Amount: -12.50, Currency: "USD" } _[verified]_ — returned a value
    - checks `result.Amount`, `result.Currency`
- **different currency rejects** _[verified]_ — listed examples checked
  - <a id="/functions/Subtract/verify/2/row/1"></a>`(a: MoneyValue.TenUsd, b: MoneyValue.FiveEur)` rejects MoneyError.CurrencyMismatch { Expected: "USD", Actual: "EUR" } _[verified]_ — rejected
    - checks `rejection` (member), `rejection.Expected`, `rejection.Actual`

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 4 changes · 4 caught by examples

- `(a: MoneyValue, b: MoneyValue) -> (b: MoneyValue, a: MoneyValue)` (occurrence 1) caught by `Patterns.Money.Subtract` ["subtraction may go negative (signed amounts)", row 1](Patterns.Money.md#/functions/Subtract/verify/1/row/1)
- `a.Currency == b.Currency -> true` (occurrence 1) caught by `Patterns.Money.Subtract` ["different currency rejects", row 1](Patterns.Money.md#/functions/Subtract/verify/2/row/1)
- `== -> !=` (occurrence 1) caught by `Patterns.Money.Subtract` ["different currency rejects", row 1](Patterns.Money.md#/functions/Subtract/verify/2/row/1), `Patterns.Money.Subtract` ["subtraction may go negative (signed amounts)", row 1](Patterns.Money.md#/functions/Subtract/verify/1/row/1)
- `- -> +` (occurrence 1) caught by `Patterns.Money.Subtract` ["subtraction may go negative (signed amounts)", row 1](Patterns.Money.md#/functions/Subtract/verify/1/row/1)

<a id="/declarations/function/4d756c7469706c79"></a>

### `pure Multiply`(money: [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565), factor: `Decimal`): [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565)

**Rule:**

```trulic
MoneyValue {
    Amount: money.Amount * factor
    Currency: money.Currency
}
```

**Verified behaviors:**

- **scaling by a negative factor flips the sign** _[verified]_ — listed examples checked
  - `(MoneyValue.TenUsd, -2.0)` is { Amount: -20.00, Currency: "USD" } _[verified]_ — returned a value
    - checks `result.Amount`, `result.Currency`

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 rejected by the compiler

<a id="/declarations/function/4c6573735468616e"></a>

### `pure LessThan`(a: [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565), b: [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565)): `Boolean`

**Rejects:** [MoneyError](Patterns.Money.md#/declarations/error/4d6f6e65794572726f72)

**Preconditions:**

- `a.Currency == b.Currency` rejects `MoneyError.CurrencyMismatch { Expected: a.Currency, Actual: b.Currency }`

**Rule:** `a.Amount < b.Amount`

**Verified behaviors:**

- **orders by amount** _[verified]_ — listed examples checked
  - <a id="/functions/LessThan/verify/1/row/1"></a>`(a: MoneyValue.UsdRefund, b: MoneyValue.TenUsd)` == true _[verified]_ — returned a value
  - <a id="/functions/LessThan/verify/1/row/2"></a>`(a: MoneyValue { Amount: 0.0, Currency: "A" }, b: MoneyValue { Amount: 0.0, Currency: "A" })` == false _[verified]_ — returned a value
- **different currency rejects** _[verified]_ — listed examples checked
  - <a id="/functions/LessThan/verify/2/row/1"></a>`(a: MoneyValue.TenUsd, b: MoneyValue.FiveEur)` rejects MoneyError.CurrencyMismatch { Expected: "USD", Actual: "EUR" } _[verified]_ — rejected
    - checks `rejection` (member), `rejection.Expected`, `rejection.Actual`

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 4 changes · 4 caught by examples

- `(a: MoneyValue, b: MoneyValue) -> (b: MoneyValue, a: MoneyValue)` (occurrence 1) caught by `Patterns.Money.LessThan` ["orders by amount", row 1](Patterns.Money.md#/functions/LessThan/verify/1/row/1)
- `a.Currency == b.Currency -> true` (occurrence 1) caught by `Patterns.Money.LessThan` ["different currency rejects", row 1](Patterns.Money.md#/functions/LessThan/verify/2/row/1)
- `== -> !=` (occurrence 1) caught by `Patterns.Money.LessThan` ["different currency rejects", row 1](Patterns.Money.md#/functions/LessThan/verify/2/row/1), `Patterns.Money.LessThan` ["orders by amount", row 1](Patterns.Money.md#/functions/LessThan/verify/1/row/1), `Patterns.Money.LessThan` ["orders by amount", row 2](Patterns.Money.md#/functions/LessThan/verify/1/row/2)
- `< -> <=` (occurrence 1) caught by `Patterns.Money.LessThan` ["orders by amount", row 2](Patterns.Money.md#/functions/LessThan/verify/1/row/2)

<a id="/declarations/function/477265617465725468616e"></a>

### `pure GreaterThan`(a: [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565), b: [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565)): `Boolean`

**Rejects:** [MoneyError](Patterns.Money.md#/declarations/error/4d6f6e65794572726f72)

**Preconditions:**

- `a.Currency == b.Currency` rejects `MoneyError.CurrencyMismatch { Expected: a.Currency, Actual: b.Currency }`

**Rule:** `a.Amount > b.Amount`

**Verified behaviors:**

- **orders by amount** _[verified]_ — listed examples checked
  - <a id="/functions/GreaterThan/verify/1/row/1"></a>`(a: MoneyValue.TenUsd, b: MoneyValue.UsdRefund)` == true _[verified]_ — returned a value
  - <a id="/functions/GreaterThan/verify/1/row/2"></a>`(a: MoneyValue { Amount: 0.0, Currency: "A" }, b: MoneyValue { Amount: 0.0, Currency: "A" })` == false _[verified]_ — returned a value
- **different currency rejects** _[verified]_ — listed examples checked
  - <a id="/functions/GreaterThan/verify/2/row/1"></a>`(a: MoneyValue.TenUsd, b: MoneyValue.FiveEur)` rejects MoneyError.CurrencyMismatch { Expected: "USD", Actual: "EUR" } _[verified]_ — rejected
    - checks `rejection` (member), `rejection.Expected`, `rejection.Actual`

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 4 changes · 4 caught by examples

- `(a: MoneyValue, b: MoneyValue) -> (b: MoneyValue, a: MoneyValue)` (occurrence 1) caught by `Patterns.Money.GreaterThan` ["orders by amount", row 1](Patterns.Money.md#/functions/GreaterThan/verify/1/row/1)
- `a.Currency == b.Currency -> true` (occurrence 1) caught by `Patterns.Money.GreaterThan` ["different currency rejects", row 1](Patterns.Money.md#/functions/GreaterThan/verify/2/row/1)
- `== -> !=` (occurrence 1) caught by `Patterns.Money.GreaterThan` ["different currency rejects", row 1](Patterns.Money.md#/functions/GreaterThan/verify/2/row/1), `Patterns.Money.GreaterThan` ["orders by amount", row 1](Patterns.Money.md#/functions/GreaterThan/verify/1/row/1), `Patterns.Money.GreaterThan` ["orders by amount", row 2](Patterns.Money.md#/functions/GreaterThan/verify/1/row/2)
- `> -> >=` (occurrence 1) caught by `Patterns.Money.GreaterThan` ["orders by amount", row 2](Patterns.Money.md#/functions/GreaterThan/verify/1/row/2)

<a id="/declarations/function/416c6c6f63617465"></a>

### `pure Allocate`(total: [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565), weights: `List<Decimal>`): List\<[MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565)\>

Splits `total` across `weights` proportionally without losing or
inventing a minor unit. There is deliberately no scalar `Divide`:
allocation makes the settlement grid and remainder policy explicit.

DECISION (remainder rule): largest remainder — every part first gets
its share rounded down to the minor unit, then the leftover minor
units go one each to the parts with the largest remainders; ties
break toward the earliest part, so the result is deterministic.
DECISION (minor unit): cents — `unitsPerMajor` 100.0 and `minorUnit`
0.01 must agree; adjust both for currencies like JPY (1) or BHD (1000).

**Rejects:** [AllocationError](Patterns.Money.md#/declarations/error/416c6c6f636174696f6e4572726f72)

**Preconditions:**

- `total.Amount == total.Amount rounded Floor by 0.01` rejects `AllocationError.OffGridTotal`
- `weights.all(x => x >= 0.0)` rejects `AllocationError.InvalidWeights("negative weight")`

**Rule:**

<details><summary>Source</summary>

```trulic
{
    let weightSum = weights.fold(0.0, (acc, x) => acc + x)
    if (weightSum == 0.0) {
        reject AllocationError.InvalidWeights("weights sum to zero")
    }

    let unitsPerMajor = 100.0
    let minorUnit = 0.01
    let totalMinor = total.Amount * unitsPerMajor

    // Pass 1: floor every part's exact share to the minor-unit grid.
    let shares: List<AllocationShare> = weights.fold([], (acc, x) => acc.add(AllocationShare {
        Index: acc.Length
        Weight: x
        BaseMinor: totalMinor * x / weightSum rounded Floor to 0
    }))

    // Pass 2: give the leftover minor units one each to the parts with the
    // largest remainders. A part's remainder is `totalMinor * Weight -
    // BaseMinor * weightSum` (its exact share minus its floored share,
    // scaled by weightSum), so ranking needs no further division. A part
    // is bumped when fewer parts than there are leftover units outrank it,
    // where an equal remainder at an earlier index also outranks.
    let baseSum = shares.fold(0.0, (acc, s) => acc + s.BaseMinor)
    let leftover = totalMinor - baseSum
    return shares.map(s => {
        let remainder = totalMinor * s.Weight - s.BaseMinor * weightSum
        let outranked = shares.count(o => {
            let theirs = totalMinor * o.Weight - o.BaseMinor * weightSum
            return theirs > remainder || theirs == remainder && o.Index < s.Index
        })
        let bump = outranked < leftover ? 1.0 : 0.0
        return MoneyValue {
            Amount: (s.BaseMinor + bump) * minorUnit
            Currency: total.Currency
        }
    })
}
```

</details>

**Called by Trulic functions:** [Patterns.Money.AllocateEvenly](Patterns.Money.md#/declarations/function/416c6c6f636174654576656e6c79), [Patterns.Money.AllocationDrift](Patterns.Money.md#/declarations/function/416c6c6f636174696f6e4472696674)

**Verified behaviors:**

- **even three-way split gives the extra cent to the first part** _[verified]_ — listed examples checked
  - <a id="/functions/Allocate/verify/1/row/1"></a>`(MoneyValue.TenUsd, [1.0, 1.0, 1.0])` == [MoneyValue { Amount: 3.34, Currency: "USD" }, MoneyValue { Amount: 3.33, Currency: "USD" }, MoneyValue { Amount: 3.33, Currency: "USD" }] _[verified]_ — returned a value
- **largest remainder wins the leftover cent** _[verified]_ — listed examples checked
  - <a id="/functions/Allocate/verify/2/row/1"></a>`(MoneyValue.TenUsd, [1.0, 1.0, 7.0])` == [MoneyValue { Amount: 1.11, Currency: "USD" }, MoneyValue { Amount: 1.11, Currency: "USD" }, MoneyValue { Amount: 7.78, Currency: "USD" }] _[verified]_ — returned a value
- **negative totals allocate symmetrically** _[verified]_ — listed examples checked
  - <a id="/functions/Allocate/verify/3/row/1"></a>`(MoneyValue.UsdRefund, [1.0, 1.0])` == [MoneyValue { Amount: -1.25, Currency: "USD" }, MoneyValue { Amount: -1.25, Currency: "USD" }] _[verified]_ — returned a value
- **zero-weight parts get nothing** _[verified]_ — listed examples checked
  - <a id="/functions/Allocate/verify/4/row/1"></a>`(MoneyValue.TenUsd, [1.0, 0.0])` == [MoneyValue { Amount: 10.00, Currency: "USD" }, MoneyValue { Amount: 0.00, Currency: "USD" }] _[verified]_ — returned a value
- **unusable weights reject** _[verified]_ — listed examples checked
  - <a id="/functions/Allocate/verify/5/row/1"></a>`(MoneyValue.TenUsd, [-1.0, 2.0])` rejects AllocationError.InvalidWeights("negative weight") _[verified]_ — rejected
    - checks `rejection` (member), `rejection.Reason`
  - <a id="/functions/Allocate/verify/5/row/2"></a>`(MoneyValue.TenUsd, [0.0, 0.0])` rejects AllocationError.InvalidWeights("weights sum to zero") _[verified]_ — rejected
    - checks `rejection` (member), `rejection.Reason`
- **off-grid total rejects** _[verified]_ — listed examples checked
  - <a id="/functions/Allocate/verify/6/row/1"></a>`(MoneyValue { Amount: 1.0 / 3.0, Currency: "USD" }, [1.0])` rejects AllocationError.OffGridTotal _[verified]_ — rejected
  - <a id="/functions/Allocate/verify/6/row/2"></a>`(MoneyValue { Amount: 0.015, Currency: "USD" }, [1.0])` rejects AllocationError.OffGridTotal _[verified]_ — rejected
  - <a id="/functions/Allocate/verify/6/row/3"></a>`(MoneyValue { Amount: 0.015, Currency: "USD" }, [-1.0])` rejects AllocationError.OffGridTotal _[verified]_ — rejected
  - <a id="/functions/Allocate/verify/6/row/4"></a>`(MoneyValue { Amount: 0.01, Currency: "USD" }, [1.0])` == [MoneyValue { Amount: 0.01, Currency: "USD" }] _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 5

**Mutation:** 32 changes · 24 caught by examples · 7 rejected by the compiler · 1 proved equivalent

- `check total.Amount == total.Amount rounded Floor by 0.01; check weights.all(x => x >= 0.0) -> check weights.all(x => x >= 0.0); check total.Amount == total.Amount rounded Floor by 0.01` (occurrence 1) caught by `Patterns.Money.Allocate` ["off-grid total rejects", row 3](Patterns.Money.md#/functions/Allocate/verify/6/row/3)
- `total.Amount == total.Amount rounded Floor by 0.01 -> true` (occurrence 1) caught by `Patterns.Money.Allocate` ["off-grid total rejects", row 1](Patterns.Money.md#/functions/Allocate/verify/6/row/1), `Patterns.Money.Allocate` ["off-grid total rejects", row 2](Patterns.Money.md#/functions/Allocate/verify/6/row/2), `Patterns.Money.Allocate` ["off-grid total rejects", row 3](Patterns.Money.md#/functions/Allocate/verify/6/row/3), `Patterns.Money.AllocateEvenly` ["off-grid total rejects", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/4/row/1), `Patterns.Money.AllocationDrift` ["off-grid total rejects", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/3/row/1)
- `== -> !=` (occurrence 1) caught by `Patterns.Money.Allocate` ["even three-way split gives the extra cent to the first part", row 1](Patterns.Money.md#/functions/Allocate/verify/1/row/1), `Patterns.Money.Allocate` ["largest remainder wins the leftover cent", row 1](Patterns.Money.md#/functions/Allocate/verify/2/row/1), `Patterns.Money.Allocate` ["negative totals allocate symmetrically", row 1](Patterns.Money.md#/functions/Allocate/verify/3/row/1), `Patterns.Money.Allocate` ["off-grid total rejects", row 1](Patterns.Money.md#/functions/Allocate/verify/6/row/1), `Patterns.Money.Allocate` ["off-grid total rejects", row 2](Patterns.Money.md#/functions/Allocate/verify/6/row/2), `Patterns.Money.Allocate` ["off-grid total rejects", row 3](Patterns.Money.md#/functions/Allocate/verify/6/row/3), `Patterns.Money.Allocate` ["off-grid total rejects", row 4](Patterns.Money.md#/functions/Allocate/verify/6/row/4), `Patterns.Money.Allocate` ["unusable weights reject", row 1](Patterns.Money.md#/functions/Allocate/verify/5/row/1), `Patterns.Money.Allocate` ["unusable weights reject", row 2](Patterns.Money.md#/functions/Allocate/verify/5/row/2), `Patterns.Money.Allocate` ["zero-weight parts get nothing", row 1](Patterns.Money.md#/functions/Allocate/verify/4/row/1), `Patterns.Money.AllocateEvenly` ["a split stops at a hundred parts", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/3/row/1), `Patterns.Money.AllocateEvenly` ["off-grid total rejects", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/4/row/1), `Patterns.Money.AllocateEvenly` ["three-way split distributes the extra cent first", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/1/row/1), `Patterns.Money.AllocationDrift` ["off-grid total rejects", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/3/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/2), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 3](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/3), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 4](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/4), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 5](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/5), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 6](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/6)
- `by 0.01 -> by 0.001` (occurrence 1) caught by `Patterns.Money.Allocate` ["off-grid total rejects", row 2](Patterns.Money.md#/functions/Allocate/verify/6/row/2), `Patterns.Money.Allocate` ["off-grid total rejects", row 3](Patterns.Money.md#/functions/Allocate/verify/6/row/3)
- `by 0.01 -> by 0.1` (occurrence 1) caught by `Patterns.Money.Allocate` ["off-grid total rejects", row 4](Patterns.Money.md#/functions/Allocate/verify/6/row/4)
- `weights.all(x => x >= 0.0) -> true` (occurrence 1) caught by `Patterns.Money.Allocate` ["unusable weights reject", row 1](Patterns.Money.md#/functions/Allocate/verify/5/row/1)
- `>= -> >` (occurrence 1) caught by `Patterns.Money.Allocate` ["unusable weights reject", row 2](Patterns.Money.md#/functions/Allocate/verify/5/row/2), `Patterns.Money.Allocate` ["zero-weight parts get nothing", row 1](Patterns.Money.md#/functions/Allocate/verify/4/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 6](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/6)
- `+ -> -` (occurrence 1) caught by `Patterns.Money.Allocate` ["even three-way split gives the extra cent to the first part", row 1](Patterns.Money.md#/functions/Allocate/verify/1/row/1), `Patterns.Money.Allocate` ["largest remainder wins the leftover cent", row 1](Patterns.Money.md#/functions/Allocate/verify/2/row/1), `Patterns.Money.Allocate` ["negative totals allocate symmetrically", row 1](Patterns.Money.md#/functions/Allocate/verify/3/row/1), `Patterns.Money.Allocate` ["off-grid total rejects", row 4](Patterns.Money.md#/functions/Allocate/verify/6/row/4), `Patterns.Money.Allocate` ["zero-weight parts get nothing", row 1](Patterns.Money.md#/functions/Allocate/verify/4/row/1), `Patterns.Money.AllocateEvenly` ["a split stops at a hundred parts", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/3/row/1), `Patterns.Money.AllocateEvenly` ["three-way split distributes the extra cent first", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/2), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 3](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/3), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 4](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/4), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 5](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/5), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 6](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/6)
- `Floor -> Ceiling` (occurrence 2) caught by `Patterns.Money.Allocate` ["even three-way split gives the extra cent to the first part", row 1](Patterns.Money.md#/functions/Allocate/verify/1/row/1), `Patterns.Money.Allocate` ["largest remainder wins the leftover cent", row 1](Patterns.Money.md#/functions/Allocate/verify/2/row/1), `Patterns.Money.AllocateEvenly` ["three-way split distributes the extra cent first", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/2), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 4](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/4)
- `to 0 -> to 1` (occurrence 1) caught by `Patterns.Money.Allocate` ["even three-way split gives the extra cent to the first part", row 1](Patterns.Money.md#/functions/Allocate/verify/1/row/1), `Patterns.Money.Allocate` ["largest remainder wins the leftover cent", row 1](Patterns.Money.md#/functions/Allocate/verify/2/row/1), `Patterns.Money.AllocateEvenly` ["three-way split distributes the extra cent first", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/2), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 4](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/4)
- `/ -> *` (occurrence 1) caught by `Patterns.Money.Allocate` ["even three-way split gives the extra cent to the first part", row 1](Patterns.Money.md#/functions/Allocate/verify/1/row/1), `Patterns.Money.Allocate` ["largest remainder wins the leftover cent", row 1](Patterns.Money.md#/functions/Allocate/verify/2/row/1), `Patterns.Money.Allocate` ["negative totals allocate symmetrically", row 1](Patterns.Money.md#/functions/Allocate/verify/3/row/1), `Patterns.Money.AllocateEvenly` ["a split stops at a hundred parts", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/3/row/1), `Patterns.Money.AllocateEvenly` ["three-way split distributes the extra cent first", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/2), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 4](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/4), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 5](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/5)
- `+ -> -` (occurrence 2) caught by `Patterns.Money.Allocate` ["even three-way split gives the extra cent to the first part", row 1](Patterns.Money.md#/functions/Allocate/verify/1/row/1), `Patterns.Money.Allocate` ["largest remainder wins the leftover cent", row 1](Patterns.Money.md#/functions/Allocate/verify/2/row/1), `Patterns.Money.Allocate` ["off-grid total rejects", row 4](Patterns.Money.md#/functions/Allocate/verify/6/row/4), `Patterns.Money.Allocate` ["zero-weight parts get nothing", row 1](Patterns.Money.md#/functions/Allocate/verify/4/row/1), `Patterns.Money.AllocateEvenly` ["a split stops at a hundred parts", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/3/row/1), `Patterns.Money.AllocateEvenly` ["three-way split distributes the extra cent first", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/2), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 3](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/3), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 4](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/4), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 5](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/5), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 6](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/6)
- `- -> +` (occurrence 1) caught by `Patterns.Money.Allocate` ["even three-way split gives the extra cent to the first part", row 1](Patterns.Money.md#/functions/Allocate/verify/1/row/1), `Patterns.Money.Allocate` ["largest remainder wins the leftover cent", row 1](Patterns.Money.md#/functions/Allocate/verify/2/row/1), `Patterns.Money.Allocate` ["off-grid total rejects", row 4](Patterns.Money.md#/functions/Allocate/verify/6/row/4), `Patterns.Money.Allocate` ["zero-weight parts get nothing", row 1](Patterns.Money.md#/functions/Allocate/verify/4/row/1), `Patterns.Money.AllocateEvenly` ["a split stops at a hundred parts", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/3/row/1), `Patterns.Money.AllocateEvenly` ["three-way split distributes the extra cent first", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/2), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 3](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/3), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 4](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/4), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 5](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/5), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 6](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/6)
- `- -> +` (occurrence 2) caught by `Patterns.Money.Allocate` ["even three-way split gives the extra cent to the first part", row 1](Patterns.Money.md#/functions/Allocate/verify/1/row/1), `Patterns.Money.Allocate` ["largest remainder wins the leftover cent", row 1](Patterns.Money.md#/functions/Allocate/verify/2/row/1), `Patterns.Money.AllocateEvenly` ["three-way split distributes the extra cent first", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/2), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 4](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/4)
- `* -> /` (occurrence 4) caught by `Patterns.Money.Allocate` ["even three-way split gives the extra cent to the first part", row 1](Patterns.Money.md#/functions/Allocate/verify/1/row/1), `Patterns.Money.Allocate` ["largest remainder wins the leftover cent", row 1](Patterns.Money.md#/functions/Allocate/verify/2/row/1), `Patterns.Money.AllocateEvenly` ["three-way split distributes the extra cent first", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/2), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 4](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/4)
- `- -> +` (occurrence 3) caught by `Patterns.Money.Allocate` ["even three-way split gives the extra cent to the first part", row 1](Patterns.Money.md#/functions/Allocate/verify/1/row/1), `Patterns.Money.Allocate` ["largest remainder wins the leftover cent", row 1](Patterns.Money.md#/functions/Allocate/verify/2/row/1), `Patterns.Money.AllocateEvenly` ["three-way split distributes the extra cent first", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/2), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 4](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/4)
- `* -> /` (occurrence 6) caught by `Patterns.Money.Allocate` ["even three-way split gives the extra cent to the first part", row 1](Patterns.Money.md#/functions/Allocate/verify/1/row/1), `Patterns.Money.Allocate` ["largest remainder wins the leftover cent", row 1](Patterns.Money.md#/functions/Allocate/verify/2/row/1), `Patterns.Money.AllocateEvenly` ["three-way split distributes the extra cent first", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/2), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 4](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/4)
- `|| -> &&` (occurrence 1) caught by `Patterns.Money.Allocate` ["even three-way split gives the extra cent to the first part", row 1](Patterns.Money.md#/functions/Allocate/verify/1/row/1), `Patterns.Money.Allocate` ["largest remainder wins the leftover cent", row 1](Patterns.Money.md#/functions/Allocate/verify/2/row/1), `Patterns.Money.AllocateEvenly` ["three-way split distributes the extra cent first", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/2), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 4](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/4)
- `> -> >=` (occurrence 1) caught by `Patterns.Money.Allocate` ["even three-way split gives the extra cent to the first part", row 1](Patterns.Money.md#/functions/Allocate/verify/1/row/1), `Patterns.Money.Allocate` ["largest remainder wins the leftover cent", row 1](Patterns.Money.md#/functions/Allocate/verify/2/row/1), `Patterns.Money.AllocateEvenly` ["three-way split distributes the extra cent first", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/2), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 4](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/4)
- `&& -> ||` (occurrence 1) caught by `Patterns.Money.Allocate` ["even three-way split gives the extra cent to the first part", row 1](Patterns.Money.md#/functions/Allocate/verify/1/row/1), `Patterns.Money.Allocate` ["largest remainder wins the leftover cent", row 1](Patterns.Money.md#/functions/Allocate/verify/2/row/1), `Patterns.Money.AllocateEvenly` ["three-way split distributes the extra cent first", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/2), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 4](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/4)
- `== -> !=` (occurrence 3) caught by `Patterns.Money.Allocate` ["even three-way split gives the extra cent to the first part", row 1](Patterns.Money.md#/functions/Allocate/verify/1/row/1), `Patterns.Money.Allocate` ["largest remainder wins the leftover cent", row 1](Patterns.Money.md#/functions/Allocate/verify/2/row/1), `Patterns.Money.AllocateEvenly` ["three-way split distributes the extra cent first", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/2), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 4](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/4)
- `< -> <=` (occurrence 1) caught by `Patterns.Money.Allocate` ["even three-way split gives the extra cent to the first part", row 1](Patterns.Money.md#/functions/Allocate/verify/1/row/1), `Patterns.Money.Allocate` ["largest remainder wins the leftover cent", row 1](Patterns.Money.md#/functions/Allocate/verify/2/row/1), `Patterns.Money.AllocateEvenly` ["three-way split distributes the extra cent first", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/2), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 4](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/4)
- `< -> <=` (occurrence 2) caught by `Patterns.Money.Allocate` ["even three-way split gives the extra cent to the first part", row 1](Patterns.Money.md#/functions/Allocate/verify/1/row/1), `Patterns.Money.Allocate` ["largest remainder wins the leftover cent", row 1](Patterns.Money.md#/functions/Allocate/verify/2/row/1), `Patterns.Money.Allocate` ["negative totals allocate symmetrically", row 1](Patterns.Money.md#/functions/Allocate/verify/3/row/1), `Patterns.Money.Allocate` ["off-grid total rejects", row 4](Patterns.Money.md#/functions/Allocate/verify/6/row/4), `Patterns.Money.Allocate` ["zero-weight parts get nothing", row 1](Patterns.Money.md#/functions/Allocate/verify/4/row/1), `Patterns.Money.AllocateEvenly` ["a split stops at a hundred parts", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/3/row/1), `Patterns.Money.AllocateEvenly` ["three-way split distributes the extra cent first", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/2), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 3](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/3), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 4](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/4), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 5](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/5), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 6](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/6)
- `+ -> -` (occurrence 3) caught by `Patterns.Money.Allocate` ["even three-way split gives the extra cent to the first part", row 1](Patterns.Money.md#/functions/Allocate/verify/1/row/1), `Patterns.Money.Allocate` ["largest remainder wins the leftover cent", row 1](Patterns.Money.md#/functions/Allocate/verify/2/row/1), `Patterns.Money.AllocateEvenly` ["three-way split distributes the extra cent first", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/2), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 4](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/4)

<a id="/declarations/function/416c6c6f636174654576656e6c79"></a>

### `pure AllocateEvenly`(total: [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565), parts: `Integer`): List\<[MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565)\>

Even N-way split: allocation with equal weights.

DECISION (part limit): each part compares its remainder with every other
part, so the work grows with the square of `parts`. Raise the limit only
if your domain splits an amount more than a hundred ways.

**Rejects:** [AllocationError](Patterns.Money.md#/declarations/error/416c6c6f636174696f6e4572726f72)

**Preconditions:**

- `parts > 0` rejects `AllocationError.InvalidWeights("no parts")`
- `parts <= 100` rejects `AllocationError.InvalidWeights("too many parts")`

**Rule:** `Allocate(total, List.Repeat(1.0, parts))`

**Calls:** [Patterns.Money.Allocate](Patterns.Money.md#/declarations/function/416c6c6f63617465)

**Verified behaviors:**

- **three-way split distributes the extra cent first** _[verified]_ — listed examples checked
  - <a id="/functions/AllocateEvenly/verify/1/row/1"></a>`(MoneyValue.TenUsd, 3)` == [MoneyValue { Amount: 3.34, Currency: "USD" }, MoneyValue { Amount: 3.33, Currency: "USD" }, MoneyValue { Amount: 3.33, Currency: "USD" }] _[verified]_ — returned a value
- **zero parts reject** _[verified]_ — listed examples checked
  - <a id="/functions/AllocateEvenly/verify/2/row/1"></a>`(MoneyValue.TenUsd, 0)` rejects AllocationError.InvalidWeights("no parts") _[verified]_ — rejected
    - checks `rejection` (member), `rejection.Reason`
- **a split stops at a hundred parts** _[verified]_ — listed examples checked
  - <a id="/functions/AllocateEvenly/verify/3/row/1"></a>`(MoneyValue { Amount: 1.00, Currency: "USD" }, 100)` == List.Repeat(MoneyValue { Amount: 0.01, Currency: "USD" }, 100) — inferred: `List.Repeat(MoneyValue { Amount: 0.01, Currency: "USD" }, 100): List<MoneyValue>` _[verified]_ — returned a value
  - <a id="/functions/AllocateEvenly/verify/3/row/2"></a>`(MoneyValue.TenUsd, 101)` rejects AllocationError.InvalidWeights("too many parts") _[verified]_ — rejected
    - checks `rejection` (member), `rejection.Reason`
- **off-grid total rejects** _[verified]_ — listed examples checked
  - <a id="/functions/AllocateEvenly/verify/4/row/1"></a>`(MoneyValue { Amount: 1.0 / 3.0, Currency: "USD" }, 1)` rejects AllocationError.OffGridTotal _[verified]_ — rejected

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/416c6c6f636174654576656e6c79/questions/68A6E6E405A7D22E44D084C0C7EDF3B2CBBBFFB6735C0A717F99E1EF8172CD03"></a>**Should AllocateEvenly return a value when parts is -1?**
  `AllocateEvenly(MoneyValue.TenUsd, -1)` rejected with `AllocationError.InvalidWeights`. Based on ["three-way split distributes the extra cent first", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/1/row/1).
- <a id="/declarations/function/416c6c6f636174654576656e6c79/questions/D4442BF819049EBF36248AB6C8C1D085C59F15876752FAE862F0301A644BC579"></a>**What should AllocateEvenly do when parts is 0?**
  `AllocateEvenly(MoneyValue { Amount: 1.0 / 3.0, Currency: "USD" }, 0)` rejected with `AllocationError.InvalidWeights`. Based on ["off-grid total rejects", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/4/row/1).
- <a id="/declarations/function/416c6c6f636174654576656e6c79/questions/315288CD9F67D662F04C260E17803B8BFE3C391C1DD98CDDA89D1454308E3774"></a>**Should AllocateEvenly return a value when parts is -1?**
  `AllocateEvenly(MoneyValue { Amount: 1.0 / 3.0, Currency: "USD" }, -1)` rejected with `AllocationError.InvalidWeights`. Based on ["off-grid total rejects", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/4/row/1).

**Evidence:** 4 outcomes · 4 by rows · CC 3

**Mutation:** 4 changes · 4 caught by examples

- `parts > 0 -> true` (occurrence 1) caught by `Patterns.Money.AllocateEvenly` ["zero parts reject", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/2/row/1)
- `> -> >=` (occurrence 1) caught by `Patterns.Money.AllocateEvenly` ["zero parts reject", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/2/row/1)
- `parts <= 100 -> true` (occurrence 1) caught by `Patterns.Money.AllocateEvenly` ["a split stops at a hundred parts", row 2](Patterns.Money.md#/functions/AllocateEvenly/verify/3/row/2)
- `<= -> <` (occurrence 1) caught by `Patterns.Money.AllocateEvenly` ["a split stops at a hundred parts", row 1](Patterns.Money.md#/functions/AllocateEvenly/verify/3/row/1)

<a id="/declarations/function/416c6c6f636174696f6e4472696674"></a>

### `pure AllocationDrift`(total: [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565), weights: `List<Decimal>`): `Rational`

Conservation witness: whatever the weights, the allocated parts sum
back to the whole — allocation neither creates nor destroys money.
Kept in the template so the property survives every local edit.

**Rejects:** [AllocationError](Patterns.Money.md#/declarations/error/416c6c6f636174696f6e4572726f72)

**Preconditions:**

- `weights.all(x => x >= 0.0)` rejects `AllocationError.InvalidWeights("negative weight")`

**Rule:**

<details><summary>Source</summary>

```trulic
{
    let parts: List<MoneyValue> = Allocate(total, weights)
    let allocated = parts.fold(0.00, (acc, m) => acc + m.Amount)
    return allocated - total.Amount
}
```

</details>

**Calls:** [Patterns.Money.Allocate](Patterns.Money.md#/declarations/function/416c6c6f63617465)

**Verified behaviors:**

- **parts always sum to the whole** _[verified]_ — listed examples checked
  - <a id="/functions/AllocationDrift/verify/1/row/1"></a>`(MoneyValue.TenUsd, [1.0, 1.0, 1.0])` == 0.00 _[verified]_ — returned a value
  - <a id="/functions/AllocationDrift/verify/1/row/2"></a>`(MoneyValue.TenUsd, [1.0, 1.0, 7.0])` == 0.00 _[verified]_ — returned a value
  - <a id="/functions/AllocationDrift/verify/1/row/3"></a>`(MoneyValue.TenUsd, [0.1, 0.2, 0.7])` == 0.00 _[verified]_ — returned a value
  - <a id="/functions/AllocationDrift/verify/1/row/4"></a>`(MoneyValue.UsdRefund, [1.0, 1.0, 1.0])` == 0.00 _[verified]_ — returned a value
  - <a id="/functions/AllocationDrift/verify/1/row/5"></a>`(MoneyValue.TenUsd, [99.0, 1.0])` == 0.00 _[verified]_ — returned a value
  - <a id="/functions/AllocationDrift/verify/1/row/6"></a>`(MoneyValue.TenUsd, [0.0, 1.0])` == 0.00 _[verified]_ — returned a value
- **unusable weights reject** _[verified]_ — listed examples checked
  - `(MoneyValue.TenUsd, [-1.0])` rejects AllocationError.InvalidWeights("negative weight") _[verified]_ — rejected
    - checks `rejection` (member), `rejection.Reason`
- **off-grid total rejects** _[verified]_ — listed examples checked
  - <a id="/functions/AllocationDrift/verify/3/row/1"></a>`(MoneyValue { Amount: 1.0 / 3.0, Currency: "USD" }, [1.0])` rejects AllocationError.OffGridTotal _[verified]_ — rejected
  - <a id="/functions/AllocationDrift/verify/3/row/2"></a>`(MoneyValue { Amount: 1.0 / 3.0, Currency: "USD" }, [-1.0])` rejects AllocationError.InvalidWeights("negative weight") _[verified]_ — rejected
    - checks `rejection` (member), `rejection.Reason`

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 4 changes · 4 caught by examples

- `weights.all(x => x >= 0.0) -> true` (occurrence 1) caught by `Patterns.Money.AllocationDrift` ["off-grid total rejects", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/3/row/2)
- `>= -> >` (occurrence 1) caught by `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 6](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/6)
- `+ -> -` (occurrence 1) caught by `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/2), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 3](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/3), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 4](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/4), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 5](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/5), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 6](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/6)
- `- -> +` (occurrence 1) caught by `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 1](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/1), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 2](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/2), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 3](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/3), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 4](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/4), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 5](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/5), `Patterns.Money.AllocationDrift` ["parts always sum to the whole", row 6](Patterns.Money.md#/functions/AllocationDrift/verify/1/row/6)

## Errors

<a id="/declarations/error/4d6f6e65794572726f72"></a>

### `MoneyError`

- **`CurrencyMismatch`(Expected: `String`, Actual: `String`)**

<a id="/declarations/error/416c6c6f636174696f6e4572726f72"></a>

### `AllocationError`

- **`OffGridTotal`**
- **`InvalidWeights`(Reason: `String`)**

## Shapes

<a id="/declarations/shape/4d6f6e657956616c7565"></a>

### `MoneyValue`

| Field | Type |
|-------|------|
| `Amount` | `Rational` |
| `Currency` | `String` |

**Example `TenUsd`**

```trulic
Amount: 10.00
Currency: "USD"
```

**Example `FiveEur`**

```trulic
Amount: 5.00
Currency: "EUR"
```

**Example `UsdRefund`**

```trulic
Amount: -2.50
Currency: "USD"
```

<a id="/declarations/shape/416c6c6f636174696f6e5368617265"></a>

### `AllocationShare`

| Field | Type |
|-------|------|
| `Index` | `Integer` |
| `Weight` | `Decimal` |
| `BaseMinor` | `Rational` |

## Verification work

- `Patterns.Money.Add` arguments · routine check · reached the input budget. Distinct inputs 125 of 125, checked 125, excluded 0, lost 0. Evaluator calls 125. Evaluator only. Sources Example 2, Boundary 23, Draw 102. Independent draws 12. Generator 5, seed 42.
- `Patterns.Money.Subtract` arguments · routine check · reached the input budget. Distinct inputs 125 of 125, checked 125, excluded 0, lost 0. Evaluator calls 125. Evaluator only. Sources Example 2, Boundary 23, Draw 103. Independent draws 12. Generator 5, seed 42.
- `Patterns.Money.Multiply` arguments · routine check · reached the input budget. Distinct inputs 125 of 125, checked 125, excluded 0, lost 0. Evaluator calls 125. Evaluator only. Sources Example 1, Boundary 22, Draw 103. Independent draws 12. Generator 5, seed 42.
- `Patterns.Money.LessThan` arguments · routine check · reached the input budget. Distinct inputs 125 of 125, checked 125, excluded 0, lost 0. Evaluator calls 125. Evaluator only. Sources Example 3, Boundary 23, Draw 102. Independent draws 12. Generator 5, seed 42.
- `Patterns.Money.GreaterThan` arguments · routine check · reached the input budget. Distinct inputs 125 of 125, checked 125, excluded 0, lost 0. Evaluator calls 125. Evaluator only. Sources Example 3, Boundary 23, Draw 101. Independent draws 12. Generator 5, seed 42.
- `Patterns.Money.Allocate` arguments · routine check · reached the input budget. Distinct inputs 125 of 125, checked 125, excluded 0, lost 0. Evaluator calls 125. Evaluator only. Sources Example 10, Trace 8, Boundary 99, Draw 12. Independent draws 12. Generator 5, seed 42.
- `Patterns.Money.AllocateEvenly` arguments · routine check · reached the input budget. Distinct inputs 125 of 125, checked 125, excluded 0, lost 0. Evaluator calls 125. Evaluator only. Sources Example 5, Boundary 46, Draw 75. Independent draws 12. Generator 5, seed 42.
- `Patterns.Money.AllocationDrift` arguments · routine check · reached the input budget. Distinct inputs 125 of 125, checked 125, excluded 0, lost 0. Evaluator calls 125. Evaluator only. Sources Example 9, Boundary 105, Draw 12. Independent draws 12. Generator 5, seed 42.
- Exploration · questions 8, failures 0, unresolved 8.
- Inputs from the budget 1000. Evaluator calls 1000, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 22 outcomes · 22 by rows · CC 19

**Mutation:** 57 changes · 47 caught by examples · 8 rejected by the compiler · 2 proved equivalent

## Trust

No trust entries.

