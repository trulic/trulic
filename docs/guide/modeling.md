# Model a domain

Start with the values an order can hold. Then define the checks, decisions and state changes that a customer can request.
For a short answer in the terminal, run `trulic guide`.

Most snippets show part of a module. You can run the complete modules `Guide.SafeDivide`, `Guide.Discounts` and `Risk.Policy` on their own.
For a project you can run, choose a [worked example](worked-examples/README.md).

## Table of Contents

- [1. Modules & Imports](#1-modules--imports)
- [2. Constrained Types](#2-constrained-types)
- [3. Unions](#3-unions)
- [4. Shapes](#4-shapes)
- [4a. Entities](#4a-entities)
- [5. Errors](#5-errors)
- [6. Pure Functions](#6-pure-functions)
- [7. Verification Blocks](#7-verification-blocks)
  - [Trace a requirement to its example](#trace-a-requirement-to-its-example)
- [7a. Beyond `verify`: `verify … forall`](#7a-beyond-verify-verify--forall)
- [8. State Machines](#8-state-machines)
- [9. Decision Tables & Rounding](#9-decision-tables--rounding)
- [10. Contextual Functions & Capabilities](#10-contextual-functions--capabilities)
- [11. Domain Events & Read Models](#11-domain-events--read-models)
- [12. Traits](#12-traits)
- [13. Generic Types](#13-generic-types)
- [14. Tags & Governance](#14-tags--governance)

---

## 1. Modules & Imports

Every `.trulic` file declares a module. Modules namespace your types and functions and control visibility across files.

```trulic ignore
module Commerce.Orders

import Commerce.Shared
```

Import specific types to avoid namespace collisions:

```trulic ignore
import Commerce.Shared { Money, Email }
```

Or alias an entire module:

```trulic ignore
import Commerce.Shared as Shared
```

A `rationale` block provides business context for the module. Tooling extracts it into generated documentation.

```trulic
rationale {
  Order processing enforces a strict state machine to ensure
  payment is collected before fulfillment.
}
```

## 2. Constrained Types

Follow a [group of seven through two aliases](language/aliases.md) to see
where each check runs and which refusal the caller handles.

Constrained types (aliases) wrap a primitive and enforce a domain invariant at construction. If a value of this type exists, it is guaranteed valid.

```trulic
type Email: String
  check value.contains("@") rejects InvalidEmail("Invalid email format")

type Money: Rational
  check value >= 0.0 rejects InvalidMoney("Money cannot be negative")

type Quantity: Integer
  check value > 0 rejects InvalidQuantity("Quantity must be positive")
```

- `value` refers to the input being validated
- `rejects` declares the error produced when the check fails
- Multiple checks can be stacked; validation is fail-fast (first failure stops)

Use constrained types to push validation to the boundary. Inside your domain, `Money` is always non-negative — no defensive checks needed.

## 3. Unions

Unions model a closed set of mutually exclusive alternatives. They are the primary tool for representing state, choices, and domain-specific enumerations.

```trulic
union OrderStatus {
  Draft
  Submitted
  Confirmed
  Paid
  Shipped
  Cancelled(Reason: String)
}
```

Variants can be simple labels or carry typed fields. Use `match` to handle all cases:

```trulic ignore
match order.Status {
  Draft     => // ...
  Submitted => // ...
  Confirmed => // ...
  Paid      => // ...
  Shipped   => // ...
  Cancelled => // ...
}
```

## 4. Shapes

Use [type inference](language/inference.md) to decide when you can omit a record name.
For a field that can be absent, see [Optional values](language/options.md).

Shapes are immutable domain records. They group related fields and can carry attached examples, invariant checks, and state machine transitions.

```trulic ignore
shape Order {
  Id: Uuid
  CustomerId: Uuid
  CustomerEmail: Email
  Status: OrderStatus
  Items: List<LineItem>
  Total: Money

  check Items.Length > 0 rejects OrderError.EmptyOrder
    because "An order must have at least one item"

  example Draft {
    Id: "11111111-1111-1111-1111-111111111111"
    CustomerId: "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"
    CustomerEmail: "customer@example.com"
    Status: OrderStatus.Draft
    Items: [LineItem.Standard]
    Total: 20.00
  }
}
```

**Examples** serve double duty: they are documentation for readers and reusable test fixtures in verification blocks. Reference them as `Order.Draft` or `LineItem.Standard`.

For a record without a `transitions` block, use `with` to change fields in a copy.
If the record has a machine, [use a command](language/updates.md) even when the status stays the same.

```trulic ignore
order with { Status: OrderStatus.Confirmed }
```

Deep path updates reach into nested structures:

```trulic ignore
order with { Flags.Priority: true }
```

## 4a. Entities

An `entity` is a shape with **identity**: two instances are equal when their identity fields match, regardless of other field values. Use `entity` for aggregates and consistency boundaries; use `shape` for value objects.

**Conventional identity** — the compiler infers the identity field automatically when it is named `Id` or `{EntityName}Id`:

```trulic ignore
entity Order {
  Id: Uuid            // Convention: "Id" → identity
  Status: OrderStatus
  Total: Money
}

entity User {
  UserId: Uuid        // Convention: "{EntityName}Id" → identity
  Email: Email
}
```

**Explicit identity** — use a parenthesized clause for non-conventional names or composite keys:

```trulic
type Email: String

// Non-conventional name
entity Customer(Email) {
  Email: Email
  Name: String
}

// Composite key
entity Enrollment(StudentId, CourseId) {
  StudentId: Uuid
  CourseId: Uuid
  Grade: Option<String>
}
```

Identity fields must be non-optional and not a collection type. All other syntax (traits, checks, transitions, examples) works exactly as with `shape`.

## 5. Errors

```trulic
type Money: Rational

error OrderError {
  InvalidStateTransition(From: String, To: String)
  InvalidPayment(Expected: Money, Received: Money)
  TooManyItems(Attempted: Integer, Max: Integer)
  EmptyOrder
}
```

Use `rejects` to declare the cases a function can return. Use `reject` to return one.
For a case with two or more fields, name each field. This keeps `From` and `To` distinct even though both hold text.
The [rejections guide](language/rejections.md) shows how to handle one case and pass another to the caller.

```trulic ignore
pure Submit(order: Order): Order rejects OrderError.InvalidStateTransition {
  match order.Status {
    Draft => return order with { Status: OrderStatus.Submitted }
    _     => reject OrderError.InvalidStateTransition { From: "NonDraft", To: "Submitted" }
  }
}
```

A function must declare each rejection, including those from `check … rejects` (`TRULIC3004`).
A caller can pass a rejection on in its own `rejects` clause.
If all refusals belong to one error type, the caller can also handle them with `match`.
If the refusals span several error types, the caller must pass them all on.

A lambda cannot declare a rejection. Here, each call to `SafeDiv` can refuse only with `MathError.DivideByZero`.
The lambda handles that case and returns zero.

```trulic emit
module Guide.SafeDivide

error MathError {
  DivideByZero
}

/// Divides a by b.
pure SafeDiv(a: Integer, b: Integer): Rational
  rejects MathError
  check b != 0 rejects MathError.DivideByZero
{
  return a / b

  verify "divides" {
    (a: 10, b: 4) == 5/2
    (a: 10, b: 0) rejects MathError.DivideByZero
  }
}

/// Divides ten by each divisor; a zero divisor gives zero.
pure Scale(xs: List<Integer>): List<Rational>
{
  return xs.map(x => match SafeDiv(10, x) {
    DivideByZero => 0,
    q => q
  })

  verify "a zero divisor gives zero" {
    ([2, 5]) == [5, 2]
    ([0, 5]) == [0, 2]
  }
}
```

A .NET caller gets a `Result` with `MathError` from `SafeDiv` and a list from `Scale`. A restriction on the input itself belongs on a constrained alias (§2). See [the .NET adapter](../language-reference.md#46-typed-net-calls) for a quantity check and a separate order rejection.

### Built-in error types

One error name resolves without an import or a declaration — don't redeclare it:

- **`ExternFault`** — the built-in error union every `extern` function carries, with the single variant `Unexpected(Extern: String, ExceptionType: String, Detail: String)`. When an extern's host implementation throws, the generated wrapper converts the exception into `ExternFault.Unexpected(...)`, so callers handle or propagate it exactly like any declared rejection. A bare-return extern like `Sha256(data: Bytes): Sha256Digest` therefore has the effective contract `Result<Sha256Digest, ExternFault>` (see the language reference for externs).

`DivisionError` is **not** a built-in. Division by zero — like arithmetic overflow and out-of-bounds list updates — is a **defect** (ADR-0009): it throws at runtime, never appears in a `rejects` contract, and has no error-union representation. Defects are programmer errors, disjoint from domain rejections; the verification tiers prove them unreachable rather than modelling them as outcomes.

## 6. Pure Functions

Most domain logic lives in `pure` functions. They take inputs, return outputs, and have no side effects.

```trulic ignore
pure AddItem(order: Order, item: LineItem): Order rejects OrderError.TooManyItems {
  if (order.Items.Length >= 10) {
    reject OrderError.TooManyItems { Attempted: order.Items.Length + 1, Max: 10 }
  }

  let lineTotal = item.UnitPrice * item.Quantity
  return order with {
    Items: order.Items.add(item)
    Total: order.Total + lineTotal
  }
}
```

Key patterns:

- `let` binds intermediate values
- `if` / `else if` / `else` statements and `cond ? a : b` values for [conditional logic](../language-reference.md#421-conditional-statements-and-values)
- `match` for exhaustive pattern matching
- `return` for the success path, `reject` for the error path; a block has no implicit value

## 7. Verification Blocks

Attach a `verify` block to a rule to check specific inputs. Include a success and a rejection when the rule can produce both. A failed row stops the default build.

```trulic ignore
pure AddItem(order: Order, item: LineItem): Order
  rejects OrderError.TooManyItems
{
  // function body

  verify "Adding an item updates total and list" {
    (Order.Draft, LineItem.Standard) is {
      Items.Length: 2
      Total: 40.00
    }
  }
}
```

Verification syntax:

| Form | Meaning |
|------|---------|
| `(inputs) == value` | Result equals the expected value |
| `(inputs) is { Field: value }` | Result matches specific fields |
| `(inputs) rejects ErrorVariant` | Function rejects with this error member, and with the payload the row writes ([reference §6.1.3](../language-reference.md#613-rejection-expectations)) |
| `(inputs) == value emits [...]` | Result equals value, and the call emits exactly these events in this order |
| `(inputs) is { Field: value } emits [...]` | Result matches the fields, and the call emits exactly these events |

Inputs reference shape examples by name (`Order.Draft`), and can use `with` to create variants inline:

```trulic ignore
verify "Submitted orders cannot be re-submitted" {
  (Order.Draft with { Status: OrderStatus.Submitted }, User.Standard)
    rejects InvalidStateTransition
}
```

**Verification obligations** — the [contract obligation rule](../language-reference.md#661-contract-verification-obligations) and [owner and entry-domain rule](../language-reference.md#outcome-owners-and-entry-domains) define the required evidence. [CC](../language-reference.md#662-cyclomatic-complexity-cc) is the source measure with an optional project ceiling.

If the policy leaves a case open, [record the question](language/decisions.md) beside the rule.
A passing example alone cannot settle it.

### Trace a requirement to its example

Suppose a reviewer asks which check covers `PRIV-14`. Open the [requirements report](../generated/REQUIREMENTS.md) and find that ID.
It names the check on `RedactEmail` and gives its result. The [source](../../examples/Governance.trulic) puts `fulfills("PRIV-14")` on the `verify` block that expects `"***"` for an email address.

Compare `PRIV-12` on the same page. Its ID belongs to the function `SanitizeForPublic`, so the report names the function.
Put the ID on a block when the reviewer needs the result of a specific example. Run `trulic compile` to update the report.
The [reference](../language-reference.md#68-the-fulfills-keyword-requirement-traceability) explains how to link an ID to a tracker.

## 7a. Beyond `verify`: `verify … forall`

A `verify` row checks one input. A `forall` block asks whether a claim holds across its domain.
The [prover](../adr/0047-internal-smt-solver-and-z3-cross-check.md) attempts the claim first.
If the prover cannot model an operation exactly, Trulic can try a deterministic sample instead.

| Result | What it establishes |
|---|---|
| `verified` | The example gave the expected result for the specified input |
| `proven` | The claim holds over its domain, subject to its assumptions |
| `sampled(N)` | Each assertion held on at least `N` sampled inputs. The result gives no proof for the other inputs |

A confirmed counterexample gives `failed`. An unsupported generator can leave the claim `refused` (`TRULIC3008`).
A completed sample that misses an assertion leaves it `unverified` (`TRULIC3007`). Check the filter and [sampling limits](../language-reference.md#610-sampling-when-z3-refuses).

The discount below has one example and one general claim. The `where` clause limits the claim to non-negative amounts and rates from zero to one.

```trulic emit
module Guide.Discounts

pure ApplyDiscount(amount: Decimal, rate: Decimal): Rational {
    return amount * (1.0 - rate)

    verify "10% off 100" { (amount: 100.00, rate: 0.10) == 90.00 }
    verify "a discount cannot increase a price" forall (amount, rate) where amount >= 0.0 && rate >= 0.0 && rate <= 1.0 {
        (amount, rate) <= amount
    }
}
```

The filter limits the proof. It does not prevent a caller from supplying a negative rate.
Use a [constrained type](#2-constrained-types) or a function check to enforce a limit on every call.

### When the prover cannot decide

Each assertion needs an input. After the prover establishes the goal, the verifier asks it for an input to each assertion the samples missed.
An empty assertion gives `TRULIC3025`. Check its arguments, the filter and the function's checks.
The filter must return a Boolean on every input its binding types admit.
Only `false` excludes an input. A helper rejection leaves the claim unverified unless another input shows a failure.
A confirmed defect gives `TRULIC3026`. Both errors stop the build even with a severity override.
A contradiction between the prover and the run gives `TRULIC3024`. Report that claim to the toolchain maintainers.
See [§6.9.7](../language-reference.md#697-the-run-checks-z3s-answer).

The sampler refuses a raw `String` or `Bytes` binding, so a claim over one that the prover cannot handle is `refused`. See [`examples/PropertyVerification.trulic`](../../examples/PropertyVerification.trulic) and language-reference §6.9–6.10 for the full surface.

### When to use which

Start at `verify` and climb only when a claim earns it.

1. **Write `verify` rows first, always.** Use the [contract obligations](../language-reference.md#661-contract-verification-obligations) and [owner and entry-domain rule](../language-reference.md#outcome-owners-and-entry-domains) when choosing those rows.
2. **Add a `verify … forall` block when the property is a law over a domain.** A proof covers every assertion and the filter. An identity such as `(order, 0.0) == order.Total`, commutativity, monotonicity, an upper or lower bound. When the claim is not one call compared with one value, write it as a law: `assert it(total, weight, totalWeight) * totalWeight == total * weight` ([§6.9.8](../language-reference.md#698-laws-assert)). Exact Rational arithmetic, guarded division, grids, comparisons, `if`, shape and entity equality, and timeline differences can discharge. A proof also discharges modeled defects: checked Integer overflow and explicit bounded conversion failures remain obligations.
3. **When a defect stops the proof, bound the claim before you accept a sample.** A defect Z3 reaches fails the claim with the input where it happens, once the run meets it there. `TRULIC3016` names the range a term left when Z3 cannot show such an input. A `where` clause or a `check` precondition usually lands the claim back in the tier, and a bound the code already writes counts too: a term on the right of `&&` is discharged under the left operand, and one on the right of `||` under its negation, so `x >= -1000 && x <= 1000 && x * x < 1000000` protects the product. [`examples/PropertyVerification.trulic`](../../examples/PropertyVerification.trulic) shows `Double` proven with a bound.
4. **Accept `sampled(N)` only when the body is outside the tier for good.** An unsupported collection fold or civil calendar component. Exact division and grid selection may prove; refusal describes the actual unsupported obligation. The sampler keeps the claim written down and machine-checked. It is where a claim lands, never where it starts, and it is not a cheaper proof: a pass over a few hundred samples of an infinite domain is evidence, and the badge says `sampled(N)` so nobody reads it as more.
5. **Know the limits of each tier.** Use [`never rejects` or `rejects Kind`](../language-reference.md#691-syntax) to check a rejection contract. Check payloads in concrete examples. A claim on a function that reaches an `extern` is `unverified` (`TRULIC3013`) and is not sampled. A raw `String` or `Bytes` field can prevent the sampler from drawing a record. A sample can use a fixed `Moment`. It gives no proof for every clock value.

The README module is the smallest worked case: `AmountDue` keeps its two rows, gains one identity claim Z3 proves for every `Order`. A proof can cover a record even when the sampler lacks a generator for a field.

## 8. State Machines

A `transitions` block declares a state machine on the type whose value is the state. This is declarative: you specify which transitions are legal, what checks apply, and what fields update.

For a return that needs an inspection after day 14, see [guarded arrows and checks on a record](language/machines.md).
The status sets the deadline. The item checks the refund amount.

When the host owns the status column, put the block on the union. The whole union value is the state, and no carrier shape is needed:

```trulic
union DeletionStatus {
  NotAttempted
  DeletionCandidate
  Deleted
  Failed

  transitions {
    init NotAttempted

    MarkForReview: NotAttempted => DeletionCandidate
    InvalidateReview: DeletionCandidate => NotAttempted
    Succeed: DeletionCandidate => Deleted
    Fail: DeletionCandidate => Failed

    never ever Deleted => Failed because "a late failure never undoes a deletion"

    verify "review" {
      InvalidateReview(DeletionCandidate) == NotAttempted
    }

    verify "outcomes" {
      Succeed(NotAttempted) rejects NotAllowed
    }
  }
}
```

When the rules read other fields, put the block on the shape or entity and name the state field:

```trulic ignore
shape Order {
  // ... fields ...

  transitions on Status {
    using [Moment]

    Confirm: Draft => Confirmed

    Pay(amount: Money): Confirmed => Paid
      check amount == Total rejects OrderError.InvalidPayment { Expected: Total, Received: amount }
        because "Payment must match the order total"
      with { Audit.UpdatedAt: Some(Moment) }

    Cancel(reason: String): [Draft, Confirmed] => Cancelled(reason)
      with { Audit.UpdatedAt: Some(Moment) }

    never Draft => Shipped because "Cannot ship from draft"
    never Cancelled => Confirmed because "Dead orders cannot be reactivated"
  }
}
```

The [Orders example](../../examples/Orders.trulic) checks a failed payment, a second payment and shipment in one history.
In a copy, change the expectation on `then Ship()` from `OrderStatus.Shipped` to `OrderStatus.Paid`.
Run `trulic compile`. The build fails and still writes the [offline guide](../language-reference.md#read-a-recorded-history).
Select **Ship** to see the failed `Status` check at step 5. The order reached Shipped. Step back to see why the first payment left it in Draft.
Use `trulic compile --explore-rule Commerce.Orders.Order` to [try other histories](language/exploration.md).
Check the draft against the rule before you supply the expected results.
Use `then` to act on the state that the previous step returned. Use `and` to observe it.
After a rejection, the next step sees the state from before the failed attempt.

- Each transition becomes a method of the generated `{Type}Transitions` class, which also has `IsTerminal(state)`
- `Name: From => To` is one arrow; `Name(params) { ... }` holds several
- `init` is the entry: `init State`, or the source of a creation arrow (`Create: init => Draft`)
- A state the transition lists no arrow from is refused with `NotAllowed`, which a verify row asserts as `rejects NotAllowed`
- `[Draft, Confirmed]` allows multiple source states
- `check` validates preconditions before the transition occurs
- `with` applies field updates atomically with the state change
- `never A => B` claims that no arrow goes from `A` to `B`, and `never ever A => B` claims that no route of any length does; the build fails when a claim is false
- `using` declares capabilities available to all transitions in the block

## 9. Decision Tables & Rounding

For a choice between cases, see [Branching](language/branching.md).
For a cash payment, compare [rounding modes and refund ties](language/rounding.md).
Use [exact arithmetic](language/arithmetic.md) until the policy specifies a payment increment.

**Decision tables** map input patterns to outputs. A `match` over two or more inputs is one, and it fits business rules with combinatorial logic. An input is a name or a field path, and each input runs once, from left to right.

```trulic ignore
pure ShippingFee(zip: ZipCode, subtotal: Money): Money
{
  return match (zip, subtotal) {
    ("90210", _)        => 15.00
    ("10001", >= 100.00) => 0.00
    ("10001", _)        => 8.00
    (_, _)              => 10.00
  }

  verify "Shipping fee grid" {
    ("90210", 20.00)  == 15.00
    ("10001", 120.00) == 0.00
    ("10001", 100.00) == 0.00
    ("10001", 30.00)  == 8.00
    ("30301", 30.00)  == 10.00
  }
}
```

Patterns support exact values, wildcards (`_`), and comparison guards (`>=`, `<=`, `>`, `<`), also with a negative number: `< -1`. A row can give `reject E.Kind` where the `match` is the whole value of a `return` or a `let`. Code that still uses the retired `table` keyword gets `TRULIC2225`; `trulic compile fix` rewrites it.

**Rounding** — division can be decorated with a rounding strategy and precision:

```trulic ignore
pure SplitBill(total: Money, guests: Quantity): Money {
  return total / guests rounded HalfUp to 2
}
```

Available rounding modes: `Ceiling`, `Floor`, `HalfUp`, `HalfDown`, `HalfEven`, `Truncate`, `Away`.

## 10. Contextual Functions & Capabilities

When a function needs system data like the current time or a correlation ID, declare it as `contextual` with a `using` clause.

```trulic ignore
contextual RecordPayment(order: Order, amount: Money): Order
  rejects OrderError.InvalidPayment
  using [Moment, CauseId]
{
  if (amount != order.Total) {
    reject OrderError.InvalidPayment { Expected: order.Total, Received: amount }
  }

  return order with {
    Status: OrderStatus.Paid
    Audit.UpdatedAt: Some(Moment)
  }

  verify "Records payment timestamp" {
    (Order.Confirmed, 50.00, Moment: "2026-01-15T10:00:00Z", CauseId: "10000000-0000-0000-0000-000000000001")
      is { Status: OrderStatus.Paid, Audit.UpdatedAt: Some("2026-01-15T10:00:00Z") }
  }
}
```

- `Moment` provides a frozen timestamp (not a live clock)
- `CauseId` provides a correlation identifier. [Record the request and its time](language/capabilities.md).
- `Collation` supplies the order for text keys. [Compare Swedish and ordinal order](language/text.md).
- Capabilities are supplied by the host at the call boundary
- Name a capability on the row with a label such as `Moment:`. Calls in the expectation inherit the [row values and defaults](../language-reference.md#612-the-it-subject-adr-0012).

Contextual functions remain deterministic — the same inputs always produce the same outputs.

## 11. Domain Events & Read Models

A function uses `emit`. A command or fact arrow uses one `emits` clause per event.
A verification row can check the ordered list with `emits [...]`. On a row of facts this selects live delivery.
See [Events](language/events.md) for calls that pass events to their callers and [command events](../language-reference.md#73-transitions-and-events) for the host API.
The fragment below assumes an order without a `transitions` block. For an order with a machine, attach `emits` to the command arrow.

```trulic ignore
union OrderEvent {
  OrderSubmitted(OrderId: Uuid, CustomerId: Uuid, At: Instant)
  PaymentCaptured(OrderId: Uuid, Amount: Money, At: Instant)
}

contextual SubmitOrder(order: Order): Order
  rejects OrderError.InvalidStateTransition
  using [Moment]
{
  match order.Status {
    Draft => {
      emit OrderEvent.OrderSubmitted {
        OrderId: order.Id
        CustomerId: order.CustomerId
        At: Moment
      }
      return order with { Status: OrderStatus.Submitted }
    }
    _ => reject OrderError.InvalidStateTransition { From: "NonDraft", To: "Submitted" }
  }

  verify "Submit emits OrderSubmitted" {
    (Order.Draft, Moment: "2026-01-20T12:00:00Z")
      == Order.Draft with { Status: OrderStatus.Submitted }
      emits [
        OrderEvent.OrderSubmitted {
          OrderId: "11111111-1111-1111-1111-111111111111"
          CustomerId: "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"
          At: "2026-01-20T12:00:00Z"
        }
      ]
  }
}
```

### Follow a capture across machines

In [Fulfilment](../../examples/Fulfilment.trulic), payment 2 belongs to order 1.
`PaymentEvent by OrderId` selects order 1. Its arrow emits `OrderEvent.Paid`.
Only `Paid: init => Pending` starts the shipment. `Cancelled: init => unchanged` leaves an absent shipment absent.

Put the other instances in `given` on the command row. List their final states and any new instances in `expect`.
Change the first key to `PaymentId` and run `trulic compile`.
The history fails because order 2 receives the event. The [Flows page](../generated/FLOWS.md) shows which instances the run selected.
A history checks this example. Other starting states can take other routes.

For a complete command row and the C# call, see [Transactions](language/transactions.md).
Use the [generated transaction](../language-reference.md#keyed-facts-and-transactions) in a single host.
Supply a consistent snapshot. Commit the batch of states and outgoing events atomically.
A rejection leaves the host with no batch. The host supplies facts to groups without `by` separately.

### Read models

See [Events](language/events.md) to compare a live capture with a replay of the same fact.

**Read models** fold events into read-side state. A read model is a shape whose `transitions` block takes the event union's facts, in a group headed by the union's name: each event is a fact, and every arrow starts from `_`, the one state of the whole record.

```trulic ignore
shape CustomerDashboard {
  CustomerId: Uuid
  OrdersSubmitted: Integer
  TotalPaid: Money
  LastActivityAt: Option<Instant>

  transitions {
    init {
      CustomerId: Uuid.Empty
      OrdersSubmitted: 0
      TotalPaid: 0.00
      LastActivityAt: None
    }

    OrderEvent {
      OrderSubmitted evt: _ => with {
        CustomerId: evt.CustomerId
        OrdersSubmitted: OrdersSubmitted + 1
        LastActivityAt: Some(evt.At)
      }
      PaymentCaptured evt: _ => with {
        TotalPaid: TotalPaid + evt.Amount
        LastActivityAt: Some(evt.At)
      }
      InventoryReserved: _ => unchanged
    }
  }
}
```

- `init { … }` seeds the record; no field is in scope there
- each fact's head is a pattern, as a `match` arm's is: `Variant evt` binds the whole value, `Variant(amount)` a payload field; a `with` reads the record's fields by name
- every variant of the union needs an arrow with no `when` guard (`TRULIC2029`); `_ => unchanged` keeps the record
- the generated `CustomerDashboardTransitions` class has `Initial`, `Apply` and `Replay`

## 12. Traits

Traits define polymorphic contracts — a set of fields that multiple shapes can satisfy.

```trulic ignore
trait Billable {
  Total: Money
}

shape Order : Billable {
  // ... must include Total: Money
}

shape Invoice : Billable {
  // ... must include Total: Money
}
```

Functions can accept traits to operate on any conforming shape:

```trulic ignore
type Rate: Decimal
  check value >= 0.0 && value <= 1.0 rejects InvalidRate("Rate must be between 0.0 and 1.0")

pure ApplyDiscount(item: Billable, rate: Rate): Money {
  return item.Total * (1.0 - rate)
}
```

When a trait field name differs from the shape's field, use `implement` to map them:

```trulic ignore
shape Subscription : Billable {
  MonthlyRate: Money

  implement Billable { Total = MonthlyRate }
}
```

## 13. Generic Types

Shapes, entities and unions can take type parameters.
See [Reuse](language/reuse.md) for a generic entity, an attached example and a union that keeps the item type.

```trulic
shape Page<T> {
  Items: List<T>
  PageNumber: Integer
  PageSize: Integer
  TotalCount: Integer
}

shape ApiResult<T> {
  Data: Option<T>
  Message: String
}
```

Construct generic types by specifying the type argument:

```trulic ignore
shape Product {
  Sku: String
  Name: String
}

pure FirstPage(products: List<Product>): Page<Product> {
  return Page<Product> {
    Items: products
    PageNumber: 1
    PageSize: 50
    TotalCount: products.Length
  }
}
```

## 14. Tags & Governance

Tags describe data classification and ownership. Marker tags can also control propagation and redaction.

```trulic
tag PII propagates redacts
tag Secret propagates redacts blocks [Public]
tag Credential redacts
tag Public

tag DataOwner {
  Team: String
  Contact: String
}
```

- Use `propagates` to track the tag when a result depends on the input.
- Use `redacts` to hide values in the guide, in the hints and counterexamples of a build, and in the text of a record, a case or a command.
- Use `blocks [Public]` to reject a write of `@Secret` data to a field, parameter or return with `@Public`.
  See [the public badge](language/governance.md). A restriction requires `propagates` and works without `redacts`.
- Use constants for structured tag arguments on shape and entity fields and on function and transition parameters. See [§9.2](../language-reference.md#92-applying-tags).

Use a tag with `redacts` on a function to protect the rule. On a parameter, it protects that value.
A tag with `propagates` alone can leave values visible. See how [the guide hides an email](../generated/Examples.Governance.md).
Here the guide shows the result counts for `Review` and hides the threshold, even with embedded source.

```trulic emit
module Risk.Policy

tag TradeSecret redacts

/// Decides whether a payment needs manual review.
@TradeSecret
pure Review(amount: Integer): Boolean {
  return amount > 5000

  verify "boundary" {
    (5000) == false
    (5001) == true
  }
}
```

For an existing `PII` or `Secret` tag, add `redacts` wherever you require protection. Neither name has a built-in meaning.
See [Tags](language/tags.md) for the effect on parameters. Keep the threshold out of prose and public examples.
See [what the guide retains](../language-reference.md#96-generated-documentation-governance-406).

Apply tags to shapes, fields, and function parameters:

```trulic
tag DataOwner {
  Team: String
  Contact: String
}
tag PII propagates redacts
tag Secret propagates redacts

type Email: String

@DataOwner(Team: "Compliance", Contact: "dpo@example.com")
shape User {
  Id: Uuid

  @PII
  Email: Email

  @Secret
  PasswordHash: String
}
```

A `verify` row checks values. A return tag such as `: @Public String` lets the compiler check which tags reach the result.
Try [two leaks in a public badge](language/governance.md) or read the [rules for tags](../language-reference.md#94-governance-verification).

---

## Next Steps

- [Language Reference](../language-reference.md) — full syntax and type system specification
- [Integration](integration/README.md) — use the rules in a .NET application
- [Tooling](tooling/README.md) — inspect a rule and check a change
