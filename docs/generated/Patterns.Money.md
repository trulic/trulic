# Module: Patterns.Money

## Rationale

> Currency-safe monetary arithmetic: every operation either matches
> currencies or rejects, and allocation never creates or destroys a
> minor unit. This module is a copy-ready template (ADR-0015): copy it
> into your domain, rename the module, and adjust the decision points
> marked DECISION below. The verification travels with the source, so
> your own build discharges it from the moment of copy.

**Claims:** verified

## Functions

### `pure Add(a: MoneyValue, b: MoneyValue): MoneyValue`

**Rejects:** `MoneyError`

**Preconditions:**

- `a.Currency == b.Currency` rejects `MoneyError.CurrencyMismatch { Expected: a.Currency, Actual: b.Currency }`

**Rule:**

```trulic
MoneyValue {
    Amount: a.Amount + b.Amount,
    Currency: a.Currency,
}
```

**Verified behaviors:**

- **same currency adds** _[verified]_
  - `(a: MoneyValue.TenUsd, b: MoneyValue.TenUsd)` is { Amount: 20.00, Currency: "USD" }
- **different currency rejects** _[verified]_
  - `(a: MoneyValue.TenUsd, b: MoneyValue.FiveEur)` rejects MoneyError.CurrencyMismatch { Expected: "USD", Actual: "EUR" }

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 4 variants · 3 by rows · 1 equivalent (Z3)

### `pure Subtract(a: MoneyValue, b: MoneyValue): MoneyValue`

**Rejects:** `MoneyError`

**Preconditions:**

- `a.Currency == b.Currency` rejects `MoneyError.CurrencyMismatch { Expected: a.Currency, Actual: b.Currency }`

**Rule:**

```trulic
MoneyValue {
    Amount: a.Amount - b.Amount,
    Currency: a.Currency,
}
```

**Verified behaviors:**

- **subtraction may go negative (signed amounts)** _[verified]_
  - `(a: MoneyValue.UsdRefund, b: MoneyValue.TenUsd)` is { Amount: -12.50, Currency: "USD" }
- **different currency rejects** _[verified]_
  - `(a: MoneyValue.TenUsd, b: MoneyValue.FiveEur)` rejects MoneyError.CurrencyMismatch { Expected: "USD", Actual: "EUR" }

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 4 variants · 4 by rows

### `pure Multiply(money: MoneyValue, factor: Decimal): MoneyValue`

**Rule:**

```trulic
MoneyValue {
    Amount: money.Amount * factor,
    Currency: money.Currency,
}
```

**Verified behaviors:**

- **scaling by a negative factor flips the sign** _[verified]_
  - `(MoneyValue.TenUsd, -2.0)` is { Amount: -20.00, Currency: "USD" }

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by analysis

### `pure LessThan(a: MoneyValue, b: MoneyValue): Boolean`

**Rejects:** `MoneyError`

**Preconditions:**

- `a.Currency == b.Currency` rejects `MoneyError.CurrencyMismatch { Expected: a.Currency, Actual: b.Currency }`

**Rule:** `a.Amount < b.Amount`

**Verified behaviors:**

- **orders by amount** _[verified]_
  - `(a: MoneyValue.UsdRefund, b: MoneyValue.TenUsd)` == true
  - `(a: MoneyValue { Amount: 0.0, Currency: "A" }, b: MoneyValue { Amount: 0.0, Currency: "A" })` == false
- **different currency rejects** _[verified]_
  - `(a: MoneyValue.TenUsd, b: MoneyValue.FiveEur)` rejects MoneyError.CurrencyMismatch { Expected: "USD", Actual: "EUR" }

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 4 variants · 4 by rows

### `pure GreaterThan(a: MoneyValue, b: MoneyValue): Boolean`

**Rejects:** `MoneyError`

**Preconditions:**

- `a.Currency == b.Currency` rejects `MoneyError.CurrencyMismatch { Expected: a.Currency, Actual: b.Currency }`

**Rule:** `a.Amount > b.Amount`

**Verified behaviors:**

- **orders by amount** _[verified]_
  - `(a: MoneyValue.TenUsd, b: MoneyValue.UsdRefund)` == true
  - `(a: MoneyValue { Amount: 0.0, Currency: "A" }, b: MoneyValue { Amount: 0.0, Currency: "A" })` == false
