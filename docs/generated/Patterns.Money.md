# Module: Patterns.Money

_Project: `patterns`_

## Rationale

> Currency-safe monetary arithmetic: every operation either matches
> currencies or rejects, and allocation never creates or destroys a
> minor unit. This module is a copy-ready template (ADR-0015): copy it
> into your domain, rename the module, and adjust the decision points
> marked DECISION below. The verification travels with the source, so
> your own build discharges it from the moment of copy.

**Claims:** verified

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
  - `(a: MoneyValue.TenUsd, b: MoneyValue.TenUsd)` is { Amount: 20.00, Currency: "USD" } _[verified]_ — returned a value
- **different currency rejects** _[verified]_ — listed examples checked
  - `(a: MoneyValue.TenUsd, b: MoneyValue.FiveEur)` rejects MoneyError.CurrencyMismatch { Expected: "USD", Actual: "EUR" } _[verified]_ — rejected

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 4 variants · 3 by rows · 1 equivalent (Z3)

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
  - `(a: MoneyValue.UsdRefund, b: MoneyValue.TenUsd)` is { Amount: -12.50, Currency: "USD" } _[verified]_ — returned a value
- **different currency rejects** _[verified]_ — listed examples checked
  - `(a: MoneyValue.TenUsd, b: MoneyValue.FiveEur)` rejects MoneyError.CurrencyMismatch { Expected: "USD", Actual: "EUR" } _[verified]_ — rejected

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 4 variants · 4 by rows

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

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by analysis

<a id="/declarations/function/4c6573735468616e"></a>

### `pure LessThan`(a: [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565), b: [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565)): `Boolean`

