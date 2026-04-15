# Module: Examples.EventsAndProjections

## Rationale

> This file groups event emission and projection patterns in one compact , end - to - end example . It demonstrates write - side events and read - side aggregation without attempting exhaustive coverage .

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

**Examples:** `Draft`

### `CustomerDashboard`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `CustomerId` | `Uuid` | — | — |
| `OrdersSubmitted` | `Integer` | — | — |
| `TotalPaid` | `Money` | — | — |
| `LastActivityAt` | `Option<DateTime>` | — | — |

## Functions

### `contextual SubmitOrder(order: Order): Order`

**Verified behaviors:**

- Submit emits OrderSubmitted (1 assertion)

