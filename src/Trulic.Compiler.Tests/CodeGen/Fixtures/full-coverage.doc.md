# Module: Test.FullCoverage

## Rationale

> Full-coverage fixture for the documentation pipeline.
> Every construct declared below should round-trip through the emitter
> with its docs, fields, and verify assertions intact.

## Scenarios

- Draft and Confirmed are cancellable · `CanCancel` · not run
- declassified output · `AnonymizeEmail` · not run
- positive quantity · `Quantity` · not run
- counts placements · `OrderCount` · not run
- lifecycle · `Order` · not run

## Functions

<a id="/declarations/function/43616e43616e63656c"></a>

### `pure CanCancel`(status: [OrderStatus](Test.FullCoverage.md#/declarations/union/4f72646572537461747573)): `Boolean`

Returns whether an order can still be cancelled.

**Fulfills:** `SPEC-CANCEL-001`, `SPEC-CANCEL-002`

**Rule:** cases of `status`

| case | result |
|---|---|
| `Draft` | `true` |
| `Confirmed` | `true` |
| `_` | `false` |

_No run joined these cases to examples._

**Verified behaviors:**

- **Draft and Confirmed are cancellable** _[not run]_ — fulfills `SPEC-CANCEL-002`
  - `OrderStatus.Draft` == true
  - `OrderStatus.Paid` == false

<a id="/declarations/function/5375626d69744f72646572"></a>

### `contextual SubmitOrder`(order: [Order](Test.FullCoverage.md#/declarations/entity/4f72646572)): [Order](Test.FullCoverage.md#/declarations/entity/4f72646572)

Records the submission of a draft order by emitting a tracking event.
The Status change itself goes through the Confirm transition — a direct
`with { Status: … }` write is rejected (TRULIC2092) because Status is
governed by the transitions block.

