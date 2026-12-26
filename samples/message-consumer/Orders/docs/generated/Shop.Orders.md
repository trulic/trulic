# Module: Shop.Orders

## Scenarios

- one job for each state · `JobFor` · verified
- positive · `OrderId` · verified
- shortest address · `Email` · verified
- a paid order ships once · `Order` · verified

**Evidence in this build** · source `f0ec2c095480`

- **Build:** passed
- **Examples:** 10 passed ([JobFor](Shop.Orders.md#/declarations/function/4a6f62466f72) 3, [OrderId](Shop.Orders.md#/declarations/alias/4f726465724964) 2, [Email](Shop.Orders.md#/declarations/alias/456d61696c) 2, [Order](Shop.Orders.md#/declarations/entity/4f72646572) 3)
- **Forall claims:** none
- **Outcomes:** 9 of 9 with passing evidence (9 by examples: [OrderId](Shop.Orders.md#/declarations/alias/4f726465724964) 2, [Email](Shop.Orders.md#/declarations/alias/456d61696c) 2, [JobFor](Shop.Orders.md#/declarations/function/4a6f62466f72) 3, [Order](Shop.Orders.md#/declarations/entity/4f72646572) 2)
- **Mutations:** [7 variants](Shop.Orders.md#/evidence) · 7 detected
- **Trust:** none

## Verification work

- `Shop.Orders.Order` arguments · multi-step history · incomplete search. Distinct inputs 128 of 128, checked 128, excluded 0, lost 0. Evaluator calls 429. Evaluator only. Sources Boundary 128. Independent draws 0. Generator 4, seed withheld. Input details withheld.
- `Shop.Orders.JobFor` arguments · multi-step history · reached the input budget. Distinct inputs 872 of 872, checked 872, excluded 0, lost 0. Evaluator calls 872. Evaluator only. Sources Boundary 14, Draw 872. Independent draws 87. Generator 4, seed withheld.
- Exploration · questions 2, failures 0, unresolved 2.
- Inputs from the budget 1000. Evaluator calls 1301, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

## Functions

<a id="/declarations/function/4a6f62466f72"></a>

### `pure JobFor`(order: [Order](Shop.Orders.md#/declarations/entity/4f72646572)): [WarehouseJob](Shop.Orders.md#/declarations/enum/57617265686f7573654a6f62)

What the warehouse does when it saves an order.

**Rule:** cases of `order.Status`

| case | result | shown by |
|---|---|---|
| `Draft` | `WarehouseJob.ReserveStock` | ["one job for each state", row 1](Shop.Orders.md#/functions/JobFor/verify/1/row/1) |
| `Paid(_)` | `WarehouseJob.PackOrder` | ["one job for each state", row 2](Shop.Orders.md#/functions/JobFor/verify/1/row/2) |
| `Shipped { Reference: _, Parcel: _ }` | `WarehouseJob.CloseOrder` | ["one job for each state", row 3](Shop.Orders.md#/functions/JobFor/verify/1/row/3) |

**Verified behaviors:**

- **one job for each state** _[verified]_ — listed examples checked
  - <a id="/functions/JobFor/verify/1/row/1"></a>`Order.New` == WarehouseJob.ReserveStock _[verified]_ — returned a value
  - <a id="/functions/JobFor/verify/1/row/2"></a>`Order.Paid` == WarehouseJob.PackOrder _[verified]_ — returned a value
  - <a id="/functions/JobFor/verify/1/row/3"></a>`Order.Paid with { Status: Status.Shipped { Reference: "p-1", Parcel: "box-9" } }` == WarehouseJob.CloseOrder _[verified]_ — returned a value

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 3 variants · 3 by rows

- `WarehouseJob.ReserveStock -> WarehouseJob.PackOrder` (occurrence 1) caught by `Shop.Orders.JobFor` ["one job for each state", row 1](Shop.Orders.md#/functions/JobFor/verify/1/row/1)
- `WarehouseJob.PackOrder -> WarehouseJob.CloseOrder` (occurrence 1) caught by `Shop.Orders.JobFor` ["one job for each state", row 2](Shop.Orders.md#/functions/JobFor/verify/1/row/2)
- `WarehouseJob.CloseOrder -> WarehouseJob.ReserveStock` (occurrence 1) caught by `Shop.Orders.JobFor` ["one job for each state", row 3](Shop.Orders.md#/functions/JobFor/verify/1/row/3)

## Tags

| Tag | Propagates | Declares `redacts` |
|-----|:---------:|:----------------:|
| `@PII` | no | yes |

## Types

<a id="/declarations/alias/4f726465724964"></a>

### `OrderId`

**Base type:** `Integer`

**Constraints:**

- `value > 0` rejects `InvalidOrderId`

**Verified construction:**

- **positive** _[verified]_ — listed examples checked
  - `1` == 1 _[verified]_ — execution unknown
  - <a id="/types/OrderId/verify/1/row/2"></a>`0` rejects InvalidOrderId — inferred: `InvalidOrderId: ValidationError` _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 variants · 2 by rows

- `value > 0 -> true` (occurrence 1) caught by `check:Shop.Orders.OrderId` ["positive", row 2](Shop.Orders.md#/types/OrderId/verify/1/row/2)
- `> -> >=` (occurrence 1) caught by `check:Shop.Orders.OrderId` ["positive", row 2](Shop.Orders.md#/types/OrderId/verify/1/row/2)

<a id="/declarations/alias/456d61696c"></a>

### `Email`

**Base type:** `String`

**Constraints:**

- `value.Length > 5` rejects `InvalidEmail`

**Verified construction:**

- **shortest address** _[verified]_ — listed examples checked
  - `"a@b.se"` == "a@b.se" _[verified]_ — execution unknown
  - <a id="/types/Email/verify/1/row/2"></a>`"a@b.s"` rejects InvalidEmail — inferred: `InvalidEmail: ValidationError` _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 variants · 2 by rows

- `value.Length > 5 -> true` (occurrence 1) caught by `check:Shop.Orders.Email` ["shortest address", row 2](Shop.Orders.md#/types/Email/verify/1/row/2)
- `> -> >=` (occurrence 1) caught by `check:Shop.Orders.Email` ["shortest address", row 2](Shop.Orders.md#/types/Email/verify/1/row/2)

## Unions

<a id="/declarations/union/537461747573"></a>

### `Status`

- **`Draft`**
- **`Paid`(Reference: `String`)**
- **`Shipped`(Reference: `String`, Parcel: `String`)**

## Enums

<a id="/declarations/enum/57617265686f7573654a6f62"></a>

### `WarehouseJob`

| Member | Value | Wire string |
|---|---|---|
| `ReserveStock` | 0 | `ReserveStock` |
| `PackOrder` | 1 | `PackOrder` |
| `CloseOrder` | 2 | `CloseOrder` |

## Shapes

<a id="/declarations/shape/437573746f6d6572"></a>

### `Customer`

| Field | Type | Tags |
|-------|------|------|
| `Email` | [Email](Shop.Orders.md#/declarations/alias/456d61696c) | `@PII` |

## Entities

<a id="/declarations/entity/4f72646572"></a>

### `Order`

**Identity:** `Id`

| Field | Type |
|-------|------|
| `Id` | [OrderId](Shop.Orders.md#/declarations/alias/4f726465724964) |
| `Customer` | [Customer](Shop.Orders.md#/declarations/shape/437573746f6d6572) |
| `Status` | [Status](Shop.Orders.md#/declarations/union/537461747573) |

**Example `New`**

```trulic
Id: 7
Customer: Customer { Email: [redacted] }
Status: Status.Draft
```

**Example `Paid`** — Paid by the bank.

```trulic
Id: 7
Customer: Customer { Email: [redacted] }
Status: Status.Paid("p-1")
```

**Creation and restoration:**

- **Creation mode:** `init-state` (`init Draft`)
- **Create:** `Order.Create(...)` (supplies `Status = Draft`)
- **Create:** `Order.Parse(...)`, `Input<Order>`, and ordinary JSON accept omitted or explicit `Status: Draft` and reject other states or `null`
- **Restore:** `DomainRestorer.Restore<Order>(...)` and `JsonSerializer` with `restorer.CreateJsonOptions()`
- **Restore:** Requires a complete saved state; accepts any declared state passing current value checks (including unreachable states and types without `init`)
- **Host choice:** Host chooses creation (`Parse`, `Input<T>`, ordinary `JsonSerializer`) for new external input, or explicit persistence restoration (`DomainRestorer.Restore<T>` / `restorer.CreateJsonOptions()`) for saved state.
- **Reachable from creation:** `Draft`, `Paid`, `Shipped`
- **Restorable only (not reachable from creation):** _none_

**Action field effects:**

| Action | From | `Id` | `Customer` | `Status` |
| --- | --- | --- | --- | --- |
| `Pay` | `Draft` | preserved | preserved | changed |
| `Ship` | `Paid` | preserved | preserved | changed |

**State commands:**

- `Pay(reference: String)`
- `Ship(parcel: String)`

**Commands by state:**

| State | `Pay` | `Ship` |
| --- | --- | --- |
| `Draft` | → `Paid` \[["a paid order ships once", row 1](Shop.Orders.md#/entities/Order/verify/1/row/1)\] | not allowed |
| `Paid` | not allowed | `Paid(reference)` → `Shipped` \[["a paid order ships once", row 2](Shop.Orders.md#/entities/Order/verify/1/row/2)\] |
| `Shipped` | not allowed | not allowed |

**State transitions:**

```mermaid
flowchart LR
    Draft
    Paid
    Shipped
    __start((" "))
    __start --> Draft
    Draft -->|"Pay"| Paid
    Paid -->|"Ship from Paid(reference)"| Shipped
```

**Starts as:** `Draft`

**Final states:** `Shipped`

**Verified transitions:**

- **a paid order ships once** _[verified]_ — listed examples checked
  - <a id="/entities/Order/verify/1/row/1"></a>Step 1 · `Pay(Order.New, "p-1")` is { Status: Status.Paid("p-1") } — inferred: `Pay(Order.New, "p-1"): Order` _(starts in `init`)_ _[verified]_ — returned a value
    - checks `result.Status`
  - <a id="/entities/Order/verify/1/row/2"></a>Step 2 · `then Ship("box-9")` is { Status: Status.Shipped { Reference: "p-1", Parcel: "box-9" } } — inferred: `Ship("box-9"): Order` _[verified]_ — returned a value
    - checks `result.Status`
  - Step 3 · `then Ship("box-9")` rejects NotAllowed — inferred: `Ship("box-9"): Order`, `NotAllowed: ValidationError` _[verified]_ — rejected

**Evidence:**

- `Pay`: 1 outcomes · 1 by rows · CC 1; mutation: no variants
- `Ship`: 1 outcomes · 1 by rows · CC 1; mutation: no variants

<a id="/evidence"></a>

## Module evidence

**Evidence:** 9 outcomes · 9 by rows · CC 9

**Mutation:** 7 variants · 7 by rows

## Trust

No trust entries.

