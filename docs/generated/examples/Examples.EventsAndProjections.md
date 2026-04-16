# Module: Examples.EventsAndProjections

## Rationale

> This file groups event emission and projection patterns in one compact,
> end-to-end example. It demonstrates write-side events and read-side
> aggregation without attempting exhaustive coverage.

## Unions

### `OrderStatus`

- **`Draft`**
- **`Submitted`**
- **`Paid`**

### `OrderEvent`

- **`OrderSubmitted`(OrderId: Uuid, CustomerId: Uuid, At: DateTime)**
- **`PaymentCaptured`(OrderId: Uuid, Amount: Money, At: DateTime)**
- **`InventoryReserved`(Sku: String, Quantity: Quantity)**

## Errors

### `OrderError`

- **`InvalidStateTransition`(From: String, To: String)**

## Shapes

### `Order`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Id` | `Uuid` | — | — |
| `CustomerId` | `Uuid` | — | — |
| `Status` | `OrderStatus` | — | — |
| `Total` | `Money` | — | — |

**Example `Draft`**

```trulic
Id: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"
CustomerId: "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"
Status: OrderStatus.Draft
Total: 120.00
```

### `CustomerDashboard`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `CustomerId` | `Uuid` | — | — |
| `OrdersSubmitted` | `Integer` | — | — |
| `TotalPaid` | `Money` | — | — |
| `LastActivityAt` | `Option<DateTime>` | — | — |

## Functions

### `contextual SubmitOrder(order: Order): Order`

**Rejects:** `OrderError`

**Uses capabilities:** `Moment`

**Verified behaviors:**

- **Submit emits OrderSubmitted**
  - `(Order.Draft, moment: "2026-01-20T12:00:00Z")` == Order.Draft with { Status: OrderStatus.Submitted } emits [OrderEvent.OrderSubmitted { OrderId: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", CustomerId: "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", At: "2026-01-20T12:00:00Z" }]

## Projections

### `CustomerDashboard`

Handles: `OrderEvent`

**Initial state:**

```trulic
CustomerId: Uuid.Empty
OrdersSubmitted: 0
TotalPaid: 0.00
LastActivityAt: None
```

| Event | Binding | Body size |
|-------|---------|:---------:|
| `OrderSubmitted` | `evt` | 1 |
| `PaymentCaptured` | `evt` | 1 |
| `InventoryReserved` | `evt` | 1 |