**Rejects:** [OrderError](Test.FullCoverage.md#/declarations/error/4f726465724572726f72)

**Uses capabilities:** `Moment`

**Rule:** cases of `order.Status`

| case | result |
|---|---|
| `Draft` | `[redacted]` |
| `_` | `reject OrderError.InvalidStateTransition { From: "NonDraft", To: "Confirmed" }` |

_No run joined these cases to examples._

**Event** · [Test.FullCoverage.OrderEvent.OrderPlaced](EVENT-FLOW.md) · Handled by [Test.FullCoverage.OrderCount](Test.FullCoverage.md#/declarations/shape/4f72646572436f756e74)

<a id="/declarations/function/416e6f6e796d697a65456d61696c"></a>

### `pure AnonymizeEmail`(\_email: @PII `String`): @Public `String`

Strips personal data; the return contract proves the output is clean.

**Rule:** `"REDACTED"`

**Verified behaviors:**

- **declassified output** _[not run]_
  - `[redacted]` == "REDACTED"

## Tags

| Tag | Propagates | Declares `redacts` | Parameters |
|-----|:---------:|:----------------:|------------|
| `@Public` | no | no | — |
| `@PII` | yes | yes | — |
| `@Secret` | yes | yes | — |
| `@Owner` | no | no | `Team: String` |

## Types

<a id="/declarations/alias/4d6f6e6579"></a>

### `Money`

Non-negative monetary amount.

**Base type:** `Decimal`

**Constraints:**

- `value >= 0.0` rejects `InvalidMoney("must be non-negative")` — orders can't be negative

<a id="/declarations/alias/5175616e74697479"></a>

### `Quantity`

**Base type:** `Integer`

**Constraints:**

- <a id="/types/Quantity/check/positive"></a>`positive` `value > 0` rejects `InvalidQuantity("must be positive")`

**Verified construction:**

- **positive quantity** _[not run]_ — fulfills `SPEC-QTY-001`
  - `0` rejects InvalidQuantity — inferred: `InvalidQuantity: ValidationError`
  - `1` == 1

## Traits

<a id="/declarations/trait/42696c6c61626c65"></a>

### `Billable`

Anything priceable carries a monetary total.

| Field | Type |
|-------|------|
| `Total` | [Money](Test.FullCoverage.md#/declarations/alias/4d6f6e6579) |

## Unions

<a id="/declarations/union/4f72646572537461747573"></a>

### `OrderStatus`

Possible lifecycle states of an order.

- **`Draft`** — Customer is still editing.
- **`Confirmed`** — Order has been confirmed but not yet paid.
- **`Paid`**
- **`Cancelled`(Reason: `String`)**

<a id="/declarations/union/4f726465724576656e74"></a>

### `OrderEvent`

**Event** · [Test.FullCoverage.OrderEvent.OrderPlaced](EVENT-FLOW.md) · Emitted by [Test.FullCoverage.SubmitOrder](Test.FullCoverage.md#/declarations/function/5375626d69744f72646572) · Handled by [Test.FullCoverage.OrderCount](Test.FullCoverage.md#/declarations/shape/4f72646572436f756e74)

- **`OrderPlaced`(OrderId: `Uuid`)**

<a id="/declarations/union/41756469744576656e74"></a>

### `AuditEvent`

- **`CustomerContacted`(OrderId: `Uuid`, @PII Email: `String`)** — Records contact with a customer; the address legitimately carries PII.

## Errors

<a id="/declarations/error/4f726465724572726f72"></a>

### `OrderError`

- **`InvalidStateTransition`(From: `String`, To: `String`)** — Tried to move between states the lifecycle forbids.
- **`InvalidAmount`(Expected: [Money](Test.FullCoverage.md#/declarations/alias/4d6f6e6579), Received: [Money](Test.FullCoverage.md#/declarations/alias/4d6f6e6579))**

## Shapes

<a id="/declarations/shape/4c696e654974656d"></a>

### `LineItem`

A line item in a cart.

**Tags:** `@Owner(Team: "Checkout")`

| Field | Type | Tags | Description |
|-------|------|------|-------------|
| `Sku` | `String` | — | Stock keeping unit |
| `Quantity` | [Quantity](Test.FullCoverage.md#/declarations/alias/5175616e74697479) | — | — |
| `ReservationToken` | `String` | `@Secret` | Reservation token — never rendered in docs. |

**Example `Standard`**

```trulic
Sku: "WIDGET-001"
Quantity: 2
ReservationToken: [redacted]
```

<a id="/declarations/shape/496e766f696365"></a>

### `Invoice`

Satisfies Billable through a field alias.

**Implements:** [Billable](Test.FullCoverage.md#/declarations/trait/42696c6c61626c65)

| Field | Type |
|-------|------|
| `GrandTotal` | [Money](Test.FullCoverage.md#/declarations/alias/4d6f6e6579) |

**Trait mappings:**

- `Billable.Total` ← `GrandTotal`

<a id="/declarations/shape/4f72646572436f756e74"></a>

### `OrderCount`

**Event** · [Test.FullCoverage.OrderEvent.OrderPlaced](EVENT-FLOW.md) · Emitted by [Test.FullCoverage.SubmitOrder](Test.FullCoverage.md#/declarations/function/5375626d69744f72646572)

| Field | Type |
|-------|------|
| `Total` | `Integer` |

**Creation and restoration:**

- **Creation mode:** `seed`
- **Create:** `OrderCountTransitions.Initial` (complete declared `init` seed; direct `Parse` / JSON creation returns `CreationNotAllowed`)
- **Restore:** `DomainRestorer.Restore<OrderCount>(...)` and `JsonSerializer` with `restorer.CreateJsonOptions()`
- **Restore:** Requires a complete saved state; accepts any declared state passing current value checks (including unreachable states and types without `init`)
- **Host choice:** Host chooses creation (`Parse`, `Input<T>`, ordinary `JsonSerializer`) for new external input, or explicit persistence restoration (`DomainRestorer.Restore<T>` / `restorer.CreateJsonOptions()`) for saved state.

**Action field effects:**

| Action | From | `Total` |
| --- | --- | --- |
| `OrderPlaced` | `_` | changed |

**Built from:** `OrderEvent`

**Initial record:** `Total: 0`

| Fact | Arrow |
|------|-------|
| `OrderPlaced` | `_ => with { Total: Total + 1 }` |

**Verified transitions:**

- **counts placements** _[not run]_ — fulfills `SPEC-COUNT-001`
  - `[OrderEvent.OrderPlaced { OrderId: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa" }]` is { Total: 1 } _(demonstrated sequence)_
    - checks `result.Total`

## Entities

<a id="/declarations/entity/4f72646572"></a>

### `Order`

**Implements:** [Billable](Test.FullCoverage.md#/declarations/trait/42696c6c61626c65)

**Identity:** `Id`

| Field | Type |
|-------|------|
| `Id` | `Uuid` |
| `Status` | [OrderStatus](Test.FullCoverage.md#/declarations/union/4f72646572537461747573) |
| `Total` | [Money](Test.FullCoverage.md#/declarations/alias/4d6f6e6579) |
| `Items` | List\<[LineItem](Test.FullCoverage.md#/declarations/shape/4c696e654974656d)\> |

**Example `Draft`**

```trulic
Id: "11111111-1111-1111-1111-111111111111"
Status: OrderStatus.Draft
Total: 20.00
Items: [LineItem.Standard]
```

**Creation and restoration:**

- **Creation mode:** `none`
- **Create:** No public creation (`init` is absent; direct `Parse` / JSON creation returns `CreationNotAllowed`)
- **Restore:** `DomainRestorer.Restore<Order>(...)` and `JsonSerializer` with `restorer.CreateJsonOptions()`
- **Restore:** Requires a complete saved state; accepts any declared state passing current value checks (including unreachable states and types without `init`)
- **Host choice:** Host chooses creation (`Parse`, `Input<T>`, ordinary `JsonSerializer`) for new external input, or explicit persistence restoration (`DomainRestorer.Restore<T>` / `restorer.CreateJsonOptions()`) for saved state.
- **Reachable from creation:** _none_
- **Restorable only (not reachable from creation):** `Draft`, `Confirmed`, `Paid`, `Cancelled`

**Action field effects:**

| Action | From | `Id` | `Status` | `Total` | `Items` |
| --- | --- | --- | --- | --- | --- |
| `Confirm` | `Draft` | preserved | changed | preserved | preserved |
| `Pay` | `Confirmed` | preserved | changed | preserved | preserved |

**State commands:**

- <a id="/entities/Order/command/Confirm"></a>`Confirm`
- <a id="/entities/Order/command/Pay"></a>`Pay`

**Commands by state:**

| State | `Confirm` | `Pay` |
| --- | --- | --- |
| `Draft` | → `Confirmed` (plain arrow; no row owed) | not allowed |
| `Confirmed` | not allowed | → `Paid` (plain arrow; no row owed) |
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

- `Confirm · Draft → Confirmed` · ○ Declared · no recorded evidence
- `Pay · Confirmed → Paid` · ○ Declared · no recorded evidence

**Final states:** `Paid`

**Never:**

- `Paid` never reaches `Draft` by one arrow — Payment cannot be undone

**Verified transitions:**

- **lifecycle** _[not run]_ — fulfills `SPEC-LIFE-001`
  - `Confirm(Order.Draft)` is { Status: OrderStatus.Confirmed } — inferred: `Confirm(Order.Draft): Order` _(assumed start)_
    - checks `result.Status`

## Trust

No trust entries.