**Rejects:** [MoneyError](Patterns.Money.md#/declarations/error/4d6f6e65794572726f72)

**Preconditions:**

- `a.Currency == b.Currency` rejects `MoneyError.CurrencyMismatch { Expected: a.Currency, Actual: b.Currency }`

**Rule:** `a.Amount < b.Amount`

**Verified behaviors:**

- **orders by amount** _[verified]_ — listed examples checked
  - `(a: MoneyValue.UsdRefund, b: MoneyValue.TenUsd)` == true _[verified]_ — returned a value
  - `(a: MoneyValue { Amount: 0.0, Currency: "A" }, b: MoneyValue { Amount: 0.0, Currency: "A" })` == false _[verified]_ — returned a value
- **different currency rejects** _[verified]_ — listed examples checked
  - `(a: MoneyValue.TenUsd, b: MoneyValue.FiveEur)` rejects MoneyError.CurrencyMismatch { Expected: "USD", Actual: "EUR" } _[verified]_ — rejected

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 4 variants · 4 by rows

<a id="/declarations/function/477265617465725468616e"></a>

### `pure GreaterThan`(a: [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565), b: [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565)): `Boolean`

**Rejects:** [MoneyError](Patterns.Money.md#/declarations/error/4d6f6e65794572726f72)

**Preconditions:**

- `a.Currency == b.Currency` rejects `MoneyError.CurrencyMismatch { Expected: a.Currency, Actual: b.Currency }`

**Rule:** `a.Amount > b.Amount`

**Verified behaviors:**

- **orders by amount** _[verified]_ — listed examples checked
  - `(a: MoneyValue.TenUsd, b: MoneyValue.UsdRefund)` == true _[verified]_ — returned a value
  - `(a: MoneyValue { Amount: 0.0, Currency: "A" }, b: MoneyValue { Amount: 0.0, Currency: "A" })` == false _[verified]_ — returned a value
- **different currency rejects** _[verified]_ — listed examples checked
  - `(a: MoneyValue.TenUsd, b: MoneyValue.FiveEur)` rejects MoneyError.CurrencyMismatch { Expected: "USD", Actual: "EUR" } _[verified]_ — rejected

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 4 variants · 4 by rows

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
- `weights.forall(x => x >= 0.0)` rejects `AllocationError.InvalidWeights("negative weight")`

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
    // `List.Repeat(_, 0)` seeds the fold with a typed empty list.
    let shares = weights.fold(List.Repeat(AllocationShare {
        Index: 0
        Weight: 0.0
        BaseMinor: 0.0
    }, 0), (acc, x) => acc.add(AllocationShare {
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
  - `(MoneyValue.TenUsd, [1.0, 1.0, 1.0])` == [MoneyValue { Amount: 3.34, Currency: "USD" }, MoneyValue { Amount: 3.33, Currency: "USD" }, MoneyValue { Amount: 3.33, Currency: "USD" }] _[verified]_ — returned a value
- **largest remainder wins the leftover cent** _[verified]_ — listed examples checked
  - `(MoneyValue.TenUsd, [1.0, 1.0, 7.0])` == [MoneyValue { Amount: 1.11, Currency: "USD" }, MoneyValue { Amount: 1.11, Currency: "USD" }, MoneyValue { Amount: 7.78, Currency: "USD" }] _[verified]_ — returned a value
- **negative totals allocate symmetrically** _[verified]_ — listed examples checked
  - `(MoneyValue.UsdRefund, [1.0, 1.0])` == [MoneyValue { Amount: -1.25, Currency: "USD" }, MoneyValue { Amount: -1.25, Currency: "USD" }] _[verified]_ — returned a value
- **zero-weight parts get nothing** _[verified]_ — listed examples checked
  - `(MoneyValue.TenUsd, [1.0, 0.0])` == [MoneyValue { Amount: 10.00, Currency: "USD" }, MoneyValue { Amount: 0.00, Currency: "USD" }] _[verified]_ — returned a value
- **unusable weights reject** _[verified]_ — listed examples checked
  - `(MoneyValue.TenUsd, [-1.0, 2.0])` rejects AllocationError.InvalidWeights("negative weight") _[verified]_ — rejected
  - `(MoneyValue.TenUsd, [0.0, 0.0])` rejects AllocationError.InvalidWeights("weights sum to zero") _[verified]_ — rejected
- **off-grid total rejects** _[verified]_ — listed examples checked
  - `(MoneyValue { Amount: 1.0 / 3.0, Currency: "USD" }, [1.0])` rejects AllocationError.OffGridTotal _[verified]_ — rejected
  - `(MoneyValue { Amount: 0.015, Currency: "USD" }, [1.0])` rejects AllocationError.OffGridTotal _[verified]_ — rejected
  - `(MoneyValue { Amount: 0.01, Currency: "USD" }, [1.0])` == [MoneyValue { Amount: 0.01, Currency: "USD" }] _[verified]_ — returned a value

**Evidence:** 8 outcomes · 8 by rows · CC 5

**Mutation:** 31 variants · 23 by rows · 7 by analysis · 1 equivalent (Z3)

<a id="/declarations/function/416c6c6f636174654576656e6c79"></a>

### `pure AllocateEvenly`(total: [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565), parts: `Integer`): List\<[MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565)\>

Even N-way split: allocation with equal weights.

**Rejects:** [AllocationError](Patterns.Money.md#/declarations/error/416c6c6f636174696f6e4572726f72)

**Preconditions:**

- `parts > 0` rejects `AllocationError.InvalidWeights("no parts")`

**Rule:** `Allocate(total, List.Repeat(1.0, parts))`

**Calls:** [Patterns.Money.Allocate](Patterns.Money.md#/declarations/function/416c6c6f63617465)

**Verified behaviors:**

- **three-way split distributes the extra cent first** _[verified]_ — listed examples checked
  - `(MoneyValue.TenUsd, 3)` == [MoneyValue { Amount: 3.34, Currency: "USD" }, MoneyValue { Amount: 3.33, Currency: "USD" }, MoneyValue { Amount: 3.33, Currency: "USD" }] _[verified]_ — returned a value
- **zero parts reject** _[verified]_ — listed examples checked
  - `(MoneyValue.TenUsd, 0)` rejects AllocationError.InvalidWeights("no parts") _[verified]_ — rejected
- **off-grid total rejects** _[verified]_ — listed examples checked
  - `(MoneyValue { Amount: 1.0 / 3.0, Currency: "USD" }, 1)` rejects AllocationError.OffGridTotal _[verified]_ — rejected

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 variants · 2 by rows

<a id="/declarations/function/416c6c6f636174696f6e4472696674"></a>

### `pure AllocationDrift`(total: [MoneyValue](Patterns.Money.md#/declarations/shape/4d6f6e657956616c7565), weights: `List<Decimal>`): `Rational`

Conservation witness: whatever the weights, the allocated parts sum
back to the whole — allocation neither creates nor destroys money.
Kept in the template so the property survives every local edit.

**Rejects:** [AllocationError](Patterns.Money.md#/declarations/error/416c6c6f636174696f6e4572726f72)

**Preconditions:**

- `weights.forall(x => x >= 0.0)` rejects `AllocationError.InvalidWeights("negative weight")`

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
  - `(MoneyValue.TenUsd, [1.0, 1.0, 1.0])` == 0.00 _[verified]_ — returned a value
  - `(MoneyValue.TenUsd, [1.0, 1.0, 7.0])` == 0.00 _[verified]_ — returned a value
  - `(MoneyValue.TenUsd, [0.1, 0.2, 0.7])` == 0.00 _[verified]_ — returned a value
  - `(MoneyValue.UsdRefund, [1.0, 1.0, 1.0])` == 0.00 _[verified]_ — returned a value
  - `(MoneyValue.TenUsd, [99.0, 1.0])` == 0.00 _[verified]_ — returned a value
  - `(MoneyValue.TenUsd, [0.0, 1.0])` == 0.00 _[verified]_ — returned a value
- **unusable weights reject** _[verified]_ — listed examples checked
  - `(MoneyValue.TenUsd, [-1.0])` rejects AllocationError.InvalidWeights("negative weight") _[verified]_ — rejected
- **off-grid total rejects** _[verified]_ — listed examples checked
  - `(MoneyValue { Amount: 1.0 / 3.0, Currency: "USD" }, [1.0])` rejects AllocationError.OffGridTotal _[verified]_ — rejected
  - `(MoneyValue { Amount: 1.0 / 3.0, Currency: "USD" }, [-1.0])` rejects AllocationError.InvalidWeights("negative weight") _[verified]_ — rejected

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 4 variants · 4 by rows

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

## Module evidence

**Evidence:** 20 outcomes · 20 by rows · CC 18

**Mutation:** 54 variants · 44 by rows · 8 by analysis · 2 equivalent (Z3)

## Trust

No trust entries.

