# Module: Commerce.Orders

[Source file](../../examples/Orders.trulic)

_Project: `examples`_

## Rationale

> An order's amount due is its total less a discount, and an unpaid draft
> is overdue once the supplied clock passes its due date.

## Guarantees

- no discount leaves the total unchanged · `AmountDue` · proven

## Scenarios

- discount applies to the total · `AmountDue` · verified
- overdue is judged against the supplied clock · `IsOverdue` · verified
- zero is money · `Money` · verified
- a rate is a share of the whole · `Rate` · verified
- lifecycle · `Order` · verified

**Evidence in this build** · source `ce2af32e5d02`

- **Build:** passed
- **Examples:** 19 passed ([AmountDue](Commerce.Orders.md#/declarations/function/416d6f756e74447565) 2, [IsOverdue](Commerce.Orders.md#/declarations/function/49734f766572647565) 4, [Money](Commerce.Orders.md#/declarations/alias/4d6f6e6579) 2, [Rate](Commerce.Orders.md#/declarations/alias/52617465) 3, [Order](Commerce.Orders.md#/declarations/entity/4f72646572) 8)
- **Claims about all inputs:** 1 proven: [AmountDue “no discount leaves the total unchanged”](Commerce.Orders.md#/functions/AmountDue/forall/1) `forall (order)`
- **Outcomes:** 11 of 11 with passing evidence (11 by examples: [Money](Commerce.Orders.md#/declarations/alias/4d6f6e6579) 2, [Rate](Commerce.Orders.md#/declarations/alias/52617465) 4, [Order](Commerce.Orders.md#/declarations/entity/4f72646572) 5)
- **Would we notice a change?** [18 changes](Commerce.Orders.md#/evidence) · 18 detected
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/416d6f756e74447565"></a>

### `pure AmountDue`(order: [Order](Commerce.Orders.md#/declarations/entity/4f72646572), discount: [Rate](Commerce.Orders.md#/declarations/alias/52617465)): [Money](Commerce.Orders.md#/declarations/alias/4d6f6e6579)

**Rule:** `order.Total * (1.0 - discount)`

**Verified behaviors:**

- **discount applies to the total** _[verified]_ — listed examples checked
  - <a id="/functions/AmountDue/verify/1/row/1"></a>`(Order.Draft, 0.10)` == 18.00 _[verified]_ — returned a value
  - `(Order.Draft, 0.00)` == 20.00 _[verified]_ — returned a value

**Claims about all inputs:**

- <a id="/functions/AmountDue/forall/1"></a>**no discount leaves the total unchanged** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (order)`
  - `(order, 0.0)` == order.Total — inferred: `order: Order`, `order.Total: Money`

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 2 changes · 1 caught by examples · 1 rejected by the compiler

- `- -> +` (occurrence 1) caught by `Commerce.Orders.AmountDue` ["discount applies to the total", row 1](Commerce.Orders.md#/functions/AmountDue/verify/1/row/1), `Commerce.Orders.Order` ["lifecycle", row 5](Commerce.Orders.md#/entities/Order/verify/1/row/5)

<a id="/declarations/function/49734f766572647565"></a>

### `contextual IsOverdue`(order: [Order](Commerce.Orders.md#/declarations/entity/4f72646572)): `Boolean`

**Uses capabilities:** `Moment`

**Rule:** `order.Status == OrderStatus.Draft && Moment > order.DueAt`

**Verified behaviors:**

- **overdue is judged against the supplied clock** _[verified]_ — listed examples checked
  - <a id="/functions/IsOverdue/verify/1/row/1"></a>`(Order.Draft, Moment: "2026-03-02T00:00:00Z")` == true _[verified]_ — returned a value
  - <a id="/functions/IsOverdue/verify/1/row/2"></a>`(Order.Draft, Moment: "2026-03-01T00:00:00Z")` == false _[verified]_ — returned a value
  - <a id="/functions/IsOverdue/verify/1/row/3"></a>`(Order.Draft, Moment: "2026-02-01T00:00:00Z")` == false _[verified]_ — returned a value
  - <a id="/functions/IsOverdue/verify/1/row/4"></a>`(Order.Draft with { Status: OrderStatus.Paid }, Moment: "2026-03-02T00:00:00Z")` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 4 changes · 4 caught by examples

- `&& -> ||` (occurrence 1) caught by `Commerce.Orders.IsOverdue` ["overdue is judged against the supplied clock", row 2](Commerce.Orders.md#/functions/IsOverdue/verify/1/row/2), `Commerce.Orders.IsOverdue` ["overdue is judged against the supplied clock", row 3](Commerce.Orders.md#/functions/IsOverdue/verify/1/row/3), `Commerce.Orders.IsOverdue` ["overdue is judged against the supplied clock", row 4](Commerce.Orders.md#/functions/IsOverdue/verify/1/row/4), `Commerce.Orders.Order` ["lifecycle", row 4](Commerce.Orders.md#/entities/Order/verify/1/row/4)
- `== -> !=` (occurrence 1) caught by `Commerce.Orders.IsOverdue` ["overdue is judged against the supplied clock", row 1](Commerce.Orders.md#/functions/IsOverdue/verify/1/row/1), `Commerce.Orders.IsOverdue` ["overdue is judged against the supplied clock", row 4](Commerce.Orders.md#/functions/IsOverdue/verify/1/row/4), `Commerce.Orders.Order` ["lifecycle", row 4](Commerce.Orders.md#/entities/Order/verify/1/row/4)
- `OrderStatus.Draft -> OrderStatus.Paid` (occurrence 1) caught by `Commerce.Orders.IsOverdue` ["overdue is judged against the supplied clock", row 1](Commerce.Orders.md#/functions/IsOverdue/verify/1/row/1), `Commerce.Orders.IsOverdue` ["overdue is judged against the supplied clock", row 4](Commerce.Orders.md#/functions/IsOverdue/verify/1/row/4), `Commerce.Orders.Order` ["lifecycle", row 4](Commerce.Orders.md#/entities/Order/verify/1/row/4)
- `> -> >=` (occurrence 1) caught by `Commerce.Orders.IsOverdue` ["overdue is judged against the supplied clock", row 2](Commerce.Orders.md#/functions/IsOverdue/verify/1/row/2)

## Types

<a id="/declarations/alias/4d6f6e6579"></a>

### `Money`

**Base type:** `Rational`

**Constraints:**

- `value >= 0.0` rejects `OrderError.InvalidMoney`

**Verified construction:**

- **zero is money** _[verified]_ — listed examples checked
  - <a id="/types/Money/verify/1/row/1"></a>`-0.01` rejects OrderError.InvalidMoney _[verified]_ — execution unknown
  - `0.00` == 0.00 _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 3 changes · 1 caught by examples · 2 rejected by the compiler

- `value >= 0.0 -> true` (occurrence 1) caught by `check:Commerce.Orders.Money` ["zero is money", row 1](Commerce.Orders.md#/types/Money/verify/1/row/1)

<a id="/declarations/alias/52617465"></a>

### `Rate`

**Base type:** `Decimal`

**Constraints:**

- `value >= 0.0 && value <= 1.0` rejects `OrderError.InvalidRate`

**Verified construction:**

- **a rate is a share of the whole** _[verified]_ — listed examples checked
  - <a id="/types/Rate/verify/1/row/1"></a>`-0.01` rejects OrderError.InvalidRate _[verified]_ — execution unknown
  - `1.01` rejects OrderError.InvalidRate _[verified]_ — execution unknown
  - `1.00` == 1.00 _[verified]_ — execution unknown

**Evidence:**

- checks: 4 outcomes · 4 by rows · CC 3; mutation: 6 changes · 1 caught by examples · 1 caused runtime errors · 4 rejected by the compiler

- `value >= 0.0 && value <= 1.0 -> value <= 1.0` (occurrence 1) caught by `check:Commerce.Orders.Rate` ["a rate is a share of the whole", row 1](Commerce.Orders.md#/types/Rate/verify/1/row/1)

## Unions

<a id="/declarations/union/4f72646572537461747573"></a>

### `OrderStatus`

- **`Draft`**
- **`Paid`**
- **`Shipped`**
- **`Cancelled`(Reason: `String`)**

## Errors

<a id="/declarations/error/4f726465724572726f72"></a>

### `OrderError`

- **`InvalidMoney`**
- **`InvalidRate`**
- **`InvalidPayment`(Expected: [Money](Commerce.Orders.md#/declarations/alias/4d6f6e6579), Received: [Money](Commerce.Orders.md#/declarations/alias/4d6f6e6579))**

## Entities

<a id="/declarations/entity/4f72646572"></a>

### `Order`

**Identity:** `Id`

| Field | Type |
|-------|------|
| `Id` | `Uuid` |
| `Total` | [Money](Commerce.Orders.md#/declarations/alias/4d6f6e6579) |
| `DueAt` | `Instant` |
| `Status` | [OrderStatus](Commerce.Orders.md#/declarations/union/4f72646572537461747573) |

**Example `Draft`**

```trulic
Id: "11111111-1111-1111-1111-111111111111"
Total: 20.00
DueAt: "2026-03-01T00:00:00Z"
Status: OrderStatus.Draft
```

**Creation and restoration:**

- **Creation mode:** `init-state` (`init Draft`)
- **Create:** `Order.Create(...)` (supplies `Status = Draft`)
- **Create:** `Order.Parse(...)`, `Input<Order>`, and ordinary JSON accept omitted or explicit `Status: Draft` and reject other states or `null`
- **Restore:** `DomainRestorer.Restore<Order>(...)` and `JsonSerializer` with `restorer.CreateJsonOptions()`
- **Restore:** Requires a complete saved state; accepts any declared state passing current value checks (including unreachable states and types without `init`)
- **Host choice:** Host chooses creation (`Parse`, `Input<T>`, ordinary `JsonSerializer`) for new external input, or explicit persistence restoration (`DomainRestorer.Restore<T>` / `restorer.CreateJsonOptions()`) for saved state.
- **Reachable from creation:** `Draft`, `Paid`, `Shipped`, `Cancelled`
- **Restorable only (not reachable from creation):** _none_

**Action field effects:**

| Action | From | `Id` | `Total` | `DueAt` | `Status` |
| --- | --- | --- | --- | --- | --- |
| `Pay` | `Draft` | preserved | preserved | preserved | changed |
| `Ship` | `Paid` | preserved | preserved | preserved | changed |
| `Cancel` | `Draft`, `Paid` | preserved | preserved | preserved | changed |

**State commands:**

- <a id="/entities/Order/command/Pay"></a>`Pay(amount: Money)`
- <a id="/entities/Order/command/Ship"></a>`Ship`
- <a id="/entities/Order/command/Cancel"></a>`Cancel(reason: String)`

**Commands by state:**

| State | `Pay` | `Ship` | `Cancel` |
| --- | --- | --- | --- |
| `Draft` | → `Paid` `check amount == Total rejects OrderError.InvalidPayment { Expected: Total, Received: amount }` \[["lifecycle", row 1](Commerce.Orders.md#/entities/Order/verify/1/row/1), ["lifecycle", row 2](Commerce.Orders.md#/entities/Order/verify/1/row/2), ["lifecycle", row 3](Commerce.Orders.md#/entities/Order/verify/1/row/3)\] | not allowed | → `Cancelled` \[["lifecycle", row 8](Commerce.Orders.md#/entities/Order/verify/1/row/8)\] |
| `Paid` | not allowed | → `Shipped` (plain arrow; no row owed) \[["lifecycle", row 6](Commerce.Orders.md#/entities/Order/verify/1/row/6)\] | → `Cancelled` |
| `Shipped` | not allowed | not allowed | not allowed |
| `Cancelled` | not allowed | not allowed | not allowed |

**State transitions:**

```mermaid
flowchart LR
    Draft
    Paid
    Shipped
    Cancelled
    __start((" "))
    __start --> Draft
    Draft -->|"Pay"| Paid
    Paid -->|"Ship"| Shipped
    Draft -->|"Cancel"| Cancelled
    Paid -->|"Cancel"| Cancelled
    Shipped -.->|"never, by any route: A shipped order cannot return to draft"| Draft
    linkStyle 5 stroke:red,stroke-dasharray:5 5
```

- `Pay · Draft → Paid` · ✓ Verified transition · ↩ Verified rejection · ◇ Explored transition · ⤺ Explored rejection
- `Ship · Paid → Shipped` · ✓ Verified transition · ◇ Explored transition
- `Cancel · Draft → Cancelled` · ✓ Verified transition · ◇ Explored transition
- `Cancel · Paid → Cancelled` · ◇ Explored transition

**States that can occur:**

Trulic took only some histories: a rule reads `Pay.amount`, which has too many values to list.

| State | Shortest history |
| --- | --- |
| <a id="/entities/Order/state/Draft"></a>`Draft` | At the start, `Order.Draft` |
| <a id="/entities/Order/state/Paid"></a>`Paid` | After 1 step from `Order.Draft`: `Pay(20)` |
| <a id="/entities/Order/state/Shipped"></a>`Shipped` | After 2 steps from `Order.Draft`: `Pay(20)` → `Ship` |
| <a id="/entities/Order/state/Cancelled"></a>`Cancelled` | After 1 step from `Order.Draft`: `Cancel("")` |

**Starts as:** `Draft`

**Final states:** `Shipped`, `Cancelled`

**Never:**

- `Shipped` never reaches `Draft`, by any route — A shipped order cannot return to draft

**Verified transitions:**

- **lifecycle** _[verified]_ — listed examples checked
  - <a id="/entities/Order/verify/1/row/1"></a>`Pay(Order.Draft, 20.00)` is { Status: OrderStatus.Paid } — inferred: `Pay(Order.Draft, 20.00): Order` _(starts in `init`)_ _[verified]_ — returned a value
    - checks `result.Status`
  - <a id="/entities/Order/verify/1/row/2"></a>Step 1 · `Pay(Order.Draft, 19.99)` rejects OrderError.InvalidPayment — inferred: `Pay(Order.Draft, 19.99): Order` _(starts in `init`)_ _[verified]_ — rejected
    - `Before Draft · After Draft · InvalidPayment { Expected: 20, Received: 1999/100 }`
  - <a id="/entities/Order/verify/1/row/3"></a>Step 2 · `then Pay(20.00)` is { Status: OrderStatus.Paid } — inferred: `Pay(20.00): Order` _[verified]_ — returned a value
    - `Before Draft · After Paid · Status = Paid`
    - checks `result.Status`
  - <a id="/entities/Order/verify/1/row/4"></a>Step 3 · `and IsOverdue(Moment: "2026-03-02T00:00:00Z")` == false _[verified]_ — returned a value
    - `Before Paid · After Paid · false`
  - <a id="/entities/Order/verify/1/row/5"></a>Step 4 · `and AmountDue(0.10)` == 18.00 _[verified]_ — returned a value
    - `Before Paid · After Paid · 18`
  - <a id="/entities/Order/verify/1/row/6"></a>Step 5 · `then Ship()` is { Status: OrderStatus.Shipped } — inferred: `Ship(): Order` _[verified]_ — returned a value
    - `Before Paid · After Shipped · Status = Shipped`
    - checks `result.Status`
  - `Ship(Order.Draft)` is not allowed on `Order.Draft` _(starts in `init`)_ _[verified]_ — rejected
  - <a id="/entities/Order/verify/1/row/8"></a>`Cancel(Order.Draft, "customer request")` is { Status: OrderStatus.Cancelled { Reason: "customer request" } } — inferred: `Cancel(Order.Draft, "customer request"): Order` _(starts in `init`)_ _[verified]_ — returned a value
    - checks `result.Status`

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/entity/4f72646572/questions/B24F3F5C6ADBDE64A06E6658B80CE8D691DD7DEE780D073F93224DCB6B27B844"></a>**Should Pay accept 20.01 on Order.Draft when Total is 20.00?**
  `Pay(Order.Draft, 20.01)` rejected with `OrderError.InvalidPayment`. Based on ["lifecycle", row 1](Commerce.Orders.md#/entities/Order/verify/1/row/1).
- <a id="/declarations/entity/4f72646572/questions/D815317AB709DA5D3BF4E8FD4CFD6A5F854AE30CE656B1E907946730CAF51D4F"></a>**Should Pay accept 0.00 on Order.Draft when Total is 20.00?**
  `Pay(Order.Draft, 0.00)` rejected with `OrderError.InvalidPayment`. Based on ["lifecycle", row 1](Commerce.Orders.md#/entities/Order/verify/1/row/1).
- <a id="/declarations/entity/4f72646572/questions/259FD36EBEA32F17ABEE65D426B5198A707A04D210E29FA0AA192EF49ACCD998"></a>**Should Pay accept 0.01 on Order.Draft when Total is 20.00?**
  `Pay(Order.Draft, 0.01)` rejected with `OrderError.InvalidPayment`. Based on ["lifecycle", row 1](Commerce.Orders.md#/entities/Order/verify/1/row/1).

**Evidence:**

- `Pay`: 3 outcomes · 3 by rows · CC 2; mutation: 3 changes · 3 caught by examples
- `Ship`: 1 outcome · 1 by rows · CC 1; mutation: No changes tested
- `Cancel`: 1 outcome · 1 by rows · CC 1; mutation: No changes tested

- `Draft => Paid -> Draft => Shipped` (occurrence 1) caught by `Commerce.Orders.Order` ["lifecycle", row 1](Commerce.Orders.md#/entities/Order/verify/1/row/1), `Commerce.Orders.Order` ["lifecycle", row 3](Commerce.Orders.md#/entities/Order/verify/1/row/3), `Commerce.Orders.Order` ["lifecycle", row 6](Commerce.Orders.md#/entities/Order/verify/1/row/6)
- `amount == Total -> true` (occurrence 1) caught by `Commerce.Orders.Order` ["lifecycle", row 2](Commerce.Orders.md#/entities/Order/verify/1/row/2)
- `== -> !=` (occurrence 1) caught by `Commerce.Orders.Order` ["lifecycle", row 1](Commerce.Orders.md#/entities/Order/verify/1/row/1), `Commerce.Orders.Order` ["lifecycle", row 2](Commerce.Orders.md#/entities/Order/verify/1/row/2)

## Verification work

- `Commerce.Orders.AmountDue` at 82:3 · proven. Independent check confirms the solver result on the inputs it checked. The evaluator confirmed a solver input for assertion 1.
- `Commerce.Orders.Order` arguments · multi-step history · reached the input budget. Reason · depth 3 of 4, 55 steps, 17 rejections, 0 assertion checks, 0 missed outcomes not reached, longer histories unchecked. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 55. Evaluator only. Sources Boundary 17. Independent draws 0. Generator 5, seed withheld.
- `Commerce.Orders.AmountDue` arguments · multi-step history · reached the input budget. Distinct inputs 29 of 29, checked 29, excluded 0, lost 0. Evaluator calls 29. Evaluator only. Sources Example 2, Boundary 23, Draw 5. Independent draws 2. Generator 5, seed withheld.
- `Commerce.Orders.IsOverdue` arguments · multi-step history · reached the input budget. Distinct inputs 29 of 29, checked 29, excluded 0, lost 0. Evaluator calls 29. Evaluator only. Sources Example 4, Boundary 23, Draw 2. Independent draws 2. Generator 5, seed withheld.
- `Commerce.Orders.AmountDue` claim at 82:3, assertion 1 bindings · proof control on prior inputs only · checked only the available bindings. Distinct inputs 22 of 29, checked 22, excluded 0, lost 0. Evaluator calls 22. Evaluator only. Sources Example 1, Boundary 19, Draw 5. Independent draws 0. Generator 5, seed withheld.
- Exploration · questions 4, failures 0, unresolved 3.
- Inputs from the budget 75. Evaluator calls 135, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 11 outcomes · 11 by rows · CC 11

**Mutation:** 18 changes · 10 caught by examples · 1 caused runtime errors · 7 rejected by the compiler

## Trust

No trust entries.

