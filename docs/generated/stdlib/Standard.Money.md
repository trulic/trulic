# Module: Standard.Money

## Rationale

> Currency-safe monetary operations prevent accidental cross-currency
> arithmetic. All operations enforce currency matching at the domain level.

## Errors

### `MoneyError`

- **`CurrencyMismatch`(Expected: String, Actual: String)**
- **`NegativeAmount`(Amount: Decimal)**

## Shapes

### `MoneyValue`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Amount` | `Decimal` | — | — |
| `Currency` | `String` | — | — |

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

## Functions

### `pure Add(a: MoneyValue, b: MoneyValue): MoneyValue`

**Rejects:** `MoneyError`

**Preconditions:**

- `a.Currency == b.Currency` rejects `MoneyError.CurrencyMismatch(a.Currency, b.Currency)`

**Verified behaviors:**

- **Same currency adds** _[verified]_
  - `(MoneyValue.TenUsd, MoneyValue.TenUsd)` is { Amount: 20.00, Currency: "USD" }
- **Different currency rejects** _[verified]_
  - `(MoneyValue.TenUsd, MoneyValue.FiveEur)` rejects MoneyError.CurrencyMismatch("USD", "EUR")

### `pure Subtract(a: MoneyValue, b: MoneyValue): MoneyValue`

**Rejects:** `MoneyError`

**Preconditions:**

- `a.Currency == b.Currency` rejects `MoneyError.CurrencyMismatch(a.Currency, b.Currency)`

**Verified behaviors:**

- **Same currency subtracts** _[verified]_
  - `(MoneyValue.TenUsd, MoneyValue.TenUsd)` is { Amount: 0.00, Currency: "USD" }
- **Different currency rejects** _[verified]_
  - `(MoneyValue.TenUsd, MoneyValue.FiveEur)` rejects MoneyError.CurrencyMismatch("USD", "EUR")

### `pure Multiply(money: MoneyValue, factor: Decimal): MoneyValue`

**Verified behaviors:**

- **Multiply by 2** _[verified]_
  - `(MoneyValue.TenUsd, 2)` is { Amount: 20.00, Currency: "USD" }

