# Module: Examples.Core

## Rationale

> This file groups core Trulic modeling patterns in one place:
> traits, constrained types, attached examples, declarative state
> transitions, decision-table logic, deep path immutable updates,
> and division/rounding strategies.
> 
> The goal is clarity over coverage: this is intentionally concise,
> not an exhaustive catalog.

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

### `FailureReason`

Why a deletion attempt failed.

- **`Transient`**
- **`Permanent`**

### `DeletionStatus`

Where the deletion of a stored record stands. The host keeps the status
column; the union decides where an attempt goes next. The arrows of one
transition are read top down, and a listed state whose guards all fail
takes `otherwise`, so `NotAllowed` is only for a state a transition does
not list.

- **`NotAttempted`**
- **`DeletionCandidate`**
- **`Deleted`**
- **`Failed`**
- **`NeedsManualDeletion`**

**Commands by state:**

| State | `MarkForReview` | `Succeed` | `Fail` | `Retry` |
| --- | --- | --- | --- | --- |
| `NotAttempted` | → `DeletionCandidate` | not allowed | not allowed | not allowed |
| `DeletionCandidate` | not allowed | → `Deleted` | → `NeedsManualDeletion` when `reason == Permanent \|\| attempts >= 3`; → `Failed` | not allowed |
| `Deleted` | not allowed | not allowed | not allowed | not allowed |
| `Failed` | not allowed | not allowed | not allowed | → `DeletionCandidate` when `attempts < 3`; otherwise rejects `DeletionError.GaveUp` |
| `NeedsManualDeletion` | not allowed | not allowed | not allowed | not allowed |

**State transitions:**

```mermaid
flowchart LR
    NotAttempted
    DeletionCandidate
    Deleted
    Failed
    NeedsManualDeletion
    __start((" "))
    __start --> NotAttempted
    NotAttempted -->|"MarkForReview"| DeletionCandidate
    DeletionCandidate -->|"Succeed"| Deleted
    DeletionCandidate -->|"Fail when reason == Permanent #124;#124; attempts #gt;= 3"| NeedsManualDeletion
    DeletionCandidate -->|"Fail"| Failed
    Failed -->|"Retry when attempts #lt; 3"| DeletionCandidate
    Deleted -.->|"never, by any route: a late failure never undoes a deletion"| Failed
    linkStyle 6 stroke:red,stroke-dasharray:5 5
```

**Starts as:** `NotAttempted`

**Final states:** `Deleted`, `NeedsManualDeletion`

**Never:**

- `Deleted` never reaches `Failed`, by any route — a late failure never undoes a deletion

**Verified transitions:**

- **review** _[verified]_
  - `MarkForReview(NotAttempted)` == DeletionCandidate — inferred: `MarkForReview(NotAttempted): DeletionStatus`, `DeletionCandidate: DeletionStatus`
  - `Succeed(DeletionCandidate)` == Deleted — inferred: `Succeed(DeletionCandidate): DeletionStatus`, `Deleted: DeletionStatus`
  - `Succeed` is not allowed while `NotAttempted`
- **failures** _[verified]_
  - `Fail(DeletionCandidate, FailureReason.Permanent, 1)` == NeedsManualDeletion — inferred: `Fail(DeletionCandidate, FailureReason.Permanent, 1): DeletionStatus`, `NeedsManualDeletion: DeletionStatus`
  - `Fail(DeletionCandidate, FailureReason.Transient, 3)` == NeedsManualDeletion — inferred: `Fail(DeletionCandidate, FailureReason.Transient, 3): DeletionStatus`, `NeedsManualDeletion: DeletionStatus`
  - `Fail(DeletionCandidate, FailureReason.Transient, 2)` == Failed — inferred: `Fail(DeletionCandidate, FailureReason.Transient, 2): DeletionStatus`, `Failed: DeletionStatus`
  - `Fail` is not allowed while `Deleted`
- **retries** _[verified]_
  - `Retry(Failed, 2)` == DeletionCandidate — inferred: `Retry(Failed, 2): DeletionStatus`, `DeletionCandidate: DeletionStatus`
  - `Retry(Failed, 3)` rejects DeletionError.GaveUp — inferred: `Retry(Failed, 3): DeletionStatus`
  - `Retry` is not allowed while `DeletionCandidate`

**Forall claims:**

- **a permanent failure needs a person** _[proven]_ — `forall (state, attempts)`
  - `Fail(state, FailureReason.Permanent, attempts)` == NeedsManualDeletion — inferred: `Fail(state, FailureReason.Permanent, attempts): DeletionStatus`, `NeedsManualDeletion: DeletionStatus`
- **a retry returns to review** _[proven]_ — `forall (state, attempts)`
  - `Retry(state, attempts)` == DeletionCandidate — inferred: `Retry(state, attempts): DeletionStatus`, `DeletionCandidate: DeletionStatus`