- **different currency rejects** _[verified]_
  - `(a: MoneyValue.TenUsd, b: MoneyValue.FiveEur)` rejects MoneyError.CurrencyMismatch { Expected: "USD", Actual: "EUR" }

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 4 variants · 4 by rows

### `pure Allocate(total: MoneyValue, weights: List<Decimal>): List<MoneyValue>`

Splits `total` across `weights` proportionally without losing or
inventing a minor unit. There is deliberately no scalar `Divide`:
allocation makes the settlement grid and remainder policy explicit.

DECISION (remainder rule): largest remainder — every part first gets
its share rounded down to the minor unit, then the leftover minor
units go one each to the parts with the largest remainders; ties
break toward the earliest part, so the result is deterministic.
DECISION (minor unit): cents — `unitsPerMajor` 100.0 and `minorUnit`
0.01 must agree; adjust both for currencies like JPY (1) or BHD (1000).

**Rejects:** `AllocationError`

**Preconditions:**

- `total.Amount == total.Amount rounded Floor by 0.01` rejects `AllocationError.OffGridTotal`
- `weights.forall(x => x >= 0.0)` rejects `AllocationError.InvalidWeights("negative weight")`

**Rule:**

<details><summary>Source</summary>

```trulic
{
    let weightSum = weights.fold(0.0, acc => x => acc + x);
    if (weightSum == 0.0) {
        reject AllocationError.InvalidWeights("weights sum to zero");
    }
    let unitsPerMajor = 100.0;
    let minorUnit = 0.01;
    let totalMinor = total.Amount * unitsPerMajor;
    let shares = weights.fold(List.Repeat(AllocationShare {
        Index: 0,
        Weight: 0.0,
        BaseMinor: 0.0,
    }, 0), acc => x => acc.add(AllocationShare {
        Index: acc.Length,
        Weight: x,
        BaseMinor: totalMinor * x / weightSum rounded Floor to 0,
    }));
    let baseSum = shares.fold(0.0, acc => s => acc + s.BaseMinor);
    let leftover = totalMinor - baseSum;
    return shares.map(s => MoneyValue {
        Amount: (s.BaseMinor + (if (shares.fold(0.0, outranked => o => outranked + (if (totalMinor * o.Weight - o.BaseMinor * weightSum > totalMinor * s.Weight - s.BaseMinor * weightSum || totalMinor * o.Weight - o.BaseMinor * weightSum == totalMinor * s.Weight - s.BaseMinor * weightSum && o.Index < s.Index) { 1.0 } else { 0.0 })) < leftover) { 1.0 } else { 0.0 })) * minorUnit,
        Currency: total.Currency,
    });
}
```

</details>

**Verified behaviors:**

- **even three-way split gives the extra cent to the first part** _[verified]_
  - `(MoneyValue.TenUsd, [1.0, 1.0, 1.0])` == [MoneyValue { Amount: 3.34, Currency: "USD" }, MoneyValue { Amount: 3.33, Currency: "USD" }, MoneyValue { Amount: 3.33, Currency: "USD" }]
- **largest remainder wins the leftover cent** _[verified]_
  - `(MoneyValue.TenUsd, [1.0, 1.0, 7.0])` == [MoneyValue { Amount: 1.11, Currency: "USD" }, MoneyValue { Amount: 1.11, Currency: "USD" }, MoneyValue { Amount: 7.78, Currency: "USD" }]
- **negative totals allocate symmetrically** _[verified]_
  - `(MoneyValue.UsdRefund, [1.0, 1.0])` == [MoneyValue { Amount: -1.25, Currency: "USD" }, MoneyValue { Amount: -1.25, Currency: "USD" }]
- **zero-weight parts get nothing** _[verified]_
  - `(MoneyValue.TenUsd, [1.0, 0.0])` == [MoneyValue { Amount: 10.00, Currency: "USD" }, MoneyValue { Amount: 0.00, Currency: "USD" }]
- **unusable weights reject** _[verified]_
  - `(MoneyValue.TenUsd, [-1.0, 2.0])` rejects AllocationError.InvalidWeights("negative weight")
  - `(MoneyValue.TenUsd, [0.0, 0.0])` rejects AllocationError.InvalidWeights("weights sum to zero")
