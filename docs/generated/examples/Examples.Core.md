# Module: Examples.Core

## Rationale

> This file groups core Trulic modeling patterns in one place : traits , constrained types , attached examples , declarative state transitions , decision - table logic , deep path immutable updates , and division / rounding strategies . The goal is clarity over coverage : this is intentionally concise , not an exhaustive catalog .

## Traits

### `Billable`

Any entity with a monetary total that can be priced.

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Total` | `Money` | — | — |

## Unions

### `OrderStatus`

- **`Draft`**
- **`Confirmed`**
- **`Paid`**
- **`Shipped`**
- **`Cancelled`(Reason: String)**

## Errors

### `OrderError`

- **`InvalidStateTransition`(From: String, To: String)**
- **`InvalidPayment`(Expected: Money, Received: Money)**
- **`TooManyItems`(Current: Integer, Max: Integer)**

## Shapes

### `Flags`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Priority` | `Boolean` | — | — |
| `GiftWrap` | `Boolean` | — | — |

**Examples:** `Default`

### `Audit`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `CreatedAt` | `DateTime` | — | — |
| `UpdatedAt` | `Option<DateTime>` | — | — |

**Examples:** `Initial`

### `LineItem`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Sku` | `Sku` | — | — |
| `Quantity` | `Quantity` | — | — |
| `UnitPrice` | `Money` | — | — |

**Examples:** `Standard`

## Entities

### `Order`

**Implements:** `Billable`

**Identity:** `Id`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Id` | `Uuid` | — | — |
| `CustomerEmail` | `Email` | — | — |
| `Status` | `OrderStatus` | — | — |
| `Items` | `List<LineItem>` | — | — |
| `Total` | `Money` | — | — |
| `Flags` | `Flags` | — | — |
| `Audit` | `Audit` | — | — |

**Examples:** `Draft`

**State transitions:**

```mermaid
stateDiagram-v2
    Draft --> Confirmed : Confirm
    Confirmed --> Paid : Pay
    Paid --> Shipped : Ship
    Draft --> Unknown : Cancel
    Confirmed --> Unknown : Cancel
    Paid --> Unknown : Cancel
    Shipped --> Draft : [forbidden] Audit trail violation: shipped orders cannot be reverted
    Cancelled --> Paid : [forbidden] Payment cannot process on cancelled orders
    linkStyle 6 stroke:red,stroke-dasharray: 5 5
    linkStyle 7 stroke:red,stroke-dasharray: 5 5
```

## Functions

### `pure AddItem(order: Order, item: LineItem): Order`

**Verified behaviors:**

- Add Item (1 assertion)

### `pure MarkPriority(order: Order): Order`

**Verified behaviors:**

- Mark Priority via Deep Path (1 assertion)

### `pure ApplyDiscount(item: Billable, rate: Rate): Money`

**Verified behaviors:**

- 10% off an Order (1 assertion)

### `pure SplitEvenly(total: Money, parts: Quantity): Money`

**Verified behaviors:**

- Exact division (1 assertion)

### `pure CompletionRatio(done: Quantity, planned: Quantity): Decimal`

Calculates completion percentage as a decimal ratio.
Note: Integer/Integer division returns Decimal (0.25 = 1/4).

**Verified behaviors:**

- Integer division returns Decimal (1 assertion)

### `pure PageCount(totalItems: Quantity, itemsPerPage: Quantity): Integer`

**Verified behaviors:**

- Decorated division with Ceiling (2 assertions)

### `pure SplitBill(totalBill: Money, guestCount: Quantity): Money`

**Verified behaviors:**

- Decorated division with HalfUp (1 assertion)

### `pure ShippingFee(zip: ZipCode, subtotal: Money): Money`

**Verified behaviors:**

- Shipping Fee Grid (4 assertions)

