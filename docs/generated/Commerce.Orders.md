# Module: Commerce.Orders

_Numeric model: `exact-rational-v1` (language reference §4.8)._

## Types

### `Money`

**Base type:** `Rational`

**Constraints:**

- `value >= 0.0` rejects `OrderError.InvalidMoney`

**Verified construction:**

- **zero is money** _[verified]_
  - `-0.01` rejects OrderError.InvalidMoney
  - `0.00` == 0.00

### `Rate`

**Base type:** `Decimal`

**Constraints:**

- `value >= 0.0 && value <= 1.0` rejects `OrderError.InvalidRate`

**Verified construction:**

- **a rate is a share of the whole** _[verified]_
  - `-0.01` rejects OrderError.InvalidRate
  - `1.01` rejects OrderError.InvalidRate
  - `1.00` == 1.00

## Unions

### `OrderStatus`

- **`Draft`**
- **`Paid`**
- **`Shipped`**
- **`Cancelled`(Reason: String)**

## Errors

### `OrderError`

- **`InvalidMoney`**
- **`InvalidRate`**
- **`InvalidPayment`(Expected: Money, Received: Money)**

## Entities

### `Order`

**Identity:** `Id`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Id` | `Uuid` | — | — |
| `Total` | `Money` | — | — |
| `DueAt` | `Instant` | — | — |
| `Status` | `OrderStatus` | — | — |

**Example `Draft`**

```trulic
Id: "11111111-1111-1111-1111-111111111111"
Total: 20.00
DueAt: "2026-03-01T00:00:00Z"
Status: OrderStatus.Draft
```

**Commands by state:**

| State | `Pay` | `Ship` | `Cancel` |
| --- | --- | --- | --- |
| `Draft` | → `Paid` [row `Commerce.Orders.Order.Order_lifecycle_Case1`, row `Commerce.Orders.Order.Order_lifecycle_Case2`] | not allowed | → `Cancelled` [row `Commerce.Orders.Order.Order_lifecycle_Case5`] |
| `Paid` | not allowed | → `Shipped` (plain arrow; no row owed) [row `Commerce.Orders.Order.Order_lifecycle_Case3`] | → `Cancelled` [row `Commerce.Orders.Order.Order_lifecycle_Case5`] |
| `Shipped` | not allowed | not allowed | not allowed |
| `Cancelled` | not allowed | not allowed | not allowed |

**State transitions:**

```mermaid
flowchart LR
    Draft
    Paid
    Shipped
    Cancelled
    Draft -->|"Pay"| Paid
    Paid -->|"Ship"| Shipped
    Draft -->|"Cancel"| Cancelled
    Paid -->|"Cancel"| Cancelled
    Shipped -.->|"never, by any route: A shipped order cannot return to draft"| Draft
    linkStyle 4 stroke:red,stroke-dasharray:5 5
```

**Final states:** `Shipped`, `Cancelled`

**Never:**

- `Shipped` never reaches `Draft`, by any route — A shipped order cannot return to draft

**Verified transitions:**

- **lifecycle** _[verified]_
  - `Pay(Order.Draft, 20.00)` is { Status: OrderStatus.Paid } — inferred: `Pay(Order.Draft, 20.00): Order`
  - `Pay(Order.Draft, 19.99)` rejects OrderError.InvalidPayment — inferred: `Pay(Order.Draft, 19.99): Order`
  - `Ship(Order.Draft with { Status: OrderStatus.Paid })` is { Status: OrderStatus.Shipped } — inferred: `Ship(Order.Draft with { Status: OrderStatus.Paid }): Order`
  - `Ship` is not allowed on `Order.Draft`
  - `Cancel(Order.Draft, "customer request")` is { Status: OrderStatus.Cancelled { Reason: "customer request" } } — inferred: `Cancel(Order.Draft, "customer request"): Order`

## Functions

### `pure AmountDue(order: Order, discount: Rate): Money`

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 2 variants · 1 by rows · 0 by defect · 1 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **discount applies to the total** _[verified]_
  - `(Order.Draft, 0.10)` == 18.00
  - `(Order.Draft, 0.00)` == 20.00

**Forall claims:**

- **no discount leaves the total unchanged** _[proven]_ — `forall (order)`
  - `(order, 0.0)` == order.Total — inferred: `order: Order`, `order.Total: Money`

### `contextual IsOverdue(order: Order): Boolean`

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 4 variants · 4 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Uses capabilities:** `Moment`

**Verified behaviors:**

- **overdue is judged against the supplied clock** _[verified]_
  - `(Order.Draft, Moment: "2026-03-02T00:00:00Z")` == true
  - `(Order.Draft, Moment: "2026-03-01T00:00:00Z")` == false
  - `(Order.Draft, Moment: "2026-02-01T00:00:00Z")` == false
  - `(Order.Draft with { Status: OrderStatus.Paid }, Moment: "2026-03-02T00:00:00Z")` == false

## Outcome owner evidence

### `check:Commerce.Orders.Money`

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 3 variants · 1 by rows · 0 by defect · 2 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

### `check:Commerce.Orders.Rate`

**Evidence:** 4 outcomes · 4 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 3

**Mutation:** 6 variants · 1 by rows · 1 by defect · 4 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

### `Commerce.Orders.Order.Pay`

**Evidence:** 3 outcomes · 3 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 3 variants · 3 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

### `Commerce.Orders.Order.Ship`

**Evidence:** 1 outcomes · 1 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** no variants

### `Commerce.Orders.Order.Cancel`

**Evidence:** 1 outcomes · 1 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** no variants

## Module evidence

**Evidence:** 11 outcomes · 11 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 11

**Mutation:** 18 variants · 10 by rows · 1 by defect · 7 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 11 outcomes · 11 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 11; mutation: 18 variants · 10 by rows · 1 by defect · 7 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

