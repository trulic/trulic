# Module: Test.FullCoverage

## Rationale

> Full-coverage fixture for the documentation pipeline.
> Every construct declared below should round-trip through the emitter
> with its docs, fields, and verify assertions intact.

## Tags

| Tag | Propagates | Blocks | Parameters |
|-----|:---------:|--------|------------|
| `@Public` | no | — | — |
| `@PII` | yes | Logging | — |
| `@Secret` | yes | Logging | — |
| `@Owner` | no | — | `Team: String` |

## Types

### `Money`

Non-negative monetary amount.

**Base type:** `Decimal`

**Constraints:**

- `value >= 0.0` rejects `InvalidMoney("must be non-negative")` — orders can't be negative

### `Quantity`

**Base type:** `Integer`

**Constraints:**

- <a id="/types/Quantity/check/positive"></a>`positive` `value > 0` rejects `InvalidQuantity("must be positive")`

## Traits

### `Billable`

Anything priceable carries a monetary total.

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Total` | `Money` | — | — |

## Unions

### `OrderStatus`

Possible lifecycle states of an order.

- **`Draft`** — Customer is still editing.
- **`Confirmed`** — Order has been confirmed but not yet paid.
- **`Paid`**
- **`Cancelled`(Reason: String)**

### `OrderEvent`

- **`OrderPlaced`(OrderId: Uuid)**

### `AuditEvent`

- **`CustomerContacted`(OrderId: Uuid, @PII Email: String)** — Records contact with a customer; the address legitimately carries PII.

## Errors

### `OrderError`

- **`InvalidStateTransition`(From: String, To: String)** — Tried to move between states the lifecycle forbids.
- **`InvalidAmount`(Expected: Money, Received: Money)**

## Shapes

### `LineItem`

A line item in a cart.

**Tags:** `@Owner(Team: "Checkout")`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Sku` | `String` | — | Stock keeping unit |
| `Quantity` | `Quantity` | — | — |
| `ReservationToken` | `String` | `@Secret` | Reservation token — never rendered in docs. |

**Example `Standard`**

```trulic
Sku: "WIDGET-001"
Quantity: 2
ReservationToken: [redacted]
```

### `Invoice`

Satisfies Billable through a field alias.

**Implements:** `Billable`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `GrandTotal` | `Money` | — | — |

**Trait mappings:**

- `Billable.Total` ← `GrandTotal`

### `OrderCount`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Total` | `Integer` | — | — |

## Entities

### `Order`

**Implements:** `Billable`

**Identity:** `Id`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Id` | `Uuid` | — | — |
| `Status` | `OrderStatus` | — | — |
| `Total` | `Money` | — | — |
| `Items` | `List<LineItem>` | — | — |

**Example `Draft`**

```trulic
Id: "11111111-1111-1111-1111-111111111111"
Status: OrderStatus.Draft
Total: 20.00
Items: [LineItem.Standard]
```

**Commands by state:**

| State | `Confirm` | `Pay` |
| --- | --- | --- |
| `Draft` | → `Confirmed` | not allowed |
| `Confirmed` | not allowed | → `Paid` |
| `Paid` | not allowed | not allowed |
| `Cancelled` | not allowed | not allowed |

**State transitions:**

**Uses capabilities:** `Moment`

```mermaid
flowchart LR
    Draft
    Confirmed
    Paid
    Cancelled
    Draft -->|"Confirm"| Confirmed
    Confirmed -->|"Pay"| Paid
    Paid -.->|"never: Payment cannot be undone"| Draft
    linkStyle 2 stroke:red,stroke-dasharray:5 5
```

**Final states:** `Paid`

**Never:**

- `Paid` never reaches `Draft` by one arrow — Payment cannot be undone

**Verified transitions:**

- **lifecycle** — fulfills `SPEC-LIFE-001`
  - `Confirm(Order.Draft)` is { Status: OrderStatus.Confirmed }

## Functions

### `pure CanCancel(status: OrderStatus): Boolean`

Returns whether an order can still be cancelled.

**Obligations:** Happy paths 1/1

**Fulfills:** `SPEC-CANCEL-001`, `SPEC-CANCEL-002`

**Verified behaviors:**

- **Draft and Confirmed are cancellable** — fulfills `SPEC-CANCEL-002`
  - `OrderStatus.Draft` == true
  - `OrderStatus.Paid` == false

### `contextual SubmitOrder(order: Order): Order`

Records the submission of a draft order by emitting a tracking event.
The Status change itself goes through the Confirm transition — a direct
`with { Status: … }` write is rejected (TRULIC2092) because Status is
governed by the transitions block.

**Obligations:** Happy paths 0/1 · Rejections 0/1 (missing: InvalidStateTransition)

**Rejects:** `OrderError`

**Uses capabilities:** `Moment`

### `pure AnonymizeEmail(email: @PII String): @Public String`

Strips personal data; the return contract proves the output is clean.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **declassified output**
  - `[redacted]` is "REDACTED" not tagged [@PII]

## Projections

### `OrderCount`

Handles: `OrderEvent`

**Initial state:**

```trulic
Total: 0
```

| Event | Binding | Body size |
|-------|---------|:---------:|
| `OrderPlaced` | `evt` | 1 |

**Verified behaviors:**

- **counts placements** — fulfills `SPEC-COUNT-001`
  - `[OrderEvent.OrderPlaced { OrderId: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa" }]` is { Total: 1 }

## Trust

No trust entries.

