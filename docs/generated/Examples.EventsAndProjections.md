# Module: Examples.EventsAndProjections

_Numeric model: `exact-rational-v1` (language reference §4.8)._

## Rationale

> This file groups event emission and projection patterns in one compact,
> end-to-end example. It demonstrates write-side events and read-side
> aggregation without attempting exhaustive coverage.
> 
> It also demonstrates cross-module trait polymorphism: Order implements
> Examples.Core's Billable trait, so Core's trait-typed functions accept
> it directly.

## Unions

### `OrderStatus`

- **`Draft`**
- **`Submitted`**
- **`Paid`**

### `OrderEvent`

- **`OrderSubmitted`(OrderId: Uuid, CustomerId: Uuid, At: Instant)**
- **`PaymentCaptured`(OrderId: Uuid, Amount: Money, At: Instant)**
- **`InventoryReserved`(Sku: String, Quantity: Quantity)**

## Errors

### `OrderError`

- **`InvalidStateTransition`(From: String, To: String)**

### `LedgerError`

- **`PaymentBeforeSubmission`(OrderId: Uuid)**

## Shapes

### `Order`

**Implements:** `Billable`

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

**Example `Submitted`**

```trulic
Id: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"
CustomerId: "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"
Status: OrderStatus.Submitted
Total: 120.00
```

### `CustomerDashboard`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `CustomerId` | `Uuid` | — | — |
| `OrdersSubmitted` | `Integer` | — | — |
| `TotalPaid` | `Money` | — | — |
| `LastActivityAt` | `Option<Instant>` | — | — |

**Built from:** `OrderEvent`

**Initial record:** `CustomerId: Uuid.Empty`, `OrdersSubmitted: 0`, `TotalPaid: 0.00`, `LastActivityAt: None`

| Fact | Arrow |
|------|-------|
| `OrderSubmitted evt` | `_ => with { CustomerId: evt.CustomerId, OrdersSubmitted: OrdersSubmitted + 1, LastActivityAt: Some(evt.At) }` |
| `PaymentCaptured evt` | `_ => with { TotalPaid: TotalPaid + evt.Amount, LastActivityAt: Some(evt.At) }` |
| `InventoryReserved` | `_ => unchanged` |

**Verified transitions:**

- **counts submissions and accumulates payments** _[verified]_
  - `[OrderEvent.OrderSubmitted { OrderId: "11111111-1111-1111-1111-111111111111", CustomerId: "22222222-2222-2222-2222-222222222222", At: "2026-01-01T00:00:00Z" }, OrderEvent.PaymentCaptured { OrderId: "11111111-1111-1111-1111-111111111111", Amount: 20.00, At: "2026-01-02T00:00:00Z" }, OrderEvent.PaymentCaptured { OrderId: "11111111-1111-1111-1111-111111111111", Amount: 5.50, At: "2026-01-03T00:00:00Z" }]` is { OrdersSubmitted: 1, TotalPaid: 25.50 }

### `PaymentLedger`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Submitted` | `Boolean` | — | — |
| `Received` | `Money` | — | — |

**Built from:** `OrderEvent` (rejects `LedgerError`)

**Initial record:** `Submitted: false`, `Received: 0.00`

| Fact | Arrow |
|------|-------|
| `OrderSubmitted` | `_ => with { Submitted: true }` |
| `PaymentCaptured evt` | `_ => with { Received: Received + evt.Amount }` `check Submitted rejects LedgerError.PaymentBeforeSubmission { OrderId: evt.OrderId }` |
| `InventoryReserved` | `_ => unchanged` |

**Verified transitions:**

- **accumulates captures made after submission** _[verified]_
  - `[OrderEvent.OrderSubmitted { OrderId: "11111111-1111-1111-1111-111111111111", CustomerId: "22222222-2222-2222-2222-222222222222", At: "2026-01-01T00:00:00Z" }, OrderEvent.PaymentCaptured { OrderId: "11111111-1111-1111-1111-111111111111", Amount: 12.50, At: "2026-01-02T00:00:00Z" }]` is { Received: 12.50 }
- **a capture before submission aborts the replay; the later submission never rescues it** _[verified]_
  - `[OrderEvent.PaymentCaptured { OrderId: "11111111-1111-1111-1111-111111111111", Amount: 12.50, At: "2026-01-02T00:00:00Z" }, OrderEvent.OrderSubmitted { OrderId: "11111111-1111-1111-1111-111111111111", CustomerId: "22222222-2222-2222-2222-222222222222", At: "2026-01-03T00:00:00Z" }]` rejects LedgerError.PaymentBeforeSubmission

## Functions

### `pure DiscountedTotal(order: Order, rate: Rate): Money`

Cross-module trait polymorphism: Order satisfies Billable (declared in
Examples.Core), so Core's ApplyDiscount accepts it as-is.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** no variants

**Verified behaviors:**

- **10% off a draft order** _[verified]_
  - `(Order.Draft, 0.10)` == 108.00

### `contextual SubmitOrder(order: Order): Order`

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Rejects:** `OrderError`

**Uses capabilities:** `Moment`

**Verified behaviors:**

- **Submit emits OrderSubmitted** _[verified]_
  - `(Order.Draft, Moment: "2026-01-20T12:00:00Z")` == Order.Draft with { Status: OrderStatus.Submitted } emits [OrderEvent.OrderSubmitted { OrderId: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", CustomerId: "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", At: "2026-01-20T12:00:00Z" }]
- **Submitting an order that is not a draft is refused** _[verified]_
  - `(Order.Submitted, Moment: "2026-01-20T12:00:00Z")` rejects OrderError.InvalidStateTransition

## Outcome owner evidence

### `Examples.EventsAndProjections.CustomerDashboard.handles:OrderEvent`

**Evidence:** 3 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 1 without evidence (1 plain; no row owed) · CC 1

**Mutation:** 2 variants · 1 by rows · 0 by defect · 1 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

### `Examples.EventsAndProjections.PaymentLedger.handles:OrderEvent`

**Evidence:** 5 outcomes · 4 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 1 without evidence (1 plain; no row owed) · CC 2

**Mutation:** 1 variants · 0 by rows · 0 by defect · 1 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Module evidence

**Evidence:** 10 outcomes · 8 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 2 without evidence (2 plain; no row owed) · CC 6

**Mutation:** 4 variants · 2 by rows · 0 by defect · 2 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 10 outcomes · 8 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 2 without evidence (2 plain; no row owed) · CC 6; mutation: 4 variants · 2 by rows · 0 by defect · 2 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