- **off-grid total rejects** _[verified]_
  - `(MoneyValue { Amount: 1.0 / 3.0, Currency: "USD" }, [1.0])` rejects AllocationError.OffGridTotal
  - `(MoneyValue { Amount: 0.015, Currency: "USD" }, [1.0])` rejects AllocationError.OffGridTotal
  - `(MoneyValue { Amount: 0.01, Currency: "USD" }, [1.0])` == [MoneyValue { Amount: 0.01, Currency: "USD" }]

**Evidence:** 16 outcomes · 16 by rows · CC 8

**Mutation:** 38 variants · 28 by rows · 9 by analysis · 1 equivalent (Z3)

### `pure AllocateEvenly(total: MoneyValue, parts: Integer): List<MoneyValue>`

Even N-way split: allocation with equal weights.

**Rejects:** `AllocationError`

**Preconditions:**

- `parts > 0` rejects `AllocationError.InvalidWeights("no parts")`

**Rule:** `Allocate(total, List.Repeat(1.0, parts))`

**Verified behaviors:**

- **three-way split distributes the extra cent first** _[verified]_
  - `(MoneyValue.TenUsd, 3)` == [MoneyValue { Amount: 3.34, Currency: "USD" }, MoneyValue { Amount: 3.33, Currency: "USD" }, MoneyValue { Amount: 3.33, Currency: "USD" }]
- **zero parts reject** _[verified]_
  - `(MoneyValue.TenUsd, 0)` rejects AllocationError.InvalidWeights("no parts")
- **off-grid total rejects** _[verified]_
  - `(MoneyValue { Amount: 1.0 / 3.0, Currency: "USD" }, 1)` rejects AllocationError.OffGridTotal

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 variants · 2 by rows

### `pure AllocationDrift(total: MoneyValue, weights: List<Decimal>): Rational`

Conservation witness: whatever the weights, the allocated parts sum
back to the whole — allocation neither creates nor destroys money.
Kept in the template so the property survives every local edit.

**Rejects:** `AllocationError`

**Preconditions:**

- `weights.forall(x => x >= 0.0)` rejects `AllocationError.InvalidWeights("negative weight")`

**Rule:**

<details><summary>Source</summary>

```trulic
{
    let parts: List<MoneyValue> = Allocate(total, weights);
    let allocated = parts.fold(0.00, acc => m => acc + m.Amount);
    return allocated - total.Amount;
}
```

</details>

**Verified behaviors:**

- **parts always sum to the whole** _[verified]_
  - `(MoneyValue.TenUsd, [1.0, 1.0, 1.0])` == 0.00
  - `(MoneyValue.TenUsd, [1.0, 1.0, 7.0])` == 0.00
  - `(MoneyValue.TenUsd, [0.1, 0.2, 0.7])` == 0.00
  - `(MoneyValue.UsdRefund, [1.0, 1.0, 1.0])` == 0.00
  - `(MoneyValue.TenUsd, [99.0, 1.0])` == 0.00
  - `(MoneyValue.TenUsd, [0.0, 1.0])` == 0.00
- **unusable weights reject** _[verified]_
  - `(MoneyValue.TenUsd, [-1.0])` rejects AllocationError.InvalidWeights("negative weight")
- **off-grid total rejects** _[verified]_
  - `(MoneyValue { Amount: 1.0 / 3.0, Currency: "USD" }, [1.0])` rejects AllocationError.OffGridTotal
  - `(MoneyValue { Amount: 1.0 / 3.0, Currency: "USD" }, [-1.0])` rejects AllocationError.InvalidWeights("negative weight")

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 4 variants · 4 by rows

## Errors

### `MoneyError`

- **`CurrencyMismatch`(Expected: String, Actual: String)**

### `AllocationError`

- **`OffGridTotal`**
- **`InvalidWeights`(Reason: String)**

## Shapes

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

### `AllocationShare`

| Field | Type |
|-------|------|
| `Index` | `Integer` |
| `Weight` | `Decimal` |
| `BaseMinor` | `Rational` |

## Module evidence

**Evidence:** 28 outcomes · 28 by rows · CC 21

**Mutation:** 61 variants · 49 by rows · 10 by analysis · 2 equivalent (Z3)

## Trust

No trust entries.

