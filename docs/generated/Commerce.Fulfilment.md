# Module: Commerce.Fulfilment

[Source file](../../examples/Fulfilment.trulic)

_Project: `examples`_

## Rationale

> A capture pays one order and starts one shipment. The payment and order have
> different identities so the history can detect a route that uses the wrong key.

## Scenarios

- a capture pays only its order and starts one shipment · `Payment` · verified

**Evidence in this build** · source `de2b5908e2fc`

- **Build:** passed
- **Examples:** 1 passed ([Payment](Commerce.Fulfilment.md#/declarations/entity/5061796d656e74) 1)
- **Claims about all inputs:** none
- **Outcomes:** 3 of 7 with passing evidence (3 by examples: [Payment](Commerce.Fulfilment.md#/declarations/entity/5061796d656e74) 1, [Order](Commerce.Fulfilment.md#/declarations/entity/4f72646572) 1, [Shipment](Commerce.Fulfilment.md#/declarations/entity/536869706d656e74) 1) · 4 plain, no example owed: [Order](Commerce.Fulfilment.md#/declarations/entity/4f72646572) 1, [Shipment](Commerce.Fulfilment.md#/declarations/entity/536869706d656e74) 3
- **Would we notice a change?** [5 changes](Commerce.Fulfilment.md#/evidence) · 5 detected
- **Assumptions and limits:** none listed in the trust report

## Unions

<a id="/declarations/union/5061796d656e744576656e74"></a>

### `PaymentEvent`

**Event** · [Commerce.Fulfilment.PaymentEvent.Captured](EVENT-FLOW.md) · Emitted by [Commerce.Fulfilment.Payment.Capture](Commerce.Fulfilment.md#/declarations/entity/5061796d656e74) · Handled by [Commerce.Fulfilment.Order](Commerce.Fulfilment.md#/declarations/entity/4f72646572) by `OrderId`

- **`Captured`(OrderId: `Integer`, PaymentId: `Integer`)**

<a id="/declarations/union/4f726465724576656e74"></a>

### `OrderEvent`

**Event** · [Commerce.Fulfilment.OrderEvent.Cancelled](EVENT-FLOW.md) · Host supplied · Handled by [Commerce.Fulfilment.Shipment](Commerce.Fulfilment.md#/declarations/entity/536869706d656e74) by `OrderId`

**Event** · [Commerce.Fulfilment.OrderEvent.Paid](EVENT-FLOW.md) · Emitted by [Commerce.Fulfilment.Order](Commerce.Fulfilment.md#/declarations/entity/4f72646572) · Handled by [Commerce.Fulfilment.Shipment](Commerce.Fulfilment.md#/declarations/entity/536869706d656e74) by `OrderId`

- **`Paid`(OrderId: `Integer`)**
- **`Cancelled`(OrderId: `Integer`)**

<a id="/declarations/union/5061795374617465"></a>

### `PayState`

- **`Authorized`**
- **`Captured`**

<a id="/declarations/union/4f726465725374617465"></a>

### `OrderState`

- **`Draft`**
- **`Paid`**

<a id="/declarations/union/536869705374617465"></a>

### `ShipState`

- **`Pending`**

## Entities

<a id="/declarations/entity/5061796d656e74"></a>

### `Payment`

**Event** · [Commerce.Fulfilment.PaymentEvent.Captured](EVENT-FLOW.md) · Handled by [Commerce.Fulfilment.Order](Commerce.Fulfilment.md#/declarations/entity/4f72646572) by `OrderId`

**Identity:** `Id`

| Field | Type |
|-------|------|
| `Id` | `Integer` |
| `OrderId` | `Integer` |
| `Status` | [PayState](Commerce.Fulfilment.md#/declarations/union/5061795374617465) |

**Example `Waiting`**

```trulic
Id: 2
OrderId: 1
Status: PayState.Authorized
```

**Creation and restoration:**

- **Creation mode:** `init-state` (`init Authorized`)
- **Create:** `Payment.Create(...)` (supplies `Status = Authorized`)
- **Create:** `Payment.Parse(...)`, `Input<Payment>`, and ordinary JSON accept omitted or explicit `Status: Authorized` and reject other states or `null`
- **Restore:** `DomainRestorer.Restore<Payment>(...)` and `JsonSerializer` with `restorer.CreateJsonOptions()`
- **Restore:** Requires a complete saved state; accepts any declared state passing current value checks (including unreachable states and types without `init`)
- **Host choice:** Host chooses creation (`Parse`, `Input<T>`, ordinary `JsonSerializer`) for new external input, or explicit persistence restoration (`DomainRestorer.Restore<T>` / `restorer.CreateJsonOptions()`) for saved state.
- **Reachable from creation:** `Authorized`, `Captured`
- **Restorable only (not reachable from creation):** _none_

**Action field effects:**

| Action | From | `Id` | `OrderId` | `Status` |
| --- | --- | --- | --- | --- |
| `Capture` | `Authorized` | preserved | preserved | changed |

**State commands:**

- <a id="/entities/Payment/command/Capture"></a>`Capture`

**Commands by state:**

| State | `Capture` |
| --- | --- |
| `Authorized` | → `Captured`, emits `PaymentEvent.Captured` \[["a capture pays only its order and starts one shipment", row 1](Commerce.Fulfilment.md#/entities/Payment/verify/1/row/1)\] |
| `Captured` | not allowed |

**State transitions:**

```mermaid
flowchart LR
    Authorized
    Captured
    __start((" "))
    __start --> Authorized
    Authorized -->|"Capture, emits PaymentEvent.Captured"| Captured
```

- `Capture · Authorized → Captured` · ✓ Verified transition · ◇ Explored transition

**States that can occur:**

Trulic took every command and fact from every start until no new state appeared. It visited 2 distinct states in 2 steps. No rule read `Payment.Id`, `Payment.OrderId` in these histories, so all values of each count as one.

| State | Shortest history |
| --- | --- |
| <a id="/entities/Payment/state/Authorized"></a>`Authorized` | At the start, `Payment.Waiting` |
| <a id="/entities/Payment/state/Captured"></a>`Captured` | After 1 step from `Payment.Waiting`: `Capture` |

**Starts as:** `Authorized`

**Final states:** `Captured`

**Verified transitions:**

- **a capture pays only its order and starts one shipment** _[verified]_ — listed examples checked
  - <a id="/entities/Payment/verify/1/row/1"></a>`Capture(Payment { Id: 2, OrderId: 1, Status: PayState.Authorized })` is { Status: PayState.Captured } emits [PaymentEvent.Captured { OrderId: 1, PaymentId: 2 }] — inferred: `Capture(Payment { Id: 2, OrderId: 1, Status: PayState.Authorized }): Payment` _(starts in `init`)_ _[verified]_ — returned a value
    - checks `result.Status`, `events` (count, order and cases), `events[0].OrderId`, `events[0].PaymentId`

**Evidence:**

- `Capture`: 1 outcome · 1 by rows · CC 1; mutation: 1 change · 1 caught by examples

- `Authorized => Captured -> Authorized => Authorized` (occurrence 1) caught by `Commerce.Fulfilment.Payment` ["a capture pays only its order and starts one shipment", row 1](Commerce.Fulfilment.md#/entities/Payment/verify/1/row/1)

<a id="/declarations/entity/4f72646572"></a>

### `Order`

**Event** · [Commerce.Fulfilment.OrderEvent.Paid](EVENT-FLOW.md) · Handled by [Commerce.Fulfilment.Shipment](Commerce.Fulfilment.md#/declarations/entity/536869706d656e74) by `OrderId`

**Event** · [Commerce.Fulfilment.PaymentEvent.Captured](EVENT-FLOW.md) · Emitted by [Commerce.Fulfilment.Payment.Capture](Commerce.Fulfilment.md#/declarations/entity/5061796d656e74)

**Identity:** `Id`

| Field | Type |
|-------|------|
| `Id` | `Integer` |
| `Status` | [OrderState](Commerce.Fulfilment.md#/declarations/union/4f726465725374617465) |

**Example `New`**

```trulic
Id: 1
Status: OrderState.Draft
```

**Creation and restoration:**

- **Creation mode:** `init-state` (`init Draft`)
- **Create:** `Order.Create(...)` (supplies `Status = Draft`)
- **Create:** `Order.Parse(...)`, `Input<Order>`, and ordinary JSON accept omitted or explicit `Status: Draft` and reject other states or `null`
- **Restore:** `DomainRestorer.Restore<Order>(...)` and `JsonSerializer` with `restorer.CreateJsonOptions()`
- **Restore:** Requires a complete saved state; accepts any declared state passing current value checks (including unreachable states and types without `init`)
- **Host choice:** Host chooses creation (`Parse`, `Input<T>`, ordinary `JsonSerializer`) for new external input, or explicit persistence restoration (`DomainRestorer.Restore<T>` / `restorer.CreateJsonOptions()`) for saved state.
- **Reachable from creation:** `Draft`, `Paid`
- **Restorable only (not reachable from creation):** _none_

**Action field effects:**

| Action | From | `Id` | `Status` |
| --- | --- | --- | --- |
| `PaymentEvent.Captured` | `Draft` | preserved | changed |
| `PaymentEvent.Captured` _(keeps status)_ | — | preserved | preserved |

**Built from:** `PaymentEvent by OrderId`

| Fact | Arrow |
|------|-------|
| `Captured` | `Draft => Paid emits OrderEvent.Paid` |
| `Captured` | `_ => unchanged` |

**State transitions:**

```mermaid
flowchart LR
    Draft
    Paid
    __start((" "))
    __start --> Draft
    Draft -->|"Captured, emits OrderEvent.Paid"| Paid
```

- `Captured · Draft → Paid` · ✓ Verified transition · ◇ Explored transition

**States that can occur:**

Trulic took every command and fact from every start until no new state appeared. It visited 2 distinct states in 2 steps. No rule read `Order.Id`, `PaymentEvent.Captured.OrderId`, `PaymentEvent.Captured.PaymentId` in these histories, so all values of each count as one.

| State | Shortest history |
| --- | --- |
| <a id="/entities/Order/state/Draft"></a>`Draft` | At the start, `Order.New` |
| <a id="/entities/Order/state/Paid"></a>`Paid` | After 1 step from `Order.New`: `PaymentEvent.Captured(0, 0)` |

**Starts as:** `Draft`

**Final states:** `Paid`

**Evidence:**

- `PaymentEvent` facts: 2 outcomes · 1 by rows · 1 without evidence (1 plain; no row owed) · CC 2; mutation: 2 changes · 2 caught by examples

- `Draft => Paid -> Draft => Draft` (occurrence 1) caught by `Commerce.Fulfilment.Payment` ["a capture pays only its order and starts one shipment", row 1](Commerce.Fulfilment.md#/entities/Payment/verify/1/row/1)
- `OrderEvent.Paid(Id) -> OrderEvent.Cancelled(Id)` (occurrence 1) caught by `Commerce.Fulfilment.Payment` ["a capture pays only its order and starts one shipment", row 1](Commerce.Fulfilment.md#/entities/Payment/verify/1/row/1)

<a id="/declarations/entity/536869706d656e74"></a>

### `Shipment`

**Event** · [Commerce.Fulfilment.OrderEvent.Cancelled](EVENT-FLOW.md) · Host supplied

**Event** · [Commerce.Fulfilment.OrderEvent.Paid](EVENT-FLOW.md) · Emitted by [Commerce.Fulfilment.Order](Commerce.Fulfilment.md#/declarations/entity/4f72646572)

**Identity:** `OrderId`

| Field | Type |
|-------|------|
| `OrderId` | `Integer` |
| `Status` | [ShipState](Commerce.Fulfilment.md#/declarations/union/536869705374617465) |

**Example `New`**

```trulic
OrderId: 1
Status: ShipState.Pending
```

**Creation and restoration:**

- **Creation mode:** `init-state` (`init Pending`)
- **Create:** `Shipment.Create(...)` (supplies `Status = Pending`)
- **Create:** `Shipment.Parse(...)`, `Input<Shipment>`, and ordinary JSON accept omitted or explicit `Status: Pending` and reject other states or `null`
- **Restore:** `DomainRestorer.Restore<Shipment>(...)` and `JsonSerializer` with `restorer.CreateJsonOptions()`
- **Restore:** Requires a complete saved state; accepts any declared state passing current value checks (including unreachable states and types without `init`)
- **Host choice:** Host chooses creation (`Parse`, `Input<T>`, ordinary `JsonSerializer`) for new external input, or explicit persistence restoration (`DomainRestorer.Restore<T>` / `restorer.CreateJsonOptions()`) for saved state.
- **Reachable from creation:** `Pending`
- **Restorable only (not reachable from creation):** _none_

**Action field effects:**

| Action | From | `OrderId` | `Status` |
| --- | --- | --- | --- |
| `OrderEvent.Paid` | `init` | preserved | changed |
| `OrderEvent.Paid` _(keeps status)_ | — | preserved | preserved |
| `OrderEvent.Cancelled` _(keeps status)_ | `init` | preserved | preserved |
| `OrderEvent.Cancelled` _(keeps status)_ | — | preserved | preserved |

**Built from:** `OrderEvent by OrderId`

| Fact | Arrow |
|------|-------|
| `Paid` | `init => Pending` |
| `Paid` | `_ => unchanged` |
| `Cancelled` | `init => unchanged` |
| `Cancelled` | `_ => unchanged` |

**State transitions:**

```mermaid
flowchart LR
    Pending
    __start((" "))
    __start --> Pending
    __start -->|"Paid"| Pending
```

- `Paid · init → Pending` · ✓ Verified transition

**States that can occur:**

Trulic took only some histories: it does not deliver a fact that creates its recipient.

| State | Shortest history |
| --- | --- |
| <a id="/entities/Shipment/state/Pending"></a>`Pending` | At the start, `Shipment.New` |

**Starts as:** `Pending`

**Final states:** `Pending`

**Evidence:**

- `OrderEvent` facts: 4 outcomes · 1 by rows · 3 without evidence (3 plain; no row owed) · CC 3; mutation: No changes tested

## Verification work

- `Commerce.Fulfilment.Shipment` arguments · multi-step history · incomplete search. Reason · depth 4 of 4, 47 steps, 0 rejections, 0 assertion checks, 0 missed outcomes not reached, longer histories unchecked, unsupported: facts for absent recipients. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 47. Evaluator only. Sources Boundary 17. Independent draws 0. Generator 5, seed withheld.
- `Commerce.Fulfilment.Payment` arguments · multi-step history · checked the full admitted domain. Reason · every history, 2 states, 2 steps, 0 missed outcomes not reached. Distinct inputs 1 of 16, checked 1, excluded 0, lost 0. Evaluator calls 5. Evaluator only. Sources Boundary 1. Independent draws 0. Generator 5, seed withheld.
- `Commerce.Fulfilment.Order` arguments · multi-step history · checked the full admitted domain. Reason · every history, 2 states, 2 steps, 0 missed outcomes not reached. Distinct inputs 1 of 16, checked 1, excluded 0, lost 0. Evaluator calls 5. Evaluator only. Sources Boundary 1. Independent draws 0. Generator 5, seed withheld.
- Exploration · questions 3, failures 0, unresolved 1.
- Inputs from the budget 19. Evaluator calls 57, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 7 outcomes · 3 by rows · 4 without evidence (4 plain; no row owed) · CC 6

**Mutation:** 5 changes · 4 caught by examples · 1 rejected by the compiler

## Trust

No trust entries.