## Enums

### `Channel`

Where an order was placed. No member carries data, so this is an enum
rather than a union: it compiles to a C# enum with a `ChannelBoundary`
parser that accepts member names, aliases and the declared integers.

| Member | Value | Wire string | Description |
|---|---|---|---|
| `Web` | 0 | `Web` | Placed in the web shop. |
| `Store` | 5 | `Store` | Placed at a till; `5` is the till system's own code. |
| `Phone` | 6 | `call_center` | Placed by phone; `call_center` is the wire string partners send. |

## Errors

### `OrderError`

Rejections produced by the Order state machine.

- **`InvalidStateTransition`(From: String, To: String)**
- **`InvalidPayment`(Expected: Money, Received: Money)**

### `ItemLimitError`

Rejections produced by item-level operations. Kept separate from
OrderError so each function declares exactly the rejections it can
produce — whole-module verification checks this (rejection completeness).

- **`TooManyItems`(Current: Integer, Max: Integer)**

### `MathError`

The rejection a divisor guard carries. Division by zero is a defect
(ADR-0009) — an unguarded divisor is a compile error — so the guard rejects
the author's own domain error rather than a built-in.

- **`DivideByZero`**

### `DeletionError`

The rejection of a retry that has run out of attempts.

- **`GaveUp`**

## Shapes

### `Flags`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Priority` | `Boolean` | — | — |
| `GiftWrap` | `Boolean` | — | — |

**Example `Default`**

```trulic
Priority: false
GiftWrap: false
```

### `Audit`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `CreatedAt` | `Instant` | — | — |
| `UpdatedAt` | `Option<Instant>` | — | — |

**Example `Initial`**

```trulic
CreatedAt: "2026-01-01T00:00:00Z"
UpdatedAt: None  // Option<Instant>
```

### `LineItem`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Sku` | `Sku` | — | — |
| `Quantity` | `Quantity` | — | — |
| `UnitPrice` | `Money` | — | — |

**Example `Standard`**

```trulic
Sku: "WIDGET-001"
Quantity: 2
UnitPrice: 10.00
```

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

**Example `Draft`**

```trulic
Id: "11111111-1111-1111-1111-111111111111"
CustomerEmail: "customer@example.com"
Status: OrderStatus.Draft
Items: [LineItem.Standard]
Total: 20.00
Flags: Flags.Default
Audit: Audit.Initial
```

**Example `Confirmed`**

```trulic
Id: "11111111-1111-1111-1111-111111111111"
CustomerEmail: "customer@example.com"
Status: OrderStatus.Confirmed
Items: [LineItem.Standard]
Total: 20.00
Flags: Flags.Default
Audit: Audit.Initial
```

**Example `Paid`**

```trulic
Id: "11111111-1111-1111-1111-111111111111"
CustomerEmail: "customer@example.com"
Status: OrderStatus.Paid
Items: [LineItem.Standard]
Total: 20.00
Flags: Flags.Default
Audit: Audit.Initial
```

**Commands by state:**

| State | `Confirm` | `Pay` | `Ship` | `Cancel` |
| --- | --- | --- | --- | --- |
| `Draft` | → `Confirmed` | not allowed | not allowed | → `Cancelled` |
| `Confirmed` | not allowed | → `Paid` | not allowed | → `Cancelled` |
| `Paid` | not allowed | not allowed | → `Shipped` | → `Cancelled` |
| `Shipped` | not allowed | not allowed | not allowed | not allowed |
| `Cancelled` | not allowed | not allowed | not allowed | not allowed |

**State transitions:**

**Uses capabilities:** `Moment`

```mermaid
flowchart LR
    Draft
    Confirmed
    Paid
    Shipped
    Cancelled
    Draft -->|"Confirm"| Confirmed
    Confirmed -->|"Pay"| Paid
    Paid -->|"Ship"| Shipped
    Draft -->|"Cancel"| Cancelled
    Confirmed -->|"Cancel"| Cancelled
    Paid -->|"Cancel"| Cancelled
    Shipped -.->|"never, by any route: Audit trail violation: shipped orders cannot be reverted"| Draft
    Cancelled -.->|"never: Payment cannot process on cancelled orders"| Paid
    linkStyle 6,7 stroke:red,stroke-dasharray:5 5
```

**Final states:** `Shipped`, `Cancelled`

**Never:**

- `Shipped` never reaches `Draft`, by any route — Audit trail violation: shipped orders cannot be reverted
- `Cancelled` never reaches `Paid` by one arrow — Payment cannot process on cancelled orders

**Verified transitions:**

