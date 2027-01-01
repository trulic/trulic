# Module: Examples.Core

[Source file](../../examples/Core.trulic)

_Project: `examples`_

**Imports:** [Examples.Shared](Examples.Shared.md)

**Used by (imports):** [Examples.EventsAndProjections](Examples.EventsAndProjections.md)

## Rationale

> This file groups core Trulic modeling patterns in one place:
> traits, constrained types, attached examples, declarative state
> transitions, decision-table logic, deep path immutable updates,
> and division/rounding strategies.
> 
> The goal is clarity over coverage: this is intentionally concise,
> not an exhaustive catalog.

## Guarantees

- a permanent failure needs a person · `DeletionStatus` · proven
- a retry returns to review · `DeletionStatus` · proven

## Scenarios

- every channel has a label · `ChannelLabel` · verified
- 10% off an Order · `ApplyDiscount` · verified
- Exact division · `SplitEvenly` · verified
- Integer division returns Rational · `CompletionRatio` · verified
- Decorated division with Ceiling · `PageCount` · verified
- Decorated division with HalfUp · `SplitBill` · verified
- Shipping Fee Grid · `ShippingFee` · verified
- review · `DeletionStatus` · verified
- failures · `DeletionStatus` · verified
- retries · `DeletionStatus` · verified
- lifecycle transitions · `Order` · verified

**Evidence in this build** · source `c4d4bd6c87c9`

