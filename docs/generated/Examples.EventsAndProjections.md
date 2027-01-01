# Module: Examples.EventsAndProjections

[Source file](../../examples/EventsAndProjections.trulic)

_Project: `examples`_

**Imports:** [Examples.Core](Examples.Core.md) { ApplyDiscount, Billable }, [Examples.Shared](Examples.Shared.md)

## Rationale

> This file groups event emission and projection patterns in one compact,
> end-to-end example. It demonstrates write-side events and read-side
> aggregation without attempting exhaustive coverage.
> 
> It also demonstrates cross-module trait polymorphism: Order implements
> Examples.Core's Billable trait, so Core's trait-typed functions accept
> it directly.

## Scenarios

- 10% off a draft order · `DiscountedTotal` · verified
- Submit emits OrderSubmitted · `SubmitOrder` · verified
- Submitting an order that is not a draft is refused · `SubmitOrder` · verified
- a submission counts as activity · `CustomerDashboard` · verified
- counts submissions and accumulates payments · `CustomerDashboard` · verified
- accumulates captures made after submission · `PaymentLedger` · verified
- a capture before submission aborts the replay; the later submission never rescues it · `PaymentLedger` · verified

**Evidence in this build** · source `c4d4bd6c87c9`

- **Build:** passed
- **Examples:** 7 passed ([DiscountedTotal](Examples.EventsAndProjections.md#/declarations/function/446973636f756e746564546f74616c) 1, [SubmitOrder](Examples.EventsAndProjections.md#/declarations/function/5375626d69744f72646572) 2, [CustomerDashboard](Examples.EventsAndProjections.md#/declarations/shape/437573746f6d657244617368626f617264) 2, [PaymentLedger](Examples.EventsAndProjections.md#/declarations/shape/5061796d656e744c6564676572) 2)
- **Claims about all inputs:** none
- **Outcomes:** 8 of 10 with passing evidence (8 by examples: [SubmitOrder](Examples.EventsAndProjections.md#/declarations/function/5375626d69744f72646572) 2, [CustomerDashboard](Examples.EventsAndProjections.md#/declarations/shape/437573746f6d657244617368626f617264) 2, [PaymentLedger](Examples.EventsAndProjections.md#/declarations/shape/5061796d656e744c6564676572) 4) · 2 plain, no example owed: [CustomerDashboard](Examples.EventsAndProjections.md#/declarations/shape/437573746f6d657244617368626f617264) 1, [PaymentLedger](Examples.EventsAndProjections.md#/declarations/shape/5061796d656e744c6564676572) 1
- **Would we notice a change?** [16 changes](Examples.EventsAndProjections.md#/evidence) · 16 detected
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/446973636f756e746564546f74616c"></a>

### `pure DiscountedTotal`(order: [Order](Examples.EventsAndProjections.md#/declarations/shape/4f72646572), rate: [Rate](Examples.Shared.md#/declarations/alias/52617465)): [Money](Examples.Shared.md#/declarations/alias/4d6f6e6579)

Cross-module trait polymorphism: Order satisfies Billable (declared in
Examples.Core), so Core's ApplyDiscount accepts it as-is.

**Rule:** `ApplyDiscount(order, rate)`

**Calls:** [Examples.Core.ApplyDiscount](Examples.Core.md#/declarations/function/4170706c79446973636f756e74)

**Verified behaviors:**

- **10% off a draft order** _[verified]_ — listed examples checked
  - <a id="/functions/DiscountedTotal/verify/1/row/1"></a>`(Order.Draft, 0.10)` == 108.00 _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** No changes tested

<a id="/declarations/function/5375626d69744f72646572"></a>

### `contextual SubmitOrder`(order: [Order](Examples.EventsAndProjections.md#/declarations/shape/4f72646572)): [Order](Examples.EventsAndProjections.md#/declarations/shape/4f72646572)

**Rejects:** [OrderError](Examples.EventsAndProjections.md#/declarations/error/4f726465724572726f72)

**Uses capabilities:** `Moment`

**Rule:** cases of `order.Status`

| case | result | shown by |
|---|---|---|
| `Draft` | `{ emit OrderEvent.OrderSubmitted { OrderId: order.Id, CustomerId: order.CustomerId, At: Moment }; return order with { Status: OrderStatus.Submitted } }` | ["Submit emits OrderSubmitted", row 1](Examples.EventsAndProjections.md#/functions/SubmitOrder/verify/1/row/1) |
| `_` | `reject OrderError.InvalidStateTransition { From: "NonDraft", To: "Submitted" }` | ["Submitting an order that is not a draft is refused", row 1](Examples.EventsAndProjections.md#/functions/SubmitOrder/verify/2/row/1) |

**Event** · [Examples.EventsAndProjections.OrderEvent.OrderSubmitted](EVENT-FLOW.md) · Handled by [Examples.EventsAndProjections.CustomerDashboard](Examples.EventsAndProjections.md#/declarations/shape/437573746f6d657244617368626f617264), [Examples.EventsAndProjections.PaymentLedger](Examples.EventsAndProjections.md#/declarations/shape/5061796d656e744c6564676572)

**Verified behaviors:**

- **Submit emits OrderSubmitted** _[verified]_ — listed examples checked
  - <a id="/functions/SubmitOrder/verify/1/row/1"></a>`(Order.Draft, Moment: "2026-01-20T12:00:00Z")` == Order.Draft with { Status: OrderStatus.Submitted } emits [OrderEvent.OrderSubmitted { OrderId: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", CustomerId: "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", At: "2026-01-20T12:00:00Z" }] _[verified]_ — returned a value
    - checks `result.Id`, `result.CustomerId`, `result.Status`, `result.Total`, `events` (count, order and cases), `events[0].OrderId`, `events[0].CustomerId`, `events[0].At`
- **Submitting an order that is not a draft is refused** _[verified]_ — listed examples checked
  - <a id="/functions/SubmitOrder/verify/2/row/1"></a>`(Order.Submitted, Moment: "2026-01-20T12:00:00Z")` rejects OrderError.InvalidStateTransition _[verified]_ — rejected

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 3 changes · 2 caught by examples · 1 rejected by the compiler

- `Status: OrderStatus.Submitted -> (removed)` (occurrence 1) caught by `Examples.EventsAndProjections.SubmitOrder` ["Submit emits OrderSubmitted", row 1](Examples.EventsAndProjections.md#/functions/SubmitOrder/verify/1/row/1)
- `OrderStatus.Submitted -> OrderStatus.Paid` (occurrence 1) caught by `Examples.EventsAndProjections.SubmitOrder` ["Submit emits OrderSubmitted", row 1](Examples.EventsAndProjections.md#/functions/SubmitOrder/verify/1/row/1)

## Unions

<a id="/declarations/union/4f72646572537461747573"></a>

### `OrderStatus`

- **`Draft`**
- **`Submitted`**
- **`Paid`**

<a id="/declarations/union/4f726465724576656e74"></a>

### `OrderEvent`

**Event** · [Examples.EventsAndProjections.OrderEvent.InventoryReserved](EVENT-FLOW.md) · Host supplied · Handled by [Examples.EventsAndProjections.CustomerDashboard](Examples.EventsAndProjections.md#/declarations/shape/437573746f6d657244617368626f617264), [Examples.EventsAndProjections.PaymentLedger](Examples.EventsAndProjections.md#/declarations/shape/5061796d656e744c6564676572)

**Event** · [Examples.EventsAndProjections.OrderEvent.OrderSubmitted](EVENT-FLOW.md) · Emitted by [Examples.EventsAndProjections.SubmitOrder](Examples.EventsAndProjections.md#/declarations/function/5375626d69744f72646572) · Handled by [Examples.EventsAndProjections.CustomerDashboard](Examples.EventsAndProjections.md#/declarations/shape/437573746f6d657244617368626f617264), [Examples.EventsAndProjections.PaymentLedger](Examples.EventsAndProjections.md#/declarations/shape/5061796d656e744c6564676572)

**Event** · [Examples.EventsAndProjections.OrderEvent.PaymentCaptured](EVENT-FLOW.md) · Host supplied · Handled by [Examples.EventsAndProjections.CustomerDashboard](Examples.EventsAndProjections.md#/declarations/shape/437573746f6d657244617368626f617264), [Examples.EventsAndProjections.PaymentLedger](Examples.EventsAndProjections.md#/declarations/shape/5061796d656e744c6564676572)

- **`OrderSubmitted`(OrderId: `Uuid`, CustomerId: `Uuid`, At: `Instant`)**
- **`PaymentCaptured`(OrderId: `Uuid`, Amount: [Money](Examples.Shared.md#/declarations/alias/4d6f6e6579), At: `Instant`)**
- **`InventoryReserved`(Sku: `String`, Quantity: [Quantity](Examples.Shared.md#/declarations/alias/5175616e74697479))**

## Errors

<a id="/declarations/error/4f726465724572726f72"></a>

### `OrderError`

- **`InvalidStateTransition`(From: `String`, To: `String`)**

<a id="/declarations/error/4c65646765724572726f72"></a>

### `LedgerError`

- **`PaymentBeforeSubmission`(OrderId: `Uuid`)**

## Shapes

<a id="/declarations/shape/4f72646572"></a>

### `Order`

**Implements:** [Billable](Examples.Core.md#/declarations/trait/42696c6c61626c65)

| Field | Type |
|-------|------|
| `Id` | `Uuid` |
| `CustomerId` | `Uuid` |
| `Status` | [OrderStatus](Examples.EventsAndProjections.md#/declarations/union/4f72646572537461747573) |
| `Total` | [Money](Examples.Shared.md#/declarations/alias/4d6f6e6579) |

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

<a id="/declarations/shape/437573746f6d657244617368626f617264"></a>

### `CustomerDashboard`

**Event** · [Examples.EventsAndProjections.OrderEvent.InventoryReserved](EVENT-FLOW.md) · Host supplied

**Event** · [Examples.EventsAndProjections.OrderEvent.OrderSubmitted](EVENT-FLOW.md) · Emitted by [Examples.EventsAndProjections.SubmitOrder](Examples.EventsAndProjections.md#/declarations/function/5375626d69744f72646572)

**Event** · [Examples.EventsAndProjections.OrderEvent.PaymentCaptured](EVENT-FLOW.md) · Host supplied

| Field | Type |
|-------|------|
| `CustomerId` | `Uuid` |
| `OrdersSubmitted` | `Integer` |
| `TotalPaid` | [Money](Examples.Shared.md#/declarations/alias/4d6f6e6579) |
| `LastActivityAt` | `Option<Instant>` |

**Creation and restoration:**

- **Creation mode:** `seed`
- **Create:** `CustomerDashboardTransitions.Initial` (complete declared `init` seed; direct `Parse` / JSON creation returns `CreationNotAllowed`)
- **Restore:** `DomainRestorer.Restore<CustomerDashboard>(...)` and `JsonSerializer` with `restorer.CreateJsonOptions()`
- **Restore:** Requires a complete saved state; accepts any declared state passing current value checks (including unreachable states and types without `init`)
- **Host choice:** Host chooses creation (`Parse`, `Input<T>`, ordinary `JsonSerializer`) for new external input, or explicit persistence restoration (`DomainRestorer.Restore<T>` / `restorer.CreateJsonOptions()`) for saved state.

**Action field effects:**

| Action | From | `CustomerId` | `OrdersSubmitted` | `TotalPaid` | `LastActivityAt` |
| --- | --- | --- | --- | --- | --- |
| `OrderSubmitted` | `_` | changed | changed | preserved | changed |
| `PaymentCaptured` | `_` | preserved | preserved | changed | changed |
| `InventoryReserved` | `_` | preserved | preserved | preserved | preserved |

**Built from:** `OrderEvent`

**Initial record:** `CustomerId: Uuid.Empty`, `OrdersSubmitted: 0`, `TotalPaid: 0.00`, `LastActivityAt: None`

| Fact | Arrow |
|------|-------|
| `OrderSubmitted evt` | `_ => with { CustomerId: evt.CustomerId, OrdersSubmitted: OrdersSubmitted + 1, LastActivityAt: Some(evt.At) }` |
| `PaymentCaptured evt` | `_ => with { TotalPaid: TotalPaid + evt.Amount, LastActivityAt: Some(evt.At) }` |
| `InventoryReserved` | `_ => unchanged` |

**Verified transitions:**

- **a submission counts as activity** _[verified]_ — listed examples checked
  - <a id="/shapes/CustomerDashboard/verify/1/row/1"></a>`[OrderEvent.OrderSubmitted { OrderId: "11111111-1111-1111-1111-111111111111", CustomerId: "22222222-2222-2222-2222-222222222222", At: "2026-01-01T00:00:00Z" }]` is { LastActivityAt: Some("2026-01-01T00:00:00Z") } _(demonstrated sequence)_ _[verified]_ — execution unknown
    - checks `result.LastActivityAt`
- **counts submissions and accumulates payments** _[verified]_ — listed examples checked
  - <a id="/shapes/CustomerDashboard/verify/2/row/1"></a>`[OrderEvent.OrderSubmitted { OrderId: "11111111-1111-1111-1111-111111111111", CustomerId: "22222222-2222-2222-2222-222222222222", At: "2026-01-01T00:00:00Z" }, OrderEvent.PaymentCaptured { OrderId: "11111111-1111-1111-1111-111111111111", Amount: 20.00, At: "2026-01-02T00:00:00Z" }, OrderEvent.PaymentCaptured { OrderId: "11111111-1111-1111-1111-111111111111", Amount: 5.50, At: "2026-01-03T00:00:00Z" }]` is { CustomerId: "22222222-2222-2222-2222-222222222222", OrdersSubmitted: 1, TotalPaid: 25.50, LastActivityAt: Some("2026-01-03T00:00:00Z") } _(demonstrated sequence)_ _[verified]_ — execution unknown
    - checks `result.CustomerId`, `result.OrdersSubmitted`, `result.TotalPaid`, `result.LastActivityAt`

**Evidence:**

- `OrderEvent` facts: 3 outcomes · 2 by rows · 1 without evidence (1 plain; no row owed) · CC 1; mutation: 7 changes · 6 caught by examples · 1 rejected by the compiler

- `CustomerId: evt.CustomerId -> (removed)` (occurrence 1) caught by `Examples.EventsAndProjections.CustomerDashboard` ["counts submissions and accumulates payments", row 1](Examples.EventsAndProjections.md#/shapes/CustomerDashboard/verify/2/row/1)
- `OrdersSubmitted: OrdersSubmitted + 1 -> (removed)` (occurrence 1) caught by `Examples.EventsAndProjections.CustomerDashboard` ["counts submissions and accumulates payments", row 1](Examples.EventsAndProjections.md#/shapes/CustomerDashboard/verify/2/row/1)
- `+ -> -` (occurrence 1) caught by `Examples.EventsAndProjections.CustomerDashboard` ["counts submissions and accumulates payments", row 1](Examples.EventsAndProjections.md#/shapes/CustomerDashboard/verify/2/row/1)
- `LastActivityAt: Some(evt.At) -> (removed)` (occurrence 1) caught by `Examples.EventsAndProjections.CustomerDashboard` ["a submission counts as activity", row 1](Examples.EventsAndProjections.md#/shapes/CustomerDashboard/verify/1/row/1)
- `TotalPaid: TotalPaid + evt.Amount -> (removed)` (occurrence 1) caught by `Examples.EventsAndProjections.CustomerDashboard` ["counts submissions and accumulates payments", row 1](Examples.EventsAndProjections.md#/shapes/CustomerDashboard/verify/2/row/1)
- `LastActivityAt: Some(evt.At) -> (removed)` (occurrence 2) caught by `Examples.EventsAndProjections.CustomerDashboard` ["counts submissions and accumulates payments", row 1](Examples.EventsAndProjections.md#/shapes/CustomerDashboard/verify/2/row/1)

<a id="/declarations/shape/5061796d656e744c6564676572"></a>

### `PaymentLedger`

**Event** · [Examples.EventsAndProjections.OrderEvent.InventoryReserved](EVENT-FLOW.md) · Host supplied

**Event** · [Examples.EventsAndProjections.OrderEvent.OrderSubmitted](EVENT-FLOW.md) · Emitted by [Examples.EventsAndProjections.SubmitOrder](Examples.EventsAndProjections.md#/declarations/function/5375626d69744f72646572)

**Event** · [Examples.EventsAndProjections.OrderEvent.PaymentCaptured](EVENT-FLOW.md) · Host supplied

| Field | Type |
|-------|------|
| `Submitted` | `Boolean` |
| `Received` | [Money](Examples.Shared.md#/declarations/alias/4d6f6e6579) |

**Creation and restoration:**

- **Creation mode:** `seed`
- **Create:** `PaymentLedgerTransitions.Initial` (complete declared `init` seed; direct `Parse` / JSON creation returns `CreationNotAllowed`)
- **Restore:** `DomainRestorer.Restore<PaymentLedger>(...)` and `JsonSerializer` with `restorer.CreateJsonOptions()`
- **Restore:** Requires a complete saved state; accepts any declared state passing current value checks (including unreachable states and types without `init`)
- **Host choice:** Host chooses creation (`Parse`, `Input<T>`, ordinary `JsonSerializer`) for new external input, or explicit persistence restoration (`DomainRestorer.Restore<T>` / `restorer.CreateJsonOptions()`) for saved state.

**Action field effects:**

| Action | From | `Submitted` | `Received` |
| --- | --- | --- | --- |
| `OrderSubmitted` | `_` | changed | preserved |
| `PaymentCaptured` | `_` | preserved | changed |
| `InventoryReserved` | `_` | preserved | preserved |

**Built from:** `OrderEvent` (rejects `LedgerError`)

**Initial record:** `Submitted: false`, `Received: 0.00`

| Fact | Arrow |
|------|-------|
| `OrderSubmitted` | `_ => with { Submitted: true }` |
| `PaymentCaptured evt` | `_ => with { Received: Received + evt.Amount }` `check Submitted rejects LedgerError.PaymentBeforeSubmission { OrderId: evt.OrderId }` |
| `InventoryReserved` | `_ => unchanged` |

**Verified transitions:**

- **accumulates captures made after submission** _[verified]_ — listed examples checked
  - <a id="/shapes/PaymentLedger/verify/1/row/1"></a>`[OrderEvent.OrderSubmitted { OrderId: "11111111-1111-1111-1111-111111111111", CustomerId: "22222222-2222-2222-2222-222222222222", At: "2026-01-01T00:00:00Z" }, OrderEvent.PaymentCaptured { OrderId: "11111111-1111-1111-1111-111111111111", Amount: 12.50, At: "2026-01-02T00:00:00Z" }]` is { Received: 12.50 } _(demonstrated sequence)_ _[verified]_ — execution unknown
    - checks `result.Received`
- **a capture before submission aborts the replay; the later submission never rescues it** _[verified]_ — listed examples checked
  - <a id="/shapes/PaymentLedger/verify/2/row/1"></a>`[OrderEvent.PaymentCaptured { OrderId: "11111111-1111-1111-1111-111111111111", Amount: 12.50, At: "2026-01-02T00:00:00Z" }, OrderEvent.OrderSubmitted { OrderId: "11111111-1111-1111-1111-111111111111", CustomerId: "22222222-2222-2222-2222-222222222222", At: "2026-01-03T00:00:00Z" }]` rejects LedgerError.PaymentBeforeSubmission _(demonstrated sequence)_ _[verified]_ — execution unknown

**Evidence:**

- `OrderEvent` facts: 5 outcomes · 4 by rows · 1 without evidence (1 plain; no row owed) · CC 2; mutation: 6 changes · 5 caught by examples · 1 rejected by the compiler

- `false -> true` (occurrence 1) caught by `Examples.EventsAndProjections.PaymentLedger` ["a capture before submission aborts the replay; the later submission never rescues it", row 1](Examples.EventsAndProjections.md#/shapes/PaymentLedger/verify/2/row/1)
- `Submitted: true -> (removed)` (occurrence 1) caught by `Examples.EventsAndProjections.PaymentLedger` ["accumulates captures made after submission", row 1](Examples.EventsAndProjections.md#/shapes/PaymentLedger/verify/1/row/1)
- `true -> false` (occurrence 1) caught by `Examples.EventsAndProjections.PaymentLedger` ["accumulates captures made after submission", row 1](Examples.EventsAndProjections.md#/shapes/PaymentLedger/verify/1/row/1)
- `Received: Received + evt.Amount -> (removed)` (occurrence 1) caught by `Examples.EventsAndProjections.PaymentLedger` ["accumulates captures made after submission", row 1](Examples.EventsAndProjections.md#/shapes/PaymentLedger/verify/1/row/1)
- `Submitted -> true` (occurrence 1) caught by `Examples.EventsAndProjections.PaymentLedger` ["a capture before submission aborts the replay; the later submission never rescues it", row 1](Examples.EventsAndProjections.md#/shapes/PaymentLedger/verify/2/row/1)

## Verification work

- `Examples.EventsAndProjections.CustomerDashboard` arguments · multi-step history · reached the input budget. Reason · depth 4 of 4, 47 steps, 0 rejections, 0 assertion checks, 0 missed outcomes not reached, longer histories unchecked. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 47. Evaluator only. Sources Boundary 17. Independent draws 0. Generator 5, seed withheld.
- `Examples.EventsAndProjections.PaymentLedger` arguments · multi-step history · reached the input budget. Reason · depth 4 of 4, 47 steps, 0 rejections, 0 assertion checks, 0 missed outcomes not reached, longer histories unchecked. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 47. Evaluator only. Sources Boundary 17. Independent draws 0. Generator 5, seed withheld.
- `Examples.EventsAndProjections.DiscountedTotal` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 1, Boundary 15, Draw 1. Independent draws 1. Generator 5, seed withheld.
- `Examples.EventsAndProjections.SubmitOrder` arguments · search unavailable. Reason · the rule emits events. Distinct inputs 0 of 0, checked 0, excluded 0, lost 0. Evaluator calls 0. Evaluator only. Independent draws 0. Generator 5, seed withheld.
- Exploration · questions 4, failures 0, unresolved 4, of which 1 checked no input.
- Inputs from the budget 51. Evaluator calls 111, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 10 outcomes · 8 by rows · 2 without evidence (2 plain; no row owed) · CC 6

**Mutation:** 16 changes · 13 caught by examples · 3 rejected by the compiler

## Trust

No trust entries.