- **lifecycle transitions** _[verified]_
  - `Confirm(Order.Draft)` is { Status: OrderStatus.Confirmed } — inferred: `Confirm(Order.Draft): Order`
  - `Pay(Order.Confirmed, 20.00)` is { Status: OrderStatus.Paid } — inferred: `Pay(Order.Confirmed, 20.00): Order`
  - `Pay(Order.Confirmed, 19.99)` rejects OrderError.InvalidPayment — inferred: `Pay(Order.Confirmed, 19.99): Order`
  - `Ship(Order.Paid)` is { Status: OrderStatus.Shipped } — inferred: `Ship(Order.Paid): Order`
  - `Ship` is not allowed on `Order.Draft`
  - `Cancel(Order.Draft, "customer request")` is { Status: OrderStatus.Cancelled("customer request") } — inferred: `Cancel(Order.Draft, "customer request"): Order`

## Functions

### `pure ChannelLabel(channel: Channel): String`

A label per channel. `.text` renders the alias where one is declared.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **every channel has a label** _[verified]_
  - `Channel.Web` == "online"
  - `Channel.Store` == "in store"
  - `Channel.Phone` == "call_center"

### `pure AddItem(order: Order, item: LineItem): Order`

**Obligations:** Happy paths 1/1 · Rejections 1/1

**Rejects:** `ItemLimitError`

**Preconditions:**

- `order.Items.length < 10` rejects `ItemLimitError.TooManyItems { Current: order.Items.length + 1, Max: 10 }`

**Verified behaviors:**

- **Add Item** _[verified]_
  - `(Order.Draft, LineItem.Standard)` is { Items.length: 2, Total > 30.00, Items.contains(LineItem.Standard) }
- **Item limit rejects** _[verified]_
  - `(Order.Draft with { Items: List.Repeat(LineItem.Standard, 10) }, LineItem.Standard)` rejects ItemLimitError.TooManyItems { Current: 11, Max: 10 }

### `pure MarkPriority(order: Order): Order`

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **Mark Priority via Deep Path** _[verified]_
  - `Order.Draft` is { Flags.Priority: true, Flags.GiftWrap: false }

### `pure ApplyDiscount(item: Billable, rate: Rate): Money`

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **10% off an Order** _[verified]_
  - `(Order.Draft, 0.10)` == 18.00

### `pure SplitEvenly(total: Money, parts: Integer): Money`

**Obligations:** Happy paths 1/1 · Rejections 1/1

**Rejects:** `MathError`

**Preconditions:**

- `parts != 0` rejects `MathError.DivideByZero`

**Verified behaviors:**

- **Exact division** _[verified]_
  - `(20.00, 2)` == 10.00
- **Rejects division by zero** _[verified]_
  - `(20.00, 0)` rejects MathError.DivideByZero

### `pure CompletionRatio(done: Quantity, planned: Integer): Decimal`

Calculates completion percentage as a decimal ratio.
Note: Integer/Integer division returns Decimal (0.25 = 1/4).
A divisor must be guarded against zero (`check planned != 0`); the rejection
carries the author's chosen error.

**Obligations:** Happy paths 1/1 · Rejections 1/1

**Rejects:** `MathError`

**Preconditions:**

- `planned != 0` rejects `MathError.DivideByZero`

**Verified behaviors:**

- **Integer division returns Decimal** _[verified]_
  - `(1, 4)` == 0.25
  - `(1, 0)` rejects MathError.DivideByZero

### `pure PageCount(totalItems: Quantity, itemsPerPage: Integer): Integer`

**Obligations:** Happy paths 1/1 · Rejections 1/1

**Rejects:** `MathError`

**Preconditions:**

- `itemsPerPage != 0` rejects `MathError.DivideByZero`

**Verified behaviors:**

- **Decorated division with Ceiling** _[verified]_
  - `(105, 10)` == 11
  - `(100, 10)` == 10
  - `(100, 0)` rejects MathError.DivideByZero

### `pure SplitBill(totalBill: Money, guestCount: Integer): Money`

**Obligations:** Happy paths 1/1 · Rejections 1/1

**Rejects:** `MathError`

**Preconditions:**

- `guestCount != 0` rejects `MathError.DivideByZero`

**Verified behaviors:**

- **Decorated division with HalfUp** _[verified]_
  - `(10.00, 3)` == 3.33
  - `(0.05, 2)` == 0.03
  - `(10.00, 0)` rejects MathError.DivideByZero

### `pure ShippingFee(zip: ZipCode, subtotal: Money): Money`

**Obligations:** Happy paths 4/4

**Verified behaviors:**

- **Shipping Fee Grid** _[verified]_
  - `("90210", 20.00)` == 15.00
  - `("10001", 120.00)` == 0.00
  - `("10001", 100.00)` == 0.00
  - `("10001", 30.00)` == 8.00
  - `("30301", 30.00)` == 10.00

## Trust

No trust entries.