- **Build:** passed
- **Examples:** 37 passed ([ChannelLabel](Examples.Core.md#/declarations/function/4368616e6e656c4c6162656c) 3, [ApplyDiscount](Examples.Core.md#/declarations/function/4170706c79446973636f756e74) 1, [SplitEvenly](Examples.Core.md#/declarations/function/53706c69744576656e6c79) 2, [CompletionRatio](Examples.Core.md#/declarations/function/436f6d706c6574696f6e526174696f) 2, [PageCount](Examples.Core.md#/declarations/function/50616765436f756e74) 3, [SplitBill](Examples.Core.md#/declarations/function/53706c697442696c6c) 2, [ShippingFee](Examples.Core.md#/declarations/function/5368697070696e67466565) 5, [DeletionStatus](Examples.Core.md#/declarations/union/44656c6574696f6e537461747573) 10, [Order](Examples.Core.md#/declarations/entity/4f72646572) 9)
- **Claims about all inputs:** 2 proven: [DeletionStatus “a permanent failure needs a person”](Examples.Core.md#/unions/DeletionStatus/forall/1) `forall (state, attempts)`, [DeletionStatus “a retry returns to review”](Examples.Core.md#/unions/DeletionStatus/forall/2) `forall (state, attempts)`
- **Outcomes:** 33 of 33 with passing evidence (33 by examples: [ChannelLabel](Examples.Core.md#/declarations/function/4368616e6e656c4c6162656c) 3, [CompletionRatio](Examples.Core.md#/declarations/function/436f6d706c6574696f6e526174696f) 2, [PageCount](Examples.Core.md#/declarations/function/50616765436f756e74) 2, [ShippingFee](Examples.Core.md#/declarations/function/5368697070696e67466565) 4, [Order](Examples.Core.md#/declarations/entity/4f72646572) 10, [DeletionStatus](Examples.Core.md#/declarations/union/44656c6574696f6e537461747573) 12)
- **Would we notice a change?** [44 changes](Examples.Core.md#/evidence) · 44 detected
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/4368616e6e656c4c6162656c"></a>

### `pure ChannelLabel`(channel: [Channel](Examples.Core.md#/declarations/enum/4368616e6e656c)): `String`

A label per channel. `.Text` renders the alias where one is declared.

**Rule:** cases of `channel`

| case | result | shown by |
|---|---|---|
| `Web` | `"online"` | ["every channel has a label", row 1](Examples.Core.md#/functions/ChannelLabel/verify/1/row/1) |
| `Store` | `"in store"` | ["every channel has a label", row 2](Examples.Core.md#/functions/ChannelLabel/verify/1/row/2) |
| `Phone` | `channel.Text` | ["every channel has a label", row 3](Examples.Core.md#/functions/ChannelLabel/verify/1/row/3) |

**Verified behaviors:**

- **every channel has a label** _[verified]_ — listed examples checked
  - <a id="/functions/ChannelLabel/verify/1/row/1"></a>`Channel.Web` == "online" _[verified]_ — returned `"online"`
  - <a id="/functions/ChannelLabel/verify/1/row/2"></a>`Channel.Store` == "in store" _[verified]_ — returned `"in store"`
  - <a id="/functions/ChannelLabel/verify/1/row/3"></a>`Channel.Phone` == "call_center" _[verified]_ — returned a value

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** No changes tested

<a id="/declarations/function/4170706c79446973636f756e74"></a>

### `pure ApplyDiscount`(item: [Billable](Examples.Core.md#/declarations/trait/42696c6c61626c65), rate: [Rate](Examples.Shared.md#/declarations/alias/52617465)): [Money](Examples.Shared.md#/declarations/alias/4d6f6e6579)

**Rule:** `item.Total * (1.0 - rate)`

**Used by:** [Examples.EventsAndProjections](Examples.EventsAndProjections.md)

**Called by Trulic functions:** [Examples.EventsAndProjections.DiscountedTotal](Examples.EventsAndProjections.md#/declarations/function/446973636f756e746564546f74616c)

**Verified behaviors:**

- **10% off an Order** _[verified]_ — listed examples checked
  - <a id="/functions/ApplyDiscount/verify/1/row/1"></a>`(Order.Draft, 0.10)` == 18.00 _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 2 changes · 1 caught by examples · 1 rejected by the compiler

- `- -> +` (occurrence 1) caught by `Examples.Core.ApplyDiscount` ["10% off an Order", row 1](Examples.Core.md#/functions/ApplyDiscount/verify/1/row/1), `Examples.EventsAndProjections.DiscountedTotal` ["10% off a draft order", row 1](Examples.EventsAndProjections.md#/functions/DiscountedTotal/verify/1/row/1)

<a id="/declarations/function/53706c69744576656e6c79"></a>

### `pure SplitEvenly`(total: [Money](Examples.Shared.md#/declarations/alias/4d6f6e6579), parts: [Quantity](Examples.Shared.md#/declarations/alias/5175616e74697479)): [Money](Examples.Shared.md#/declarations/alias/4d6f6e6579)

`parts` is a `Quantity`, so it is positive: the quotient of a `Money`
and a positive count is never negative, and Z3 proves that it lands as
`Money`. With an `Integer`, `parts = -1` makes it negative.

**Rule:** `total / parts`

**Verified behaviors:**

- **Exact division** _[verified]_ — listed examples checked
  - <a id="/functions/SplitEvenly/verify/1/row/1"></a>`(20.00, 2)` == 10.00 _[verified]_ — returned a value
  - <a id="/functions/SplitEvenly/verify/1/row/2"></a>`(20.00, 4)` == 5.00 _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 caught by examples

- `/ -> *` (occurrence 1) caught by `Examples.Core.SplitEvenly` ["Exact division", row 1](Examples.Core.md#/functions/SplitEvenly/verify/1/row/1), `Examples.Core.SplitEvenly` ["Exact division", row 2](Examples.Core.md#/functions/SplitEvenly/verify/1/row/2)

<a id="/declarations/function/436f6d706c6574696f6e526174696f"></a>

### `pure CompletionRatio`(done: [Quantity](Examples.Shared.md#/declarations/alias/5175616e74697479), planned: `Integer`): `Rational`

Calculates the completed share as an exact ratio.
Integer/Integer division returns exact Rational values (0.25 = 1/4).
A divisor must be guarded against zero (`check planned != 0`); the rejection
carries the author's chosen error.

**Rejects:** [MathError](Examples.Core.md#/declarations/error/4d6174684572726f72)

**Preconditions:**

- `planned != 0` rejects `MathError.DivideByZero`

**Rule:** `done / planned`

**Verified behaviors:**

- **Integer division returns Rational** _[verified]_ — listed examples checked
  - <a id="/functions/CompletionRatio/verify/1/row/1"></a>`(1, 4)` == 0.25 _[verified]_ — returned a value
  - `(1, 0)` rejects MathError.DivideByZero _[verified]_ — rejected

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/436f6d706c6574696f6e526174696f/questions/9D6917585A9D4434860D332544C53A000F48EDD6110B52B3D3CF924E904D9815"></a>**What should CompletionRatio do when planned is 1?**
  `CompletionRatio(1, 1)` returned `1`. Based on ["Integer division returns Rational", row 1](Examples.Core.md#/functions/CompletionRatio/verify/1/row/1).
- <a id="/declarations/function/436f6d706c6574696f6e526174696f/questions/63D40E79C1E432293382AB38089A280BC02714F7932C7E7EC641AE24517B054F"></a>**Should CompletionRatio return a value when planned is -1?**
  `CompletionRatio(1, -1)` returned `-1`. Based on ["Integer division returns Rational", row 1](Examples.Core.md#/functions/CompletionRatio/verify/1/row/1).

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 2 changes · 2 rejected by the compiler

<a id="/declarations/function/50616765436f756e74"></a>

### `pure PageCount`(totalItems: [Quantity](Examples.Shared.md#/declarations/alias/5175616e74697479), itemsPerPage: `Integer`): `Integer`

**Rejects:** [MathError](Examples.Core.md#/declarations/error/4d6174684572726f72)

**Preconditions:**

- `itemsPerPage != 0` rejects `MathError.DivideByZero`

**Rule:** `(totalItems / itemsPerPage rounded Ceiling to 0).toIntegerExact()`

**Verified behaviors:**

- **Decorated division with Ceiling** _[verified]_ — listed examples checked
  - <a id="/functions/PageCount/verify/1/row/1"></a>`(105, 10)` == 11 _[verified]_ — returned a value
  - <a id="/functions/PageCount/verify/1/row/2"></a>`(100, 10)` == 10 _[verified]_ — returned a value
  - `(100, 0)` rejects MathError.DivideByZero _[verified]_ — rejected

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/50616765436f756e74/questions/8BFD7AF85575CF3E16F2F553D9D72F18E1612CE3F029D4A72DEDCF30522CF686"></a>**What should PageCount do when itemsPerPage is 1?**
  `PageCount(105, 1)` returned `105`. Based on ["Decorated division with Ceiling", row 1](Examples.Core.md#/functions/PageCount/verify/1/row/1).
- <a id="/declarations/function/50616765436f756e74/questions/54EFC09F4BF6E49EEFD11B6686AE27133704F15E339EBD30BC14AFA7786CA369"></a>**Should PageCount return a value when itemsPerPage is -1?**
  `PageCount(105, -1)` returned `-105`. Based on ["Decorated division with Ceiling", row 1](Examples.Core.md#/functions/PageCount/verify/1/row/1).
- <a id="/declarations/function/50616765436f756e74/questions/64207CE124F5B8A7F50E94C1417CD81557F037C62796D02ED571EA8A4D09D3BC"></a>**What should PageCount do when itemsPerPage is 0?**
  `PageCount(105, 0)` rejected with `MathError.DivideByZero`. Based on ["Decorated division with Ceiling", row 1](Examples.Core.md#/functions/PageCount/verify/1/row/1).
- <a id="/declarations/function/50616765436f756e74/questions/05FE891B3D07A6BF2FC1A39E67D0B70667E4F55DED8D42EFFE6692EE965EB861"></a>**What should PageCount do when itemsPerPage is 1?**
  `PageCount(100, 1)` returned `100`. Based on ["Decorated division with Ceiling", row 2](Examples.Core.md#/functions/PageCount/verify/1/row/2).
- <a id="/declarations/function/50616765436f756e74/questions/DBA3AC7DBB256241AA075ECA0498694FDDD5B7877C212D4CAB86CDB871D218B4"></a>**Should PageCount return a value when itemsPerPage is -1?**
  `PageCount(100, -1)` returned `-100`. Based on ["Decorated division with Ceiling", row 2](Examples.Core.md#/functions/PageCount/verify/1/row/2).

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 5 changes · 1 caught by examples · 1 caused runtime errors · 3 rejected by the compiler

- `Ceiling -> Floor` (occurrence 1) caught by `Examples.Core.PageCount` ["Decorated division with Ceiling", row 1](Examples.Core.md#/functions/PageCount/verify/1/row/1)

<a id="/declarations/function/53706c697442696c6c"></a>

### `pure SplitBill`(totalBill: [Money](Examples.Shared.md#/declarations/alias/4d6f6e6579), guestCount: [Quantity](Examples.Shared.md#/declarations/alias/5175616e74697479)): [Money](Examples.Shared.md#/declarations/alias/4d6f6e6579)

**Rule:** `totalBill / guestCount rounded HalfUp to 2`

**Verified behaviors:**

- **Decorated division with HalfUp** _[verified]_ — listed examples checked
  - <a id="/functions/SplitBill/verify/1/row/1"></a>`(10.00, 3)` == 3.33 _[verified]_ — returned a value
  - <a id="/functions/SplitBill/verify/1/row/2"></a>`(0.05, 2)` == 0.03 _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 4 changes · 4 caught by examples

- `HalfUp -> HalfDown` (occurrence 1) caught by `Examples.Core.SplitBill` ["Decorated division with HalfUp", row 2](Examples.Core.md#/functions/SplitBill/verify/1/row/2)
- `to 2 -> to 1` (occurrence 1) caught by `Examples.Core.SplitBill` ["Decorated division with HalfUp", row 1](Examples.Core.md#/functions/SplitBill/verify/1/row/1), `Examples.Core.SplitBill` ["Decorated division with HalfUp", row 2](Examples.Core.md#/functions/SplitBill/verify/1/row/2)
- `to 2 -> to 3` (occurrence 1) caught by `Examples.Core.SplitBill` ["Decorated division with HalfUp", row 1](Examples.Core.md#/functions/SplitBill/verify/1/row/1), `Examples.Core.SplitBill` ["Decorated division with HalfUp", row 2](Examples.Core.md#/functions/SplitBill/verify/1/row/2)
- `/ -> *` (occurrence 1) caught by `Examples.Core.SplitBill` ["Decorated division with HalfUp", row 1](Examples.Core.md#/functions/SplitBill/verify/1/row/1), `Examples.Core.SplitBill` ["Decorated division with HalfUp", row 2](Examples.Core.md#/functions/SplitBill/verify/1/row/2)

<a id="/declarations/function/5368697070696e67466565"></a>

### `pure ShippingFee`(zip: [ZipCode](Examples.Shared.md#/declarations/alias/5a6970436f6465), subtotal: [Money](Examples.Shared.md#/declarations/alias/4d6f6e6579)): [Money](Examples.Shared.md#/declarations/alias/4d6f6e6579)

**Rule:** decision table

| `zip` | `subtotal` | result | shown by |
|---|---|---|---|
| `"90210"` | `_` | `15.00` | ["Shipping Fee Grid", row 1](Examples.Core.md#/functions/ShippingFee/verify/1/row/1) |
| `"10001"` | `>= 100.00` | `0.00` | ["Shipping Fee Grid", row 2](Examples.Core.md#/functions/ShippingFee/verify/1/row/2), ["Shipping Fee Grid", row 3](Examples.Core.md#/functions/ShippingFee/verify/1/row/3) |
| `"10001"` | `_` | `8.00` | ["Shipping Fee Grid", row 4](Examples.Core.md#/functions/ShippingFee/verify/1/row/4) |
| `_` | `_` | `10.00` | ["Shipping Fee Grid", row 5](Examples.Core.md#/functions/ShippingFee/verify/1/row/5) |

**Verified behaviors:**

- **Shipping Fee Grid** _[verified]_ — listed examples checked
  - <a id="/functions/ShippingFee/verify/1/row/1"></a>`("90210", 20.00)` == 15.00 _[verified]_ — returned a value
  - <a id="/functions/ShippingFee/verify/1/row/2"></a>`("10001", 120.00)` == 0.00 _[verified]_ — returned a value
  - <a id="/functions/ShippingFee/verify/1/row/3"></a>`("10001", 100.00)` == 0.00 _[verified]_ — returned a value
  - <a id="/functions/ShippingFee/verify/1/row/4"></a>`("10001", 30.00)` == 8.00 _[verified]_ — returned a value
  - <a id="/functions/ShippingFee/verify/1/row/5"></a>`("30301", 30.00)` == 10.00 _[verified]_ — returned a value

**Evidence:** 4 outcomes · 4 by rows · CC 4

**Mutation:** 1 change · 1 caught by examples

- `>= -> >` (occurrence 1) caught by `Examples.Core.ShippingFee` ["Shipping Fee Grid", row 3](Examples.Core.md#/functions/ShippingFee/verify/1/row/3)

## Traits

<a id="/declarations/trait/42696c6c61626c65"></a>

### `Billable`

**Used by:** [Examples.EventsAndProjections](Examples.EventsAndProjections.md)

Any entity with a monetary total that can be priced.

| Field | Type |
|-------|------|
| `Total` | [Money](Examples.Shared.md#/declarations/alias/4d6f6e6579) |

## Unions

<a id="/declarations/union/4f72646572537461747573"></a>

### `OrderStatus`

- **`Draft`**
- **`Confirmed`**
- **`Paid`**
- **`Shipped`**
- **`Cancelled`(Reason: `String`)**

<a id="/declarations/union/4661696c757265526561736f6e"></a>

### `FailureReason`

Why a deletion attempt failed.

- **`Transient`**
- **`Permanent`**

<a id="/declarations/union/44656c6574696f6e537461747573"></a>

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

**Creation and restoration:**

- **Creation mode:** `init-state` (`init NotAttempted`)
- **Create:** `DeletionStatus.NotAttempted` (declared `init` state)
- **Create:** `DeletionStatus.Parse(...)`, `Input<DeletionStatus>`, and ordinary JSON accept `NotAttempted` only and reject non-initial cases with `InvalidInitialState`
- **Restore:** `DomainRestorer.Restore<DeletionStatus>(...)` and `JsonSerializer` with `restorer.CreateJsonOptions()`
- **Restore:** Requires a complete saved state; accepts any declared case passing current checks (including unreachable cases and unions without `init`)
- **Host choice:** Host chooses creation (`Parse`, `Input<T>`, ordinary `JsonSerializer`) for new external input, or explicit persistence restoration (`DomainRestorer.Restore<T>` / `restorer.CreateJsonOptions()`) for saved state.
- **Reachable from creation:** `NotAttempted`, `DeletionCandidate`, `Deleted`, `Failed`, `NeedsManualDeletion`
- **Restorable only (not reachable from creation):** _none_

**State commands:**

- <a id="/unions/DeletionStatus/command/MarkForReview"></a>`MarkForReview`
- <a id="/unions/DeletionStatus/command/Succeed"></a>`Succeed`
- <a id="/unions/DeletionStatus/command/Fail"></a>`Fail(reason: FailureReason, attempts: Integer)`
- <a id="/unions/DeletionStatus/command/Retry"></a>`Retry(attempts: Integer)`

**Commands by state:**

| State | `MarkForReview` | `Succeed` | `Fail` | `Retry` |
| --- | --- | --- | --- | --- |
| `NotAttempted` | → `DeletionCandidate` (plain arrow; no row owed) \[["review", row 1](Examples.Core.md#/unions/DeletionStatus/verify/1/row/1)\] | not allowed | not allowed | not allowed |
| `DeletionCandidate` | not allowed | → `Deleted` (plain arrow; no row owed) \[["review", row 2](Examples.Core.md#/unions/DeletionStatus/verify/1/row/2)\] | → `NeedsManualDeletion` when `reason == Permanent \|\| attempts >= 3` \[["failures", row 1](Examples.Core.md#/unions/DeletionStatus/verify/2/row/1), ["failures", row 2](Examples.Core.md#/unions/DeletionStatus/verify/2/row/2), ["a permanent failure needs a person", proof](Examples.Core.md#/unions/DeletionStatus/forall/1)\]; → `Failed` (plain arrow; no row owed) \[["failures", row 3](Examples.Core.md#/unions/DeletionStatus/verify/2/row/3)\] | not allowed |
| `Deleted` | not allowed | not allowed | not allowed | not allowed |
| `Failed` | not allowed | not allowed | not allowed | → `DeletionCandidate` when `attempts < 3` \[["retries", row 1](Examples.Core.md#/unions/DeletionStatus/verify/3/row/1), ["a retry returns to review", proof](Examples.Core.md#/unions/DeletionStatus/forall/2)\]; otherwise rejects `DeletionError.GaveUp` |
| `NeedsManualDeletion` | not allowed | not allowed | not allowed | not allowed |

**State transitions:**

```mermaid
flowchart LR
    NotAttempted
    DeletionCandidate
    Deleted
    Failed["Failed · not reached"]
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

- `MarkForReview · NotAttempted → DeletionCandidate` · ✓ Verified transition · ◇ Explored transition
- `Succeed · DeletionCandidate → Deleted` · ✓ Verified transition · ◇ Explored transition
- `Fail · DeletionCandidate → NeedsManualDeletion` · ✓ Verified transition · ◇ Explored transition
- `Fail · DeletionCandidate → Failed` · ✓ Verified transition
- `Retry · Failed → DeletionCandidate` · ✓ Verified transition

**States that can occur:**

Trulic took only some histories: a rule reads `Fail.attempts`, which has too many values to list.

| State | Shortest history |
| --- | --- |
| <a id="/unions/DeletionStatus/state/NotAttempted"></a>`NotAttempted` | At the start |
| <a id="/unions/DeletionStatus/state/DeletionCandidate"></a>`DeletionCandidate` | After 1 step: `MarkForReview` |
| <a id="/unions/DeletionStatus/state/Deleted"></a>`Deleted` | After 2 steps: `MarkForReview` → `Succeed` |
| <a id="/unions/DeletionStatus/state/Failed"></a>`Failed` | Not reached |
| <a id="/unions/DeletionStatus/state/NeedsManualDeletion"></a>`NeedsManualDeletion` | After 2 steps: `MarkForReview` → `Fail(FailureReason.Permanent, 0)` |

**Starts as:** `NotAttempted`

**Final states:** `Deleted`, `NeedsManualDeletion`

**Never:**

- `Deleted` never reaches `Failed`, by any route — a late failure never undoes a deletion

**Verified transitions:**

- **review** _[verified]_ — listed examples checked
  - <a id="/unions/DeletionStatus/verify/1/row/1"></a>`MarkForReview(NotAttempted)` == DeletionCandidate — inferred: `MarkForReview(NotAttempted): DeletionStatus`, `DeletionCandidate: DeletionStatus` _(starts in `init`)_ _[verified]_ — returned a value
  - <a id="/unions/DeletionStatus/verify/1/row/2"></a>`Succeed(DeletionCandidate)` == Deleted — inferred: `Succeed(DeletionCandidate): DeletionStatus`, `Deleted: DeletionStatus` _(assumed start)_ _[verified]_ — returned a value
  - `Succeed(NotAttempted)` is not allowed while `NotAttempted` _(starts in `init`)_ _[verified]_ — rejected
- **failures** _[verified]_ — listed examples checked
  - <a id="/unions/DeletionStatus/verify/2/row/1"></a>`Fail(DeletionCandidate, FailureReason.Permanent, 1)` == NeedsManualDeletion — inferred: `Fail(DeletionCandidate, FailureReason.Permanent, 1): DeletionStatus`, `NeedsManualDeletion: DeletionStatus` _(assumed start)_ _[verified]_ — returned a value
  - <a id="/unions/DeletionStatus/verify/2/row/2"></a>`Fail(DeletionCandidate, FailureReason.Transient, 3)` == NeedsManualDeletion — inferred: `Fail(DeletionCandidate, FailureReason.Transient, 3): DeletionStatus`, `NeedsManualDeletion: DeletionStatus` _(assumed start)_ _[verified]_ — returned a value
  - <a id="/unions/DeletionStatus/verify/2/row/3"></a>`Fail(DeletionCandidate, FailureReason.Transient, 2)` == Failed — inferred: `Fail(DeletionCandidate, FailureReason.Transient, 2): DeletionStatus`, `Failed: DeletionStatus` _(assumed start)_ _[verified]_ — returned a value
  - `Fail(Deleted, FailureReason.Transient, 1)` is not allowed while `Deleted` _(assumed start)_ _[verified]_ — rejected
- **retries** _[verified]_ — listed examples checked
  - <a id="/unions/DeletionStatus/verify/3/row/1"></a>`Retry(Failed, 2)` == DeletionCandidate — inferred: `Retry(Failed, 2): DeletionStatus`, `DeletionCandidate: DeletionStatus` _(assumed start)_ _[verified]_ — returned a value
  - <a id="/unions/DeletionStatus/verify/3/row/2"></a>`Retry(Failed, 3)` rejects DeletionError.GaveUp — inferred: `Retry(Failed, 3): DeletionStatus` _(assumed start)_ _[verified]_ — rejected
  - `Retry(DeletionCandidate, 1)` is not allowed while `DeletionCandidate` _(assumed start)_ _[verified]_ — rejected

**Claims about all inputs:**

- <a id="/unions/DeletionStatus/forall/1"></a>**a permanent failure needs a person** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (state, attempts)`
  - Row 1 excludes inputs that `Examples.Core.DeletionStatus.Fail` rejects (line 278, column 7).
  - `Fail(state, FailureReason.Permanent, attempts)` == NeedsManualDeletion — inferred: `Fail(state, FailureReason.Permanent, attempts): DeletionStatus`, `NeedsManualDeletion: DeletionStatus`
- <a id="/unions/DeletionStatus/forall/2"></a>**a retry returns to review** _[proven]_ — proved for every input in the stated scope; value comparisons assume applicable preconditions — `forall (state, attempts)`
  - Row 1 excludes inputs that `Examples.Core.DeletionStatus.Retry` rejects (line 281, column 7).
  - `Retry(state, attempts)` == DeletionCandidate — inferred: `Retry(state, attempts): DeletionStatus`, `DeletionCandidate: DeletionStatus`

**Evidence:**

- `MarkForReview`: 1 outcome · 1 by rows · CC 1; mutation: No changes tested
- `Succeed`: 1 outcome · 1 by rows · CC 1; mutation: No changes tested
- `Fail`: 6 outcomes · 6 by rows · CC 4; mutation: 9 changes · 9 caught by examples
- `Retry`: 4 outcomes · 4 by rows · CC 2; mutation: 4 changes · 4 caught by examples

- `DeletionCandidate => NeedsManualDeletion when reason == Permanent || attempts >= 3; DeletionCandidate => Failed -> DeletionCandidate => Failed; DeletionCandidate => NeedsManualDeletion when reason == Permanent || attempts >= 3` (occurrence 1) caught by `Examples.Core.DeletionStatus` ["failures", row 1](Examples.Core.md#/unions/DeletionStatus/verify/2/row/1), `Examples.Core.DeletionStatus` ["failures", row 2](Examples.Core.md#/unions/DeletionStatus/verify/2/row/2)
- `DeletionCandidate => NeedsManualDeletion when reason == Permanent || attempts >= 3 -> DeletionCandidate => NotAttempted when reason == Permanent || attempts >= 3` (occurrence 1) caught by `Examples.Core.DeletionStatus` ["failures", row 1](Examples.Core.md#/unions/DeletionStatus/verify/2/row/1), `Examples.Core.DeletionStatus` ["failures", row 2](Examples.Core.md#/unions/DeletionStatus/verify/2/row/2)
- `|| -> &&` (occurrence 1) caught by `Examples.Core.DeletionStatus` ["failures", row 1](Examples.Core.md#/unions/DeletionStatus/verify/2/row/1), `Examples.Core.DeletionStatus` ["failures", row 2](Examples.Core.md#/unions/DeletionStatus/verify/2/row/2)
- `== -> !=` (occurrence 1) caught by `Examples.Core.DeletionStatus` ["failures", row 1](Examples.Core.md#/unions/DeletionStatus/verify/2/row/1), `Examples.Core.DeletionStatus` ["failures", row 3](Examples.Core.md#/unions/DeletionStatus/verify/2/row/3)
- `DeletionCandidate => NeedsManualDeletion when reason == Permanent || attempts >= 3 -> DeletionCandidate => NeedsManualDeletion` (occurrence 1) caught by `Examples.Core.DeletionStatus` ["failures", row 3](Examples.Core.md#/unions/DeletionStatus/verify/2/row/3)
- `when reason == Permanent || attempts >= 3 -> when !(reason == Permanent || attempts >= 3)` (occurrence 1) caught by `Examples.Core.DeletionStatus` ["failures", row 1](Examples.Core.md#/unions/DeletionStatus/verify/2/row/1), `Examples.Core.DeletionStatus` ["failures", row 2](Examples.Core.md#/unions/DeletionStatus/verify/2/row/2), `Examples.Core.DeletionStatus` ["failures", row 3](Examples.Core.md#/unions/DeletionStatus/verify/2/row/3)
- `Permanent -> Transient` (occurrence 1) caught by `Examples.Core.DeletionStatus` ["failures", row 1](Examples.Core.md#/unions/DeletionStatus/verify/2/row/1), `Examples.Core.DeletionStatus` ["failures", row 3](Examples.Core.md#/unions/DeletionStatus/verify/2/row/3)
- `>= -> >` (occurrence 1) caught by `Examples.Core.DeletionStatus` ["failures", row 2](Examples.Core.md#/unions/DeletionStatus/verify/2/row/2)
- `DeletionCandidate => Failed -> DeletionCandidate => NeedsManualDeletion` (occurrence 1) caught by `Examples.Core.DeletionStatus` ["failures", row 3](Examples.Core.md#/unions/DeletionStatus/verify/2/row/3)
- `Failed => DeletionCandidate when attempts < 3 -> Failed => Deleted when attempts < 3` (occurrence 1) caught by `Examples.Core.DeletionStatus` ["retries", row 1](Examples.Core.md#/unions/DeletionStatus/verify/3/row/1)
- `< -> <=` (occurrence 1) caught by `Examples.Core.DeletionStatus` ["retries", row 2](Examples.Core.md#/unions/DeletionStatus/verify/3/row/2)
- `Failed => DeletionCandidate when attempts < 3 -> Failed => DeletionCandidate` (occurrence 1) caught by `Examples.Core.DeletionStatus` ["retries", row 2](Examples.Core.md#/unions/DeletionStatus/verify/3/row/2)
- `when attempts < 3 -> when !(attempts < 3)` (occurrence 1) caught by `Examples.Core.DeletionStatus` ["retries", row 1](Examples.Core.md#/unions/DeletionStatus/verify/3/row/1), `Examples.Core.DeletionStatus` ["retries", row 2](Examples.Core.md#/unions/DeletionStatus/verify/3/row/2)

## Enums

<a id="/declarations/enum/4368616e6e656c"></a>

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

<a id="/declarations/error/4f726465724572726f72"></a>

### `OrderError`

Rejections produced by the Order state machine.

- **`InvalidStateTransition`(From: `String`, To: `String`)**
- **`InvalidPayment`(Expected: [Money](Examples.Shared.md#/declarations/alias/4d6f6e6579), Received: [Money](Examples.Shared.md#/declarations/alias/4d6f6e6579))**
- **`TooManyItems`(Current: `Integer`, Max: `Integer`)**

<a id="/declarations/error/4d6174684572726f72"></a>

### `MathError`

The rejection a divisor guard carries. Division by zero is a defect
(ADR-0009) — an unguarded divisor is a compile error — so the guard rejects
the author's own domain error rather than a built-in.

- **`DivideByZero`**

<a id="/declarations/error/44656c6574696f6e4572726f72"></a>

### `DeletionError`

The rejection of a retry that has run out of attempts.

- **`GaveUp`**

## Shapes

<a id="/declarations/shape/466c616773"></a>

### `Flags`

| Field | Type |
|-------|------|
| `Priority` | `Boolean` |
| `GiftWrap` | `Boolean` |

**Example `Default`**

```trulic
Priority: false
GiftWrap: false
```

<a id="/declarations/shape/4175646974"></a>

### `Audit`

| Field | Type |
|-------|------|
| `CreatedAt` | `Instant` |
| `UpdatedAt` | `Option<Instant>` |

**Example `Initial`**

```trulic
CreatedAt: "2026-01-01T00:00:00Z"
UpdatedAt: None  // Option<Instant>
```

<a id="/declarations/shape/4c696e654974656d"></a>

### `LineItem`

| Field | Type |
|-------|------|
| `Sku` | [Sku](Examples.Shared.md#/declarations/alias/536b75) |
| `Quantity` | [Quantity](Examples.Shared.md#/declarations/alias/5175616e74697479) |
| `UnitPrice` | [Money](Examples.Shared.md#/declarations/alias/4d6f6e6579) |

**Example `Standard`**

```trulic
Sku: "WIDGET-001"
Quantity: 2
UnitPrice: 10.00
```

## Entities

<a id="/declarations/entity/4f72646572"></a>

### `Order`

**Implements:** [Billable](Examples.Core.md#/declarations/trait/42696c6c61626c65)

**Identity:** `Id`

| Field | Type |
|-------|------|
| `Id` | `Uuid` |
| `CustomerEmail` | [Email](Examples.Shared.md#/declarations/alias/456d61696c) |
| `Status` | [OrderStatus](Examples.Core.md#/declarations/union/4f72646572537461747573) |
| `Items` | List\<[LineItem](Examples.Core.md#/declarations/shape/4c696e654974656d)\> |
| `Total` | [Money](Examples.Shared.md#/declarations/alias/4d6f6e6579) |
| `Flags` | [Flags](Examples.Core.md#/declarations/shape/466c616773) |
| `Audit` | [Audit](Examples.Core.md#/declarations/shape/4175646974) |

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

**Example `Confirmed`** _(assumed start)_

```trulic
Id: "11111111-1111-1111-1111-111111111111"
CustomerEmail: "customer@example.com"
Status: OrderStatus.Confirmed
Items: [LineItem.Standard]
Total: 20.00
Flags: Flags.Default
Audit: Audit.Initial
```

**Example `Paid`** _(assumed start)_

```trulic
Id: "11111111-1111-1111-1111-111111111111"
CustomerEmail: "customer@example.com"
Status: OrderStatus.Paid
Items: [LineItem.Standard]
Total: 20.00
Flags: Flags.Default
Audit: Audit.Initial
```

**Creation and restoration:**

- **Creation mode:** `init-state` (`init Draft`)
- **Create:** `Order.Create(...)` (supplies `Status = Draft`)
- **Create:** `Order.Parse(...)`, `Input<Order>`, and ordinary JSON accept omitted or explicit `Status: Draft` and reject other states or `null`
- **Restore:** `DomainRestorer.Restore<Order>(...)` and `JsonSerializer` with `restorer.CreateJsonOptions()`
- **Restore:** Requires a complete saved state; accepts any declared state passing current value checks (including unreachable states and types without `init`)
- **Host choice:** Host chooses creation (`Parse`, `Input<T>`, ordinary `JsonSerializer`) for new external input, or explicit persistence restoration (`DomainRestorer.Restore<T>` / `restorer.CreateJsonOptions()`) for saved state.
- **Reachable from creation:** `Draft`, `Confirmed`, `Paid`, `Shipped`, `Cancelled`
- **Restorable only (not reachable from creation):** _none_

**Action field effects:**

| Action | From | `Id` | `CustomerEmail` | `Status` | `Items` | `Total` | `Flags` | `Audit` |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `AddItem` _(keeps status)_ | `Draft` | preserved | preserved | preserved | changed | changed | preserved | preserved |
| `MarkPriority` _(keeps status)_ | `Draft`, `Confirmed` | preserved | preserved | preserved | preserved | preserved | changed | preserved |
| `Confirm` | `Draft` | preserved | preserved | changed | preserved | preserved | preserved | preserved |
| `Pay` | `Confirmed` | preserved | preserved | changed | preserved | preserved | preserved | changed |
| `Ship` | `Paid` | preserved | preserved | changed | preserved | preserved | preserved | changed |
| `Cancel` | `Draft`, `Confirmed`, `Paid` | preserved | preserved | changed | preserved | preserved | preserved | changed |

**State commands:**

- <a id="/entities/Order/command/AddItem"></a>`AddItem(item: LineItem)`
- <a id="/entities/Order/command/MarkPriority"></a>`MarkPriority`
- <a id="/entities/Order/command/Confirm"></a>`Confirm`
- <a id="/entities/Order/command/Pay"></a>`Pay(amount: Money)`
- <a id="/entities/Order/command/Ship"></a>`Ship`
- <a id="/entities/Order/command/Cancel"></a>`Cancel(reason: String)`

**Commands by state:**

| State | `AddItem` | `MarkPriority` | `Confirm` | `Pay` | `Ship` | `Cancel` |
| --- | --- | --- | --- | --- | --- | --- |
| `Draft` | keeps `Draft` `check Items.Length < 10 rejects OrderError.TooManyItems { Current: Items.Length + 1, Max: 10 }` \[["lifecycle transitions", row 1](Examples.Core.md#/entities/Order/verify/1/row/1), ["lifecycle transitions", row 2](Examples.Core.md#/entities/Order/verify/1/row/2)\] | keeps `Draft` \[["lifecycle transitions", row 3](Examples.Core.md#/entities/Order/verify/1/row/3)\] | → `Confirmed` (plain arrow; no row owed) \[["lifecycle transitions", row 4](Examples.Core.md#/entities/Order/verify/1/row/4)\] | not allowed | not allowed | → `Cancelled` \[["lifecycle transitions", row 9](Examples.Core.md#/entities/Order/verify/1/row/9)\] |
| `Confirmed` | not allowed | keeps `Confirmed` | not allowed | → `Paid` `check amount == Total rejects OrderError.InvalidPayment { Expected: Total, Received: amount }` \[["lifecycle transitions", row 5](Examples.Core.md#/entities/Order/verify/1/row/5), ["lifecycle transitions", row 6](Examples.Core.md#/entities/Order/verify/1/row/6)\] | not allowed | → `Cancelled` |
| `Paid` | not allowed | not allowed | not allowed | not allowed | → `Shipped` \[["lifecycle transitions", row 7](Examples.Core.md#/entities/Order/verify/1/row/7)\] | → `Cancelled` |
| `Shipped` | not allowed | not allowed | not allowed | not allowed | not allowed | not allowed |
| `Cancelled` | not allowed | not allowed | not allowed | not allowed | not allowed | not allowed |

**State transitions:**

**Uses capabilities:** `Moment`

```mermaid
flowchart LR
    Draft
    Confirmed
    Paid["Paid · not reached"]
    Shipped["Shipped · not reached"]
    Cancelled
    __start((" "))
    __start --> Draft
    Draft -->|"Confirm"| Confirmed
    Confirmed -->|"Pay"| Paid
    Paid -->|"Ship"| Shipped
    Draft -->|"Cancel"| Cancelled
    Confirmed -->|"Cancel"| Cancelled
    Paid -->|"Cancel"| Cancelled
    Shipped -.->|"never, by any route: Audit trail violation: shipped orders cannot be reverted"| Draft
    Cancelled -.->|"never: Payment cannot process on cancelled orders"| Paid
    linkStyle 7,8 stroke:red,stroke-dasharray:5 5
```

- `AddItem · Draft → Draft` · ✓ Verified transition · ↩ Verified rejection
- `MarkPriority · Draft → Draft` · ✓ Verified transition · ◇ Explored transition
- `MarkPriority · Confirmed → Confirmed` · ◇ Explored transition
- `Confirm · Draft → Confirmed` · ✓ Verified transition · ◇ Explored transition
- `Pay · Confirmed → Paid` · ✓ Verified transition · ↩ Verified rejection
- `Ship · Paid → Shipped` · ✓ Verified transition
- `Cancel · Draft → Cancelled` · ✓ Verified transition · ◇ Explored transition
- `Cancel · Confirmed → Cancelled` · ◇ Explored transition
- `Cancel · Paid → Cancelled` · ○ Declared · no recorded evidence

**States that can occur:**

Trulic took only some histories: a rule reads `AddItem.item.UnitPrice`, which has too many values to list.

| State | Shortest history |
| --- | --- |
| <a id="/entities/Order/state/Draft"></a>`Draft` | At the start, `Order.Draft` |
| <a id="/entities/Order/state/Confirmed"></a>`Confirmed` | After 1 step from `Order.Draft`: `Confirm` |
| <a id="/entities/Order/state/Paid"></a>`Paid` | Not reached |
| <a id="/entities/Order/state/Shipped"></a>`Shipped` | Not reached |
| <a id="/entities/Order/state/Cancelled"></a>`Cancelled` | After 1 step from `Order.Draft`: `Cancel("")` |

**Starts as:** `Draft`

**Final states:** `Shipped`, `Cancelled`

**Never:**

- `Shipped` never reaches `Draft`, by any route — Audit trail violation: shipped orders cannot be reverted
- `Cancelled` never reaches `Paid` by one arrow — Payment cannot process on cancelled orders

**Verified transitions:**

- **lifecycle transitions** _[verified]_ — listed examples checked
  - <a id="/entities/Order/verify/1/row/1"></a>`AddItem(Order.Draft, LineItem.Standard)` is { Items.Length: 2, Total > 30.00, Items.contains(LineItem.Standard) } — inferred: `AddItem(Order.Draft, LineItem.Standard): Order` _(starts in `init`)_ _[verified]_ — returned a value
    - checks `result.Items.Length`, `result.Total` (predicate), `result` (predicate)
  - <a id="/entities/Order/verify/1/row/2"></a>`AddItem(Order.Draft with { Items: List.Repeat(LineItem.Standard, 10) }, LineItem.Standard)` rejects OrderError.TooManyItems { Current: 11, Max: 10 } — inferred: `AddItem(Order.Draft with { Items: List.Repeat(LineItem.Standard, 10) }, LineItem.Standard): Order` _(starts in `init`)_ _[verified]_ — rejected
    - checks `rejection` (member), `rejection.Current`, `rejection.Max`
  - <a id="/entities/Order/verify/1/row/3"></a>`MarkPriority(Order.Draft)` is { Flags.Priority: true, Flags.GiftWrap: false } — inferred: `MarkPriority(Order.Draft): Order` _(starts in `init`)_ _[verified]_ — returned a value
    - checks `result.Flags.Priority`, `result.Flags.GiftWrap`
  - <a id="/entities/Order/verify/1/row/4"></a>`Confirm(Order.Draft)` is { Status: OrderStatus.Confirmed } — inferred: `Confirm(Order.Draft): Order` _(starts in `init`)_ _[verified]_ — returned a value
    - checks `result.Status`
  - <a id="/entities/Order/verify/1/row/5"></a>`Pay(Order.Confirmed, 20.00, Moment: "2026-01-20T12:00:00Z")` is { Status: OrderStatus.Paid, Audit.UpdatedAt: Some("2026-01-20T12:00:00Z") } — inferred: `Pay(Order.Confirmed, 20.00, Moment: "2026-01-20T12:00:00Z"): Order` _(assumed start)_ _[verified]_ — returned a value
    - checks `result.Status`, `result.Audit.UpdatedAt`
  - <a id="/entities/Order/verify/1/row/6"></a>`Pay(Order.Confirmed, 19.99)` rejects OrderError.InvalidPayment — inferred: `Pay(Order.Confirmed, 19.99): Order` _(assumed start)_ _[verified]_ — rejected
  - <a id="/entities/Order/verify/1/row/7"></a>`Ship(Order.Paid, Moment: "2026-01-21T12:00:00Z")` is { Status: OrderStatus.Shipped, Audit.UpdatedAt: Some("2026-01-21T12:00:00Z") } — inferred: `Ship(Order.Paid, Moment: "2026-01-21T12:00:00Z"): Order` _(assumed start)_ _[verified]_ — returned a value
    - checks `result.Status`, `result.Audit.UpdatedAt`
  - `Ship(Order.Draft)` is not allowed on `Order.Draft` _(starts in `init`)_ _[verified]_ — rejected
  - <a id="/entities/Order/verify/1/row/9"></a>`Cancel(Order.Draft, "customer request", Moment: "2026-01-22T12:00:00Z")` is { Status: OrderStatus.Cancelled("customer request"), Audit.UpdatedAt: Some("2026-01-22T12:00:00Z") } — inferred: `Cancel(Order.Draft, "customer request", Moment: "2026-01-22T12:00:00Z"): Order` _(starts in `init`)_ _[verified]_ — returned a value
    - checks `result.Status`, `result.Audit.UpdatedAt`

**Evidence:**

- `AddItem`: 3 outcomes · 3 by rows · CC 2; mutation: 7 changes · 5 caught by examples · 2 rejected by the compiler
- `MarkPriority`: 1 outcome · 1 by rows · CC 1; mutation: 2 changes · 2 caught by examples
- `Confirm`: 1 outcome · 1 by rows · CC 1; mutation: No changes tested
- `Pay`: 3 outcomes · 3 by rows · CC 2; mutation: 4 changes · 4 caught by examples
- `Ship`: 1 outcome · 1 by rows · CC 1; mutation: 2 changes · 2 caught by examples
- `Cancel`: 1 outcome · 1 by rows · CC 1; mutation: 1 change · 1 caught by examples

- `Items.Length < 10 -> true` (occurrence 1) caught by `Examples.Core.Order` ["lifecycle transitions", row 2](Examples.Core.md#/entities/Order/verify/1/row/2)
- `< -> <=` (occurrence 1) caught by `Examples.Core.Order` ["lifecycle transitions", row 2](Examples.Core.md#/entities/Order/verify/1/row/2)
- `+ -> -` (occurrence 1) caught by `Examples.Core.Order` ["lifecycle transitions", row 2](Examples.Core.md#/entities/Order/verify/1/row/2)
- `Items: Items.add(item) -> (removed)` (occurrence 1) caught by `Examples.Core.Order` ["lifecycle transitions", row 1](Examples.Core.md#/entities/Order/verify/1/row/1)
- `Total: Total + item.UnitPrice * item.Quantity -> (removed)` (occurrence 1) caught by `Examples.Core.Order` ["lifecycle transitions", row 1](Examples.Core.md#/entities/Order/verify/1/row/1)
- `Flags.Priority: true -> (removed)` (occurrence 1) caught by `Examples.Core.Order` ["lifecycle transitions", row 3](Examples.Core.md#/entities/Order/verify/1/row/3)
- `true -> false` (occurrence 1) caught by `Examples.Core.Order` ["lifecycle transitions", row 3](Examples.Core.md#/entities/Order/verify/1/row/3)
- `Confirmed => Paid -> Confirmed => Shipped` (occurrence 1) caught by `Examples.Core.Order` ["lifecycle transitions", row 5](Examples.Core.md#/entities/Order/verify/1/row/5)
- `amount == Total -> true` (occurrence 1) caught by `Examples.Core.Order` ["lifecycle transitions", row 6](Examples.Core.md#/entities/Order/verify/1/row/6)
- `== -> !=` (occurrence 1) caught by `Examples.Core.Order` ["lifecycle transitions", row 5](Examples.Core.md#/entities/Order/verify/1/row/5), `Examples.Core.Order` ["lifecycle transitions", row 6](Examples.Core.md#/entities/Order/verify/1/row/6)
- `Audit.UpdatedAt: Some(Moment) -> (removed)` (occurrence 1) caught by `Examples.Core.Order` ["lifecycle transitions", row 5](Examples.Core.md#/entities/Order/verify/1/row/5)
- `Paid => Shipped -> Paid => Draft` (occurrence 1) caught by `Examples.Core.Order` ["lifecycle transitions", row 7](Examples.Core.md#/entities/Order/verify/1/row/7)
- `Audit.UpdatedAt: Some(Moment) -> (removed)` (occurrence 2) caught by `Examples.Core.Order` ["lifecycle transitions", row 7](Examples.Core.md#/entities/Order/verify/1/row/7)
- `Audit.UpdatedAt: Some(Moment) -> (removed)` (occurrence 3) caught by `Examples.Core.Order` ["lifecycle transitions", row 9](Examples.Core.md#/entities/Order/verify/1/row/9)

## Verification work

- `Examples.Core.DeletionStatus` at 277:5 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 154, lost 0. Completed checks per assertion #1 = 46. Evaluator calls 200, reused observations 0.
- `Examples.Core.DeletionStatus` at 280:5 · proven. Independent check confirms the solver result on the inputs it checked. Sample attempts 200, excluded 175, lost 0. Completed checks per assertion #1 = 25. Evaluator calls 200, reused observations 0.
- `Examples.Core.Order` arguments · multi-step history · incomplete search. Reason · unsupported capabilities. Distinct inputs 4 of 17, checked 4, excluded 0, lost 0. Evaluator calls 156. Evaluator only. Sources Boundary 4. Independent draws 0. Generator 5, seed withheld.
- `Examples.Core.DeletionStatus` arguments · multi-step history · reached the input budget. Reason · depth 4 of 4, 99 steps, 26 rejections, 10 assertion checks, 0 missed outcomes not reached, longer histories unchecked. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 99. Evaluator only. Sources Boundary 17. Independent draws 0. Generator 5, seed withheld.
- `Examples.Core.ApplyDiscount` arguments · search unavailable. Reason · no generator for Billable. Distinct inputs 0 of 0, checked 0, excluded 0, lost 0. Evaluator calls 0. Evaluator only. Independent draws 0. Generator 5, seed withheld.
- `Examples.Core.SplitEvenly` arguments · routine check · reached the input budget. Distinct inputs 18 of 18, checked 18, excluded 0, lost 0. Evaluator calls 18. Evaluator only. Sources Example 2, Boundary 8, Draw 10. Independent draws 1. Generator 5, seed withheld.
- `Examples.Core.CompletionRatio` arguments · routine check · reached the input budget. Distinct inputs 18 of 18, checked 18, excluded 0, lost 0. Evaluator calls 18. Evaluator only. Sources Example 2, Boundary 9, Draw 8. Independent draws 1. Generator 5, seed withheld.
- `Examples.Core.PageCount` arguments · routine check · reached the input budget. Distinct inputs 18 of 18, checked 18, excluded 0, lost 0. Evaluator calls 18. Evaluator only. Sources Example 3, Boundary 9, Draw 6. Independent draws 1. Generator 5, seed withheld.
- `Examples.Core.SplitBill` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 2, Boundary 8, Draw 8. Independent draws 1. Generator 5, seed withheld.
- `Examples.Core.ShippingFee` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 5, Boundary 11, Draw 1. Independent draws 1. Generator 5, seed withheld.
- `Examples.Core.ChannelLabel` arguments · routine check · checked the full admitted domain. Population 3 before admission. Distinct inputs 3 of 3, checked 3, excluded 0, lost 0. Evaluator calls 3. Evaluator only. Sources Example 3, Draw 1. Independent draws 1. Generator 5, seed withheld.
- Exploration · questions 9, failures 0, unresolved 8, of which 1 checked no input.
- Inputs from the budget 112. Evaluator calls 346, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.
- Claim samples 2 · evaluator calls 400, reused observations 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 33 outcomes · 33 by rows · CC 30

**Mutation:** 44 changes · 35 caught by examples · 1 caused runtime errors · 8 rejected by the compiler

## Trust

No trust entries.

