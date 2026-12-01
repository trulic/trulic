# Usage Guide

> [Back to README](../README.md)

This guide walks through Trulic's features in the order you will typically use them when modeling a domain. Each section introduces a concept, shows practical syntax, and explains when to reach for it. For exhaustive syntax details, see the [Language Reference](language-reference.md).

## Table of Contents

- [1. Modules & Imports](#1-modules--imports)
- [2. Constrained Types](#2-constrained-types)
- [3. Unions](#3-unions)
- [4. Shapes](#4-shapes)
- [4a. Entities](#4a-entities)
- [5. Errors](#5-errors)
- [6. Pure Functions](#6-pure-functions)
- [7. Verification Blocks](#7-verification-blocks)
- [7a. Beyond `verify`: `verify … forall`](#7a-beyond-verify-verify--forall)
- [8. State Machines](#8-state-machines)
- [9. Decision Tables & Rounding](#9-decision-tables--rounding)
- [10. Contextual Functions & Capabilities](#10-contextual-functions--capabilities)
- [11. Domain Events & Projections](#11-domain-events--projections)
- [12. Traits](#12-traits)
- [13. Generic Types](#13-generic-types)
- [14. Tags & Governance](#14-tags--governance)
- [15. Boundary Patterns](#15-boundary-patterns)
  - [15.1 Preconditions for Cross-Aggregate Facts](#151-preconditions-for-cross-aggregate-facts)
  - [15.2 Time-Based Rules and Scheduled Triggers](#152-time-based-rules-and-scheduled-triggers)
  - [15.3 Accumulating Boundary Validation](#153-accumulating-boundary-validation)
- [16. Authoring & Refactoring](#16-authoring--refactoring)
- [17. Migrations](#17-migrations)
  - [17.1 The time types: `DateTime` becomes `Instant`](#171-the-time-types-datetime-becomes-instant)
  - [17.2 Zones: the host stops pre-computing the calendar](#172-zones-the-host-stops-pre-computing-the-calendar)
  - [17.3 Time proofs: a window can now be proved](#173-time-proofs-a-window-can-now-be-proved)
  - [17.4 Going up: a label plus a zone is not always an instant](#174-going-up-a-label-plus-a-zone-is-not-always-an-instant)
  - [17.5 Month arithmetic: the host stops choosing for you](#175-month-arithmetic-the-host-stops-choosing-for-you)
  - [17.6 One whole number, one spelling per built-in](#176-one-whole-number-one-spelling-per-built-in)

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

**Immutable updates** use `with` to produce a new value with specific fields changed:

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

Functions declare which errors they can produce with `rejects`, and use `reject` to return an error:

```trulic ignore
pure Submit(order: Order): Order rejects OrderError {
  match order.Status {
    Draft => return order with { Status: OrderStatus.Submitted }
    _     => reject OrderError.InvalidStateTransition("NonDraft", "Submitted")
  }
}
```

The compiler enforces a closed rejection set — a function cannot reject with an error it did not declare.

### Built-in error types

One error name resolves without an import or a declaration — don't redeclare it:

- **`ExternFault`** — the built-in error union every `extern` function carries, with the single variant `Unexpected(Extern: String, ExceptionType: String, Detail: String)`. When an extern's host implementation throws, the generated wrapper converts the exception into `ExternFault.Unexpected(...)`, so callers handle or propagate it exactly like any declared rejection. A bare-return extern like `Sha256(data: Bytes): Sha256Digest` therefore has the effective contract `Result<Sha256Digest, ExternFault>` (see the language reference for externs).

`DivisionError` is **not** a built-in. Division by zero — like arithmetic overflow and out-of-bounds indexing — is a **defect** (ADR-0009): it throws at runtime, never appears in a `rejects` contract, and has no error-union representation. Defects are programmer errors, disjoint from domain rejections; the verification tiers prove them unreachable rather than modelling them as outcomes.

## 6. Pure Functions

Most domain logic lives in `pure` functions. They take inputs, return outputs, and have no side effects.

```trulic ignore
pure AddItem(order: Order, item: LineItem): Order rejects OrderError {
  if (order.Items.Length >= 10) {
    reject OrderError.TooManyItems(order.Items.Length + 1, 10);
  }

  let lineTotal = item.UnitPrice * item.Quantity;
  return order with {
    Items: order.Items.add(item),
    Total: order.Total + lineTotal,
  };
}
```

Key patterns:

- `let` binds intermediate values
- `if` / `else if` / `else` for [conditional logic](language-reference.md#421-conditional-statements-and-expressions)
- `match` for exhaustive pattern matching
- `return` for the success path, `reject` for the error path
- The last expression in a block is the implicit return value

## 7. Verification Blocks

Verification blocks are executable specifications attached to functions. They prove both success and rejection paths. If a verification fails, the build fails.

```trulic ignore
pure AddItem(order: Order, item: LineItem): Order
  rejects OrderError
  verify "Adding an item updates total and list" {
    (Order.Draft, LineItem.Standard) is {
      Items.Length: 2,
      Total: 40.00,
    }
  }
{
  // function body
}
```

Verification syntax:

| Form | Meaning |
|------|---------|
| `(inputs) == value` | Result equals the expected value |
| `(inputs) is { Field: value }` | Result matches specific fields |
| `(inputs) rejects ErrorVariant` | Function rejects with this error member, and with the payload the row writes ([reference §6.1.3](language-reference.md#613-rejection-expectations)) |
| `(inputs) == value emits [...]` | Result equals value and these events were emitted |
| `(inputs) is value tagged [@Tag]` | Result carries the expected tags |

Inputs reference shape examples by name (`Order.Draft`), and can use `with` to create variants inline:

```trulic ignore
verify "Submitted orders cannot be re-submitted" {
  (Order.Draft with { Status: OrderStatus.Submitted }, User.Standard)
    rejects InvalidStateTransition
}
```

**Verification obligations** — the [contract obligation rule](language-reference.md#661-contract-verification-obligations) and [owner and entry-domain rule](language-reference.md#outcome-owners-and-entry-domains) define the required evidence. [CC](language-reference.md#662-cyclomatic-complexity-cc) is the source measure with an optional project ceiling.

## 7a. Beyond `verify`: `verify … forall`

`verify` checks named rows — specific inputs against expected results. A `verify` block with `forall` states a claim over a **whole input domain**. Z3 answers it first, and a deterministic seeded sampler answers it when Z3 refuses:

| Block | Discharge | Badge | A pass means |
|-------|-----------|-------|--------------|
| `verify` | Executes each row against the compiled code | `verified` / `failed` | These enumerated cases hold |
| `verify … forall`, Z3 answers | The SMT solver (Z3), encoding `Integer → Int`, `Decimal/Rational → Real`, with distinct typed domains | `proven` | The claim holds for **every** input in the domain |
| `verify … forall`, Z3 refuses | The sampler | `sampled(N)` | No counter-example was found in `N` sampled cases — evidence, never proof; `TRULIC3006` still warns |

A counter-example from either tier is `failed`. A claim neither tier can answer is `refused` (`TRULIC3008`).

A `verify … forall` block attaches to a function like `verify` and quantifies over its inputs. A `forall (...)` — on the same line as the block title — names the quantified variables; an optional `where` clause narrows the domain:

```trulic
pure Double(n: Integer): Integer
  verify "concrete case" { (3) == 6 }
  verify "doubling equals self addition" forall (n) {
    (n) == n + n
  }
{
  return n * 2;
}
```

Use `where` to bound the universe, and the explicit `n: Integer` binding form to quantify over a type that isn't a parameter:

```trulic ignore
verify "non-negative input passes through unchanged" forall (n: Integer) where n >= 0 {
  (n) == n
}
```

### Refusal — "Refuse Rather Than Pretend"

The SMT tier only encodes what it can encode exactly. When a claim reaches an operation outside that tier — an unbounded collection fold, an unsupported quantified Real pattern, or a defect side-condition it cannot discharge — Z3 **refuses** it (`TRULIC3006`), and the sampler answers the same claim instead. A claim that holds on every sample is `sampled(N)`, never `proven`, and the refusal still warns. When the sampler cannot answer either, the claim is **`refused`** (`TRULIC3008`), the fourth verification state (alongside `verified` / `failed` / `unverified`), warning-level by default. This is the "Refuse Rather Than Pretend" rule: Trulic never reports a proof it did not actually establish.

A Z3 refusal is the signal to bound the input — a `where` clause or a precondition that lands the claim back inside the tier — or to accept a sampled claim:

```trulic
pure ApplyDiscount(amount: Decimal, rate: Decimal): Rational
  verify "10% off 100" { (100.00, 0.10) == 90.00 }
  verify "non-negative rate never inflates a non-negative amount" forall (amount, rate) where amount >= 0.0 && rate >= 0.0 && rate <= 1.0 {
    (amount, rate) <= amount
  }
{
  return amount * (1.0 - rate);
}
```

Every answer Z3 gives is checked by a run: a `proven` claim is sampled, and a `failed` claim's counterexample is run. You write nothing for it. When the run contradicts Z3, the build fails with `TRULIC3024`, which blames the toolchain, not your code: report the claim. When no sample reaches a proven claim's inputs, Z3 gives one input to run. When no input exists at all, even over a binding the sampler cannot draw, the claim holds vacuously and the build fails with `TRULIC3025`: widen the `where` clause or the checks. You can lower `TRULIC3025` in `trulic.json`. A passing claim the run could not check prints `not cross-checked:` with the reason, and the build summary's `Cross-check:` line counts the answers the run confirmed. See [§6.9.7](language-reference.md#697-the-run-checks-z3s-answer).

The sampler refuses a raw `String` or `Bytes` binding until a generator for those types exists, so a claim over one that Z3 refuses is `refused`. See [`examples/PropertyVerification.trulic`](../examples/PropertyVerification.trulic) and language-reference §6.9–6.10 for the full surface.

### When to use which

Start at `verify` and climb only when a claim earns it.

1. **Write `verify` rows first, always.** Use the [contract obligations](language-reference.md#661-contract-verification-obligations) and [owner and entry-domain rule](language-reference.md#outcome-owners-and-entry-domains) when choosing those rows.
2. **Add a `verify … forall` block when the property is a law over a domain.** It is `proven` when the body stays inside the SMT tier. An identity such as `(order, 0.0) == order.Total`, commutativity, monotonicity, an upper or lower bound. Exact Rational arithmetic, guarded division, grids, comparisons, `if`, shape and entity equality, and timeline differences can discharge. A proof also discharges modeled defects: checked Integer overflow and explicit bounded conversion failures remain obligations.
3. **When a defect stops the proof, bound the claim before you accept a sample.** A defect Z3 reaches fails the claim with the input where it happens, once the run meets it there. `TRULIC3016` names the range a term left when Z3 cannot show such an input. A `where` clause or a `check` precondition usually lands the claim back in the tier, and a bound the code already writes counts too: a term on the right of `&&` is discharged under the left operand, and one on the right of `||` under its negation, so `x < 1000 && x * x < 1000000` needs no `where` clause of its own — while `x >= 1000 || x * x < 1000000` is bounded by `x < 1000`, which is what reaches the product. [`examples/PropertyVerification.trulic`](../examples/PropertyVerification.trulic) shows `Double` proven with a bound.
4. **Accept `sampled(N)` only when the body is outside the tier for good.** An unsupported collection fold or civil calendar component. Exact division and grid selection may prove; refusal describes the actual unsupported obligation. The sampler keeps the claim written down and machine-checked. It is where a claim lands, never where it starts, and it is not a cheaper proof: a pass over a few hundred samples of an infinite domain is evidence, and the badge says `sampled(N)` so nobody reads it as more.
5. **Know what neither tier can state yet.** A `rejects` row inside `forall` is a parse error; a rejection belongs in a `verify` block without `forall`. A claim on a function that reaches an `extern` is `unverified` (`TRULIC3013`) and is not sampled. The sampler cannot draw an entity, a shape, a raw `String` or `Bytes`. Neither tier can quantify a capability such as `Moment`, so a contextual function's claims stay in `verify`.

The README module is the smallest worked case: `AmountDue` keeps its two rows, gains one identity claim Z3 proves for every `Order`. The sampler is never asked, and it could not help: it has no generator for an entity.

### Checked proof artifacts

Use `trulic compile --report proofs=<DIR>` when an audit needs the exact SMT
query, the Z3 proof log, and its check result. The report holds artifacts only
for verified proof claims and bypasses cached proof results. A requested
artifact failure makes the build fail separately from the verification
verdict.

The check is Z3 self-validation. It covers the primary proof query and does not
cover the separate defect-freedom solve. It does not change the meaning of
`Verified`. [ADR-0035](adr/0035-opt-in-z3-proof-artifacts.md) defines the format,
the trust boundary, and the measured cost.

## 8. State Machines

A `transitions` block declares a state machine on the type whose value is the state. This is declarative: you specify which transitions are legal, what checks apply, and what fields update.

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
      check amount == Total rejects OrderError.InvalidPayment(Total, amount)
        because "Payment must match the order total"
      with { Audit.UpdatedAt: Some(Moment) }

    Cancel(reason: String): [Draft, Confirmed] => Cancelled(reason)
      with { Audit.UpdatedAt: Some(Moment) }

    never Draft => Shipped because "Cannot ship from draft"
    never Cancelled => Confirmed because "Dead orders cannot be reactivated"
  }
}
```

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

**Decision tables** map input patterns to outputs. They are a natural fit for business rules with combinatorial logic.

```trulic ignore
pure ShippingFee(zip: ZipCode, subtotal: Money): Money
  verify "Shipping fee grid" {
    ("90210", 20.00)  == 15.00
    ("10001", 120.00) == 0.00
    ("10001", 30.00)  == 8.00
    ("30301", 30.00)  == 10.00
  }
{
  return table (zip, subtotal) {
    ("90210", _)        => 15.00
    ("10001", >= 100.00) => 0.00
    ("10001", _)        => 8.00
    (_, _)              => 10.00
  };
}
```

Patterns support exact values, wildcards (`_`), and comparison guards (`>=`, `<=`, `>`, `<`).

**Rounding** — division can be decorated with a rounding strategy and precision:

```trulic ignore
pure SplitBill(total: Money, guests: Quantity): Money {
  return total / guests rounded HalfUp to 2;
}
```

Available rounding modes: `Ceiling`, `Floor`, `HalfUp`, `HalfDown`, `HalfEven`, `Truncate`, `Away`.

## 10. Contextual Functions & Capabilities

When a function needs system data like the current time or a correlation ID, declare it as `contextual` with a `using` clause.

```trulic ignore
contextual RecordPayment(order: Order, amount: Money): Order
  rejects OrderError
  using [Moment, CauseId]
  verify "Records payment timestamp" {
    (Order.Confirmed, 50.00, Moment: "2026-01-15T10:00:00Z", CauseId: "abc-123")
      is { Status: OrderStatus.Paid }
  }
{
  if (amount != order.Total) {
    reject OrderError.InvalidPayment(order.Total, amount);
  }

  return order with {
    Status: OrderStatus.Paid,
    Audit.UpdatedAt: Some(Moment),
  };
}
```

- `Moment` provides a frozen timestamp (not a live clock)
- `CauseId` provides a correlation identifier
- Capabilities are supplied by the host at the call boundary
- In verification blocks, capability values are supplied by label (`Moment: "..."`) or positionally, past the declared parameters in `using` order; a row that supplies neither observes the canonical defaults

Contextual functions remain deterministic — the same inputs always produce the same outputs.

## 11. Domain Events & Projections

**Events** are emitted from functions using `emit` and verified as part of the specification.

```trulic ignore
union OrderEvent {
  OrderSubmitted(OrderId: Uuid, CustomerId: Uuid, At: Instant)
  PaymentCaptured(OrderId: Uuid, Amount: Money, At: Instant)
}

contextual SubmitOrder(order: Order): Order
  rejects OrderError
  using [Moment]
  verify "Submit emits OrderSubmitted" {
    (Order.Draft, Moment: "2026-01-20T12:00:00Z")
      == Order.Draft with { Status: OrderStatus.Submitted }
      emits [
        OrderEvent.OrderSubmitted {
          OrderId: "11111111-1111-1111-1111-111111111111",
          CustomerId: "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb",
          At: "2026-01-20T12:00:00Z",
        }
      ]
  }
{
  match order.Status {
    Draft => {
      emit OrderEvent.OrderSubmitted(order.Id, order.CustomerId, Moment);
      return order with { Status: OrderStatus.Submitted };
    }
    _ => reject OrderError.InvalidStateTransition("NonDraft", "Submitted")
  };
}
```

**Read models** fold events into read-side state. A read model is a shape whose `transitions` block takes the event union's facts, in a group headed by the union's name: each event is a fact, and every arrow starts from `_`, the one state of the whole record.

```trulic ignore
shape CustomerDashboard {
  CustomerId: Uuid
  OrdersSubmitted: Integer
  TotalPaid: Money
  LastActivityAt: Option<Instant>

  transitions {
    init {
      CustomerId: Uuid.Empty,
      OrdersSubmitted: 0,
      TotalPaid: 0.00,
      LastActivityAt: None,
    }

    OrderEvent {
      OrderSubmitted evt: _ => with {
        CustomerId: evt.CustomerId,
        OrdersSubmitted: OrdersSubmitted + 1,
        LastActivityAt: Some(evt.At),
      }
      PaymentCaptured evt: _ => with {
        TotalPaid: TotalPaid + evt.Amount,
        LastActivityAt: Some(evt.At),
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
- `projection` is retired (`TRULIC2160`); `trulic compile fix` merges one into the shape of its name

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
  return item.Total * (1.0 - rate);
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

Shapes and unions can be parameterized with type variables.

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
    Items: products,
    PageNumber: 1,
    PageSize: 50,
    TotalCount: products.Length,
  };
}
```

## 14. Tags & Governance

Tags annotate fields and shapes with governance metadata — data classification, ownership, and capability restrictions.

```trulic
tag PII propagates
tag Secret propagates blocks [Logging]
tag Public

tag DataOwner {
  Team: String
  Contact: String
}
```

- `propagates` means the tag follows data through function calls
- `blocks [Capability]` prevents tagged data from flowing into specific capabilities
- Structured tags carry additional metadata fields

Apply tags to shapes, fields, and function parameters:

```trulic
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

Verify tag propagation in verification blocks:

```trulic
type Email: String

pure ExtractEmailDomain(email: @PII Email): String
  verify "Propagates PII tag" {
    ("alice@example.com") is "example.com" tagged [@PII]
  }
{
  return email.split("@")[1];
}
```

---

## 15. Boundary Patterns

Some domain rules depend on facts that Trulic functions cannot compute themselves — uniqueness across an aggregate boundary, an authorization check against an identity service, an availability lookup. These facts require I/O, and the closed capability set contains only `Moment`, `CauseId`, and `Collation`. The patterns in this section show how the host supplies the missing data so the rule itself still lives in Trulic.

### 15.1 Preconditions for Cross-Aggregate Facts

Uniqueness, authorization, availability, rate limits, and fraud signals cannot be expressed inside a `pure` or `contextual` function because their lookups are outside the closed capability set. The canonical pattern is:

**The host pre-computes the fact and passes it as an input; the rule itself lives in Trulic as a `check`.**

When a function depends on multiple facts, they are grouped into a `Preconditions` shape per function.

```trulic ignore
shape CustomerPreconditions {
  EmailUnique: Boolean
  AddressValid: Boolean
  CustomerBelowDailyLimit: Boolean
}

pure CreateCustomer(
  email: Email,
  name: String,
  pre: CustomerPreconditions
): Customer
  rejects CustomerError
  check pre.EmailUnique
    rejects CustomerError.EmailTaken
    because "Customer emails must be globally unique (Policy #14)"
  check pre.AddressValid
    rejects CustomerError.InvalidAddress
  check pre.CustomerBelowDailyLimit
    rejects CustomerError.DailyLimitExceeded
{
  return Customer { Email: email, Name: name };
}
```

The rules stay in Trulic with `because` rationale, closed rejection set, and verify obligations. The lookups stay in the host:

```csharp
// Host orchestration
var pre = new CustomerPreconditions(
    EmailUnique: !await db.Customers.AnyAsync(c => c.Email == email),
    AddressValid: await addressService.ValidateAsync(address),
    CustomerBelowDailyLimit: await rateLimiter.CheckAsync(customerId));

var result = Customers.CreateCustomer(email, name, pre);
```

#### When to use this

- Any rule whose truth value depends on data outside the aggregate being decided on.
- Any rule that needs an I/O capability Trulic does not provide (database, network, filesystem).
- Any rule a security or compliance reviewer must trace through the spec — bundling it in a host service hides it.

#### When *not* to use this

- The rule is computable from the inputs themselves. Use a normal `check` predicate.
- The fact is a capability Trulic provides (e.g. "now is past expiry" — use the `Moment` capability instead).

#### Verification

`Preconditions` shapes are ordinary Trulic shapes, so verification works without ceremony — tuple inputs feed the function under verification:

```trulic ignore
verify "Rejects when email is taken" {
  ("a@b.com", "Alice", CustomerPreconditions { EmailUnique: false, AddressValid: true, CustomerBelowDailyLimit: true })
    rejects CustomerError.EmailTaken
}
```

The spec is fully testable without any host integration.

### 15.2 Time-Based Rules and Scheduled Triggers

Many domain rules are not triggered by a synchronous user action — they're triggered by time advancing. Subscriptions renewing at period end, trials expiring after 30 days, pending orders auto-cancelling after 24 hours, customers being marked dormant after 90 days of inactivity. Each is a real domain rule with rejections, invariants, and transitions.

The canonical pattern splits the rule across two surfaces:

**Trulic owns** the predicate and the transition. The host owns the cadence, the query, and the orchestration.

#### What Trulic owns

1. **A predicate function** — `pure <Action>ShouldFire(entity: T, now: Instant): Boolean` — answering "is this entity due for this rule right now?"
2. **The transition itself** — the existing `pure` function or `transitions` block that performs the state change when the rule fires.

#### What the host owns

1. **The cadence** — how often the scheduler wakes up (every 5 min, hourly, daily at 02:00 UTC).
2. **The query** — which entities to load on each wake-up (`SELECT WHERE status = 'Active' AND activated_at < NOW() - 30 days`).
3. **The orchestration** — load matching entities, call the predicate, call the transition on those that fire, persist.

#### Example: trial expiry

```trulic ignore
shape Trial {
  Id: Uuid
  Status: TrialStatus
  ActivatedAt: Instant
  Plan: Plan

  example Active {
    Id: "11111111-1111-1111-1111-111111111111"
    Status: TrialStatus.Active
    ActivatedAt: "2026-01-01T00:00:00Z"
    Plan: Plan.Standard
  }

  example Cancelled {
    Id: "22222222-2222-2222-2222-222222222222"
    Status: TrialStatus.Cancelled
    ActivatedAt: "2026-01-01T00:00:00Z"
    Plan: Plan.Standard
  }
}

union TrialStatus { Active, Expired, Cancelled }

pure TrialShouldExpire(trial: Trial, now: Instant): Boolean {
  return trial.Status == TrialStatus.Active
      && now >= trial.ActivatedAt + 30.days;
}

pure ExpireTrial(trial: Trial): Trial
  rejects TrialError
  check trial.Status == TrialStatus.Active
    rejects TrialError.AlreadyExpired
{
  return trial with { Status: TrialStatus.Expired };
}
```

Host orchestration runs on its own cadence:

```csharp
// runs hourly via Hangfire / Quartz / cron
var now = DateTimeOffset.UtcNow;
var candidates = await db.Trials.Where(t => t.Status == TrialStatus.Active).ToListAsync();

foreach (var trial in candidates) {
    if (Trials.TrialShouldExpire(trial, now)) {
        var result = Trials.ExpireTrial(trial);
        if (result.IsOk) await db.SaveAsync(result.Value);
    }
}
```

The schedule, the SQL query, and the retry policy stay in the host where they belong. The "what is the rule" question — when does a trial expire, what state change does that produce, what rejections protect against double-expiry — lives entirely in Trulic and shows up in the generated living documentation.

#### Why two functions

The predicate is its own function so verification can exercise it directly. Verify blocks take tuple inputs and override example fields via `with`:

```trulic ignore
verify "Active trial expires after 30 days" {
  (Trial.Active with { ActivatedAt: "2026-01-01T00:00:00Z" }, "2026-01-31T00:00:00Z") == true
  (Trial.Active with { ActivatedAt: "2026-01-01T00:00:00Z" }, "2026-01-30T00:00:00Z") == false
  (Trial.Cancelled, "2030-01-01T00:00:00Z") == false
}
```

A predicate that conflates "is it time?" with "do the side-effects" would be untestable without a fake clock and a fake state machine.

#### "Thirty days" and "one month" are different types

`30.days` above is a `Duration`: an exact count of ticks, so it means the same
thing wherever it is added, and a `forall` claim over it is proven. "One month" is not
that. It means something only against a calendar, and what it means depends on
the day it is added to — so it is a `CalendarDuration`, it shifts a `Date` or a
`LocalDateTime` through `a.plus(span)` or `a.plusClamping(span)` rather than through
`+`, and Z3 refuses a `forall` claim over any of those, so it is at best
sampled. Keep the `verify` rows:
they execute.

Write "thirty days" when the rule means thirty days. Write
`CalendarDuration.Months(1)` when it means the same day next month — and then
choose between the two members, because 31 January has no same-day next month
and that is the whole reason there are two. [Language reference
§3.1](language-reference.md) states the split, the two answers, and the laws
that do and do not hold. §17.5 is the porting path for a host that was already
making the choice for you.

#### Related

- `Recurrence` as a first-class value type — distinct concern (what schedules look like as data); see backlog.
- For recurring rules that need cron-like cadence in the *spec*, capture the recurrence as input data the predicate reads, not as embedded scheduling logic.

### 15.3 Accumulating Boundary Validation

§15.1 covers the facts the host *gathers* before calling Trulic. This section covers the other half of the boundary: how the host *wraps raw input on its way in*. The domain core validates fail-fast — the first invalid value stops construction. A UX form, an API endpoint, or a CSV import needs the opposite: **every** error at once, anchored to where it occurred.

Generated boundary parsers offer two entry points.

- `Parse(input) → ParseResult<T>` — all errors at once.
- `ParseDraft(input) → ParseResult<Draft<T>>` — present-field validation for a draft.

The `input` is framework-agnostic untyped data — an `IReadOnlyDictionary<string, object?>` for a shape, `object?` for a scalar alias, `IReadOnlyList<object?>` for a list. JSON deserializers, form collections, and CSV rows all map onto it. Values may be boxed CLR primitives (as Newtonsoft, form, and CSV layers produce) or `System.Text.Json.JsonElement` (as `System.Text.Json` produces when deserializing to `object`) — the generated parser unwraps `JsonElement` scalars, objects, and arrays automatically. Numeric boundary conversion is exact. Boxed integers and supplied Decimal values retain their value; boxed float/double values are rejected as `InvalidFormat`, including integral ones. JSON number tokens retain their original text until exact conversion. Integer and Decimal fields reject values they cannot represent exactly. Rational fields accept exact decimal or fraction text; canonical output is fraction text, or whole-number text when the denominator is one. Exponent text is unsupported. No conversion recovers information lost before the boundary.

#### The contract

A `ParseError` carries a structural **`Path`**, a stable **`Code`**, an optional **`Message`**, and an optional **`Meta`** payload. A `ParseResult` carries the `Value` (populated iff there are no errors) and the `Errors` list. The full contract — schema, path format, error-code vocabulary, draft-mode rules, accumulation order — is locked in `docs/spec/parse-result.schema.json`, versioned in `docs/spec/parse-result.CHANGELOG.md`, with the code vocabulary in `docs/parse-codes.md`.

**Paths** mirror the language's deep-path syntax (language-reference §5.2) and use the field names verbatim: `""` is the root, `Email` a field, `Items[1].Quantity` a list element's field, `Tags["region"]` a map entry.

**Accumulation order** is deterministic: declaration order of fields, depth-first through nested shapes, index order through lists, lexicographic key order through maps. Cross-field shape-level checks accumulate *after* all per-field checks for that shape.

**Absent vs null.** For an `Option` field, `null` ≡ absent ≡ `None` — a present-but-null key and an omitted key are indistinguishable and both bind to `None`. This is the v1 boundary contract, matching how mainstream JSON serializers render an unset optional as an explicit `null`. (PATCH-style *clear-vs-leave-unchanged* is a distinct concern, not expressible through this collapse.) For a **required** field, `null` and absent likewise carry the same code — `MissingRequired`; they differ only in draft mode (see below).

Consider:

```trulic
type Sku: String
type Quantity: Integer
type Email: String
type Money: Rational

shape LineItem {
  Sku: Sku
  Quantity: Quantity   // type Quantity: Integer check value > 0 rejects InvalidQuantity
}

shape OrderForm {
  Email: Email                  // typed alias — failing its check yields InvalidEmail
  Items: List<LineItem>         // nested shapes, index-anchored
  Subtotal: Money
  Total: Money
  check Total >= Subtotal       // references two fields — a cross-field check
    rejects InvalidTotal
    because "Total cannot be less than subtotal"
}
```

For the input `{ Email: "nope", Items: [{ Sku: "OK", Quantity: 0 }], Subtotal: 50, Total: 10 }`, `Parse` returns **every** per-field failure, in order:

```json
{
  "IsSuccess": false,
  "Errors": [
    { "Path": "Email",             "Code": "InvalidEmail" },
    { "Path": "Items[0].Quantity", "Code": "InvalidQuantity" }
  ]
}
```

`InvalidEmail` and `InvalidQuantity` come from the typed aliases `Email` and `Quantity`. The code for a failed `check` is resolved **name-first**: a recognized standard name or the `Invalid<AliasName>` family is emitted verbatim; otherwise, for a single-subject check, an unambiguous predicate shape *rescues* a would-be `Custom:` to a standard code (a numeric range → `OutOfRange`, a `.Length` bound → `InvalidLength`, a required non-empty list → `EmptyList`); anything else is `Custom:<Kind>`. The full rule is in `docs/parse-codes.md`.

The cross-field `Total >= Subtotal` check is **deferred until the fields it references have parsed**: it runs only once `Total` and `Subtotal` are both present and well-formed. A failure on an *unrelated* field (a malformed `Email`) does **not** suppress it — you still see the totals violation in the same pass. When the referenced fields are well-formed but the invariant fails, it surfaces as a single root-anchored error:

```json
{ "IsSuccess": false, "Errors": [
  { "Path": "", "Code": "Custom:InvalidTotal", "Message": "Total cannot be less than subtotal" }
] }
```

`InvalidTotal` is a cross-field kind (not a typed-alias one, and cross-field checks are never predicate-inferred), so it surfaces as `Custom:InvalidTotal`.

**Unions** are encoded internally-tagged: `{ "$type": "Card", "Number": "…" }`. The `$type` value selects the variant; payload fields sit beside it. The variant name is synthesized into the error path (`payment.Card.Number`), and a missing or unknown `$type` is an `UnknownUnionTag` at the union's path with `Meta.availableTags` listing the legal variants.

#### Conforming by hand

While codegen is pending for a type, a host conforms by writing the wrapper directly — the same shape the generator emits:

```csharp
public static ParseResult<OrderForm> Parse(IReadOnlyDictionary<string, object?> input)
{
    var errors = new List<ParseError>();

    // Per-field, in declaration order.
    Email email = default;
    if (!input.TryGetValue("Email", out var rawEmail) || rawEmail is null)
        errors.Add(new ParseError("Email", "MissingRequired"));
    else if (rawEmail is not string s || !IsEmail(s))
        errors.Add(new ParseError("Email", "InvalidEmail"));   // PII field: no value in the error
    else
        email = new Email(s);

    // ... Items (index-anchored, recursing into LineItem.ParseAt), Subtotal, Total
    //     (each sets an ok-flag, e.g. subtotalOk / totalOk, on success) ...

    // Cross-field check runs once the fields it references have parsed.
    if (subtotalOk && totalOk && !(total >= subtotal))
        errors.Add(new ParseError("", "Custom:InvalidTotal", "Total cannot be less than subtotal"));

    return errors.Count == 0
        ? ParseResult.Success(new OrderForm(email, items, subtotal, total))
        : ParseResult.Failure<OrderForm>(errors);
}
```

Note the `@PII` discipline: an error for a PII-tagged field never carries the offending value in `Message` or `Meta` — and redaction **propagates through the subtree**, so a malformed value inside a `@PII` nested shape, list, or map is redacted too (its path and code remain, the value does not).

#### Draft mode

`ParseDraft` is for in-progress form input — the user hasn't filled everything yet, but each *filled* field must already be valid. It **skips** `MissingRequired` for **absent** fields, every cross-field check, and any check on an absent field; it **enforces** every check on present fields, nested-shape validation (recursively in draft), and union discriminator validation. An **explicit `null`** on a required field is *not* an unfilled field — it is an affirmatively-sent invalid value, so it is reported as `MissingRequired` even in draft mode.

Inspect `Draft<T>.Input` to read the original input. A dictionary key lookup distinguishes an omitted field from a field supplied as zero. Optional null and omission both bind to `None` during full validation.

Call `Draft<T>.Validate()` to run the full parser, including required-field and cross-field checks. On success, the result carries the domain value. Keep the host input unedited between calls. The generated parser retains the contents of sequences and JSON elements it consumes. Host-supplied generic element parsers must support both draft and full validation on the input they receive.

For the partial input `{ Email: "nope" }`, `ParseDraft` reports only the present-field failure — the missing `Items`, `Subtotal`, `Total` and the cross-field check are all silent:

```json
{ "IsSuccess": false, "Errors": [ { "Path": "Email", "Code": "InvalidEmail" } ] }
```

Draft mode is not "skip all validation" — that is not a mode, that is *don't call the parser*.

#### With generated parsers

The generated type exposes `Parse` and `ParseDraft` as `static` members. An enum exposes them on its boundary companion.

```csharp
ParseResult<OrderForm> result = OrderForm.Parse(rawInput);
ParseResult<Draft<OrderForm>> draft = OrderForm.ParseDraft(rawInput);
if (draft.IsSuccess)
{
    ParseResult<OrderForm> validated = draft.Value.Validate();
    if (validated.IsSuccess)
        Save(validated.Value);
}
```

#### Host integration

`ParseError.Path` deliberately uses the same dot-and-indexer convention as ASP.NET model-validation keys and RFC 7807 `ValidationProblemDetails`, so wiring the result into a framework's validation surface is a projection, not a translation. `ParseResult.ToErrorMap()` groups the errors by path into the shape those surfaces consume (keys ordered by first occurrence; values default to `Message ?? Code`):

```csharp
// Minimal API (RFC 7807 ProblemDetails)
app.MapPost("/orders", (IReadOnlyDictionary<string, object?> raw) =>
{
    var r = OrderForm.Parse(raw);
    return r.IsSuccess
        ? Results.Ok(r.Value)
        : Results.ValidationProblem(r.ToErrorMap().ToDictionary(e => e.Key, e => e.Value.ToArray()));
});

// MVC ModelState
foreach (var (path, messages) in OrderForm.Parse(raw).ToErrorMap())
    foreach (var message in messages)
        ModelState.AddModelError(path, message);
```

Pass a selector when you want the stable code rather than the rendered message — `ToErrorMap(e => e.Code)` keeps API responses contract-stable across versions.

The core stays framework-agnostic by design: `Trulic.Runtime` targets netstandard2.0 and never references a web framework, and the parsers are emitted without one. A ready-made `IModelBinder` / minimal-API binder is a host-side adapter (an opt-in satellite package or the few lines above), not generated code — keeping the language a domain kernel rather than coupling it to any one framework.

#### Related

- §15.1 covers the cross-aggregate-facts half of the boundary story; together the two sections form the complete boundary specification.

---

## 16. Authoring & Refactoring

The Trulic LSP (VS Code extension, or any LSP client) ships a refactoring suite built on a workspace-wide symbol graph. Every operation is all-or-nothing: when an edit cannot be applied safely it is refused with a `TRULIC5xxx` diagnostic naming the reason — never partially applied.

### Find All References

References work on every symbol kind: types, functions, fields, union variants, tags, modules, examples, and `fulfills` spec IDs. Each reference carries a usage kind (type position, value position, in pattern, in with-expression, in verify block, import, tag application). In VS Code, *Trulic: Find All References* populates the **Trulic References** view grouped by usage kind; `fulfills` IDs group every declaration that fulfills a given spec.

### Rename

Renaming rewrites the definition and every reference across all modules in the workspace, including imports, patterns, and with-expressions. Renaming a module also renames its `.trulic` file (when the file follows the last-segment naming convention and the client supports file operations). Applied renames append to `.trulic/renames.json` (see `docs/spec/rename-manifest.schema.json`) so external tooling can follow.

Rename refuses, with the offending name and location:

| Refusal | Code |
|---|---|
| Built-in types and intrinsics | `TRULIC5001` |
| Symbols defined outside the workspace root (stdlib, vendored libraries) | `TRULIC5002` |
| `fulfills` spec IDs (owned by external systems) | `TRULIC5003` |
| The new name collides with a visible declaration | `TRULIC5004` |
| The new name violates Trulic naming conventions | `TRULIC5005` |
| The symbol has more than one declaration with the same name (duplicate declarations, or same-named bindings in sibling scopes) | `TRULIC5010` |

### Move

Moving a top-level declaration to another module cuts its full span (doc comments, tags, nested examples and verifies) and inserts it into the target, adjusting imports everywhere: the target gains imports for the declaration's dependencies, the source gains an import if it still uses the declaration, consumers' selective imports split between old and new homes, and emptied imports are stripped. Moves refuse when the target is an extern module (`TRULIC5007`) or when the move would create an import cycle (`TRULIC5006`, naming the cycle).

### Extract

- **Extract type alias** — on a function `check` clause constraining a single parameter: the check becomes a named `type` alias (rewritten over `value`), the parameter is retyped, and every structurally identical check in the module is replaced the same way.
- **Extract function** — on a selected expression: free variables become typed parameters and the new function's kind follows the selection's capability footprint (`contextual` carrying the capability when the selection touches one, `pure` otherwise).

### Convert `if`-reject to a precondition `check`

An imperative guard at the top of a function body —

```trulic ignore
pure AddItem(order: Order, item: LineItem): Order
  rejects ItemLimitError
{
  if (order.Items.Length >= 10) {
    reject ItemLimitError.TooManyItems { Count: order.Items.Length + 1, Limit: 10 };
  }
  return order with { Items: order.Items.add(item) };
}
```

— says the same thing as a declarative `check` precondition, but hides it from the generated docs, from structured error-data inference, and from proof lowering. The analyzer flags such guards (`TRULIC6001`/`TRULIC6002`, advisory `note` severity) and suggests the rewrite:

```trulic ignore
pure AddItem(order: Order, item: LineItem): Order
  rejects ItemLimitError
  check order.Items.Length < 10 rejects ItemLimitError.TooManyItems { Count: order.Items.Length + 1, Limit: 10 }
{
  return order with { Items: order.Items.add(item) };
}
```

The fix negates the guard condition (`>= 10` → `< 10`) and converts stacked guards in source order. The function must declare a `rejects` clause. A movable predicate cannot emit or propagate a rejection. The fix inlines a leading `let` only when the guard is its sole consumer and the initializer is safe to delay or repeat. Compound conditions (`a && b`, `TRULIC6003`) and `if`/`else if` reject chains (`TRULIC6004`) receive advice for manual conversion.
Analysis withholds a conversion and its advice when the guard or its leading
`let` bindings contain an error, or when the proposed check fails analysis.
For a guard that raises a `let` binding, analysis judges the rejection in the
proposed check after it inlines the binding.

Apply it from the editor with the **Convert to precondition check** quick-fix, or across a tree with `compile fix` (in place by default, or `--check` to list what would change). Either path reprints the file canonically. Setting `TRULIC6001` or `TRULIC6002` to `none` in the `diagnostics` section of `trulic.json` hides the note. Both conversions remain available.

---

## 17. Migrations

A migration section states what a breaking change asks you to do. Each one
names the release that carries it and the ADR that decided it.

### 17.1 The time types: `DateTime` becomes `Instant`

ADR-0029 replaced the time type set. `DateTime` named one exact point in time,
and the name said it carried a date. Now `Instant` names the point, and
`LocalDateTime` names a `Date` and a `Time` with no zone. (That release spelled
the zoneless type `DateTime` too; #1246 renamed it, §17.6.)

| Before | After | Why |
| :--- | :--- | :--- |
| `At: DateTime` (a point in time) | `At: Instant` | The type kept its meaning and its `System.DateTimeOffset` host mapping. Only the name moved. |
| *no such type* | `Label: LocalDateTime` | A `Date` and a `Time` with no zone. It maps to `System.DateTime` with `Kind.Unspecified`. |
| `When: ZonedDate` | *withdrawn* | No program could name it. `SymbolTable` never held it. |
| `at + span` over `DateTime` | `at + span` over `Instant` | The arithmetic table moved with the name. `TRULIC2107` names `Instant` now. |
| `pure Gap(): Duration { return "00:15:00"; }` | unchanged, and `d >= "00:15:00"` also works | A string literal now reads as the other operand's type in a comparison. |
| `Date("2026-01-01")` emitted an undefined name | `Date("2026-01-01")` is a literal | Every time type has a literal spelling, matching what `.Text` prints. |

**The compiler cannot find your leftovers. Read this first.**

In the ADR-0029 release `DateTime` stayed a built-in name, so a field left
unrenamed kept compiling and meant a zoneless label with a different host type.
Since #1246 it is a foreign spelling, and every leftover is `TRULIC2159`, which
names `LocalDateTime` and `Instant`. The rename is still a MECHANICAL edit you
do first, because only you know which of the two each one meant.

Four codes catch most leftovers. `TRULIC2107` catches arithmetic over the
renamed pair — including `DateTime + Duration`, which is what a migrant reaches
for first. `TRULIC2109` catches a zoned literal in a `LocalDateTime` position.
`TRULIC2114` catches a `Date` or `Time` literal whose text names no value.
`TRULIC2115` catches a `LocalDateTime` value in an `Instant` slot, and that is the
one worth reading twice: before it existed the pair COMPILED, through a host
conversion that reads `TimeZoneInfo.Local`, so a stray `DateTime` field feeding
an `Instant` slot invented a zone and moved the value with no diagnostic on
either side. That is the leftover that used to cost the most and now costs the
least.

**A leftover with none of those is still silent, and there are fewer of them.**
A bare field that never meets a declared `Instant` slot, never appears in
arithmetic and carries no literal changes meaning and reports nothing. Two gaps
are worth knowing: a value that reaches its slot through an ALIAS is not judged
(language-reference §3.1 says why), and a branch merge is typed by the host's
common-type rule rather than by a declaration, so
`if (c) { instant } else { label }` still invents a zone. Rename by hand, and
count.

**Do this, in order.**

1. Count the occurrences first. `grep -row 'DateTime' --include='*.trulic' .`
   piped to `wc -l` gives the number you must account for. `-w` matches the
   WHOLE WORD, so a name such as `DateTimeStamp` is not counted.
2. Rename every WHOLE-WORD `DateTime` to `Instant`, mechanically. A plain `sed`
   over the substring renames `DateTimeStamp` too. Before this release no
   zoneless type existed, so every occurrence meant a point in time.
3. Compile, and read the four codes above. `TRULIC2001` catches `ZonedDate`,
   which no program could name anyway.
4. Look at each host seam that feeds an `Instant`. Nothing changed there. The
   value must still carry its own offset, and `MissingTimeZone` still names the
   refusal.
5. Now write `LocalDateTime` where a value is a LABEL rather than a point. An
   opening time on a contract, or a local timestamp a report prints. Remove the
   `System.DateTime.SpecifyKind` call at that seam, because the boundary accepts
   the host `Kind.Unspecified` value there.
6. A `LocalDateTime` literal must state no zone. A zone in one is `TRULIC2109`.
7. Count again, with the same command. It finds none: every `DateTime` left is
   a leftover, and `TRULIC2159` reports it.

**What did not change.** `Date`, `Time` and `Duration` keep their names, their
host types and their rules. Every ADR-0022 ingress rule follows `Instant`.

### 17.2 Zones: the host stops pre-computing the calendar

ADR-0029 added `Zone`, `DayOfWeek` and the civil components. Before them a rule
could not read a calendar at all. So the host computed "is this Sunday after
02:00 in Stockholm" and passed the answer in as a parameter. The rule now
states the question, and it states the zone with it.

| Before | After | Why |
| :--- | :--- | :--- |
| `pure InWindow(isSunday: Boolean, hour: Integer): Boolean` | `pure InWindow(at: Instant, zone: Zone): Boolean` | The host pre-computed the day and the hour. The rule now reads them, and the document names the zone. |
| a host `TimeZoneInfo` lookup | `Zone.Of("Europe/Stockholm")` | The identifier is checked against the bundled release at compile time. |
| a host offset constant | `Zone.FixedOffset(2, 0)` | Total, and it reads no bundled data. |
| `nextMonth.AddMonths(1).AddDays(-1)` in the host | `d.EndOfMonth` | Neither `EndOfMonth` nor `DaysInMonth` needs a `CalendarDuration`. §17.5 covers the shifts that do. |

**State the zone once for each rule.**

```trulic ignore
pure InDeletionWindow(at: Instant, zone: Zone): Boolean {
  let local = at.in(zone);
  return local.Date.DayOfWeek == DayOfWeek.Sunday
      && local.Time >= Time("02:00:00");
}
```

`at.in(zone)` is total, and it gives a `LocalDateTime` — a `Date` and a `Time` with
no zone. Every component then hangs off that label, so the zone appears one
time for each rule rather than one time for each component. Writing `.in` on a
`Date`, a `Time` or a `LocalDateTime` is `TRULIC2111`: those types carry no zone
already.

**Do this, in order.**

1. Find every rule that takes a pre-computed calendar fact — a weekday flag, an
   hour number, a "start of month" date. Each one is a rule the host was
   holding.
2. Replace those parameters with one `at: Instant` and one `zone: Zone`.
3. Write the civil test in the rule, through `at.in(zone)`.
4. Delete the host pre-computation, and pass the zone instead. The host builds
   it with `Zone.Of(id)`, which gives null for an identifier the bundled
   release does not carry.
5. Read the generated document. A business reader now sees `zone: Zone` in the
   signature, so "Sunday 02:00" names a zone.
6. Rename a type of yours named `Zone` that another module imports. An
   import of one is `CS0104` (#653, #812). A type only your own module uses
   emits fine. A `trait Zone`, a `tag Zone` or a value named `Zone` is
   `TRULIC2110` at analysis.

**Your zone answers come from Trulic, not from the machine.** The runtime
embeds an IANA release and reads no operating-system zone data. So two machines
that run one build agree. Seven host routes to the machine's zone are refused for
an `extern`. An `extern` therefore cannot reach past the bundled set. The
release version is recorded in the emitted verification manifest. Expect that version to move when the toolchain does.
Expect a rule near a transition date to move with it.

### 17.3 Time proofs: a window can now be proved

ADR-0029 put the time types on the whole-number sort, so timeline arithmetic is
linear integer arithmetic and it discharges. Before this release the encoder had
no arithmetic for a window at all. A rule whose body subtracted two instants
could not carry a `proof` block (since #922, a `verify … forall` block). The obligation reported `TRULIC3007`, and the
build failed.

| Before | After | Why |
| :--- | :--- | :--- |
| a `proof` over `Instant - Instant` failed the build | it discharges | The time types encode as whole numbers. |
| `unit * count` was `TRULIC2107` | `unit * count` is a `Duration` | A window scales by a whole count, and the product keeps every tick. |
| a day count came from the host | `today.daysUntil(due)` | Total, exact, and provable. |
| `n / 3 rounded Floor to 0` was refused for a Decimal reason | it discharges | The refusal now reads the operand type (#807). |
| a `proof` over `at.in(zone)` reported an encoder error | it refuses, in Trulic words | A zone carries a table of transition dates. |

**Bound the input, or Z3 refuses.** `Verified` promises no defect is
reachable (ADR-0009). An `Instant` holds far less than an `Integer`, and the host
throws `ArgumentOutOfRangeException` on a shift past the end of it. `checked`
does not catch that one. So Z3 refuses a claim over an unbounded shift rather than
proving it, the hint names the `Instant` range, and the claim is at best sampled.

Bound the result against another timeline **parameter**, in a `where` clause or
a `check` precondition. No timeline literal encodes at this tier (#828), so a
bound against `"2100-01-01T00:00:00Z"` reports `TRULIC3007` instead. Take a cap
as a parameter and state the claim between the two:

```trulic ignore
verify "a capped window never leaves the timeline" forall (at, a, b, cap)
  where ((a <= b) && ((at <= cap) && ((b - a) <= (cap - at)))) {
  (at, a, b, cap) >= at
}
```

`Instant - Instant` needs no bound. A `Duration` spans the whole 64-bit tick
range, so the difference of two instants cannot leave it.

**Do this, in order.**

1. Add a `verify … forall` block to a rule whose body does timeline arithmetic. Start with
   an ordering claim, which needs no window literal.
2. Read the outcome. An overflow counterexample, or a `TRULIC3016` naming
   overflow, asks for a bound, not for a rewrite: until then the claim fails or
   is sampled, not proven.
3. Replace a host day count with `daysUntil`, and prove the sign of it.
4. Replace a host window multiplication with `Duration * Integer`. The host
   version used a `double` and dropped ticks past 2^53.
5. Leave a zone conversion in a `verify` row. Z3 refuses a `forall` claim over
   one, and the refusal says why.

**No `Duration` literal is encoded at the proof tier.** Write `now - now` for
the zero window. You can also state the claim between two parameters. #828
records the gap, and it covers every timeline literal, not the window alone.

### 17.4 Going up: a label plus a zone is not always an instant

ADR-0029 added the conversion UP, and it rejects. Before it, a rule that held a
civil label and needed a point on the timeline had no spelling at all — the
value had to arrive as an `Instant`. The host has a spelling, and that is the
problem: `System.DateTime` converts to `DateTimeOffset` implicitly by reading
`TimeZoneInfo.Local`, so the same brownfield line answers differently on two
machines.

| Before | After | Why |
| :--- | :--- | :--- |
| a host implicit `System.DateTime` → `DateTimeOffset` | `local.at(zone)` | The zone is stated, and the machine never supplies it. |
| a host `TimeZoneInfo.ConvertTimeToUtc`, which throws on a gap | `rejects DaylightSavingFault` | The failure is a value the caller handles, not an exception. |
| a host conversion that silently picks standard time in an overlap | `AmbiguousByDaylightSaving` | Neither of the two instants is an answer the caller stated. |
| a host `TimeZoneInfo.IsInvalidTime` / `IsAmbiguousTime` guard | the rejection kinds | The guard was optional. The kinds are the contract. |

**Declaring the channel means demonstrating it.**

```trulic ignore
pure StartOfBillingDay(local: LocalDateTime, zone: Zone): Instant
  rejects DaylightSavingFault
  verify "a label the zone names one instant for" {
    (LocalDateTime("2026-06-11T02:30"), Zone.Of("Europe/Stockholm"))
      == Instant("2026-06-11T00:30:00Z")
    (LocalDateTime("2026-03-29T02:30"), Zone.Of("Europe/Stockholm"))
      rejects DaylightSavingFault.SkippedByDaylightSaving
    (LocalDateTime("2026-10-25T02:30"), Zone.Of("Europe/Stockholm"))
      rejects DaylightSavingFault.AmbiguousByDaylightSaving
  }
{
  return local.at(zone);
}
```

This rule takes a zone parameter, so it owes a row for each daylight-saving
kind. A fixed zone has no gap or overlap. Calls with `Zone.Utc` or
`Zone.FixedOffset(hours, minutes)` need only happy-path verification.
[Contract Rejection Obligations](language-reference.md#661-contract-verification-obligations)

**Do this, in order.**

1. Find every host conversion from a zoneless label to an instant. Search for
   `ToUniversalTime`, `ConvertTimeToUtc`, `DateTimeOffset(` over a
   `System.DateTime`, and any assignment that relies on the implicit
   conversion.
2. Decide, for each, what the rule should do with a label the zone names no
   single instant for ([language-reference §3.1](language-reference.md) states
   which labels those are and what each spelling gives). There are only three
   answers: reject, take the earlier, take the later.
3. Write `local.at(zone)` where the answer is "reject". Declare
   `rejects DaylightSavingFault` when the argument keeps the channel.
   [Zone constructor rules](language-reference.md#31-primitives)
4. Write `local.atEarlier(zone)` or `local.atLater(zone)` where the answer is a
   policy. Both are total, so the rule declares no channel.
5. Add two rejection rows when the rule propagates `DaylightSavingFault`.
   Pick gap and overlap dates in the zone the rule uses.
6. Read a member off the conversion directly, or bind it with a `let` first;
   both propagate any rejection the call can produce
   (`probes/860-a-rejecting-call-rendered-in-place`, language-reference §4.3).

**What a caller can do with the fault.** There are three spellings:

```trulic ignore
/// PROPAGATE. The caller states the same channel and the kinds travel up.
pure BillingWindowStart(local: LocalDateTime, zone: Zone): Instant
  rejects DaylightSavingFault
{
  return StartOfBillingDay(local, zone);
}

/// CHOOSE. No channel, because the rule states which of the two it wants.
pure BillingWindowStartOrEarlier(local: LocalDateTime, zone: Zone): Instant
{
  return local.atEarlier(zone);
}
```

The third is to HANDLE the kinds in place. A `match` over the conversion is the
handling form (language-reference §4.2): an arm names each kind, and a lowercase
name binds the instant. The rule then declares no channel.

```trulic ignore
/// HANDLE. Each kind has its own answer, and the instant reaches `start`.
pure BillingWindowStartOr(local: LocalDateTime, zone: Zone, fallback: Instant): Instant
{
  return match local.at(zone) {
    SkippedByDaylightSaving => fallback
    AmbiguousByDaylightSaving => local.atEarlier(zone)
    start => start
  };
}
```

`probes/860-match-handles-a-rejecting-call` holds the form over the conversion
and over an ordinary rejecting call.

**A `LocalDateTime` still does not fit an `Instant` slot** (`TRULIC2115`). That is
deliberate and it does not change here: the conversion is a spelling an author
writes, never one the compiler supplies.

### 17.5 Month arithmetic: the host stops choosing for you

ADR-0029 added `CalendarDuration`. Before it, a rule that had to shift a date by
months could not say so, so the host did it — and the host chose an answer for
"31 January plus one month" without being asked. `System.DateTime.AddMonths` clamps.
Nothing at the seam records that the choice was made, and nothing distinguishes
a rule that wanted the clamp from one that would rather have refused.

| Before | After | Why |
| :--- | :--- | :--- |
| `start.AddMonths(n)` in the host | `start.plusClamping(CalendarDuration.Months(n))` | The clamp is now the member's NAME, so the document says which answer the rule took. |
| `start.AddMonths(n)` where a short month is a business error | `start.plus(CalendarDuration.Months(n))`, with `rejects CalendarShiftFault` | The refusal is a value the caller handles, and a `verify` row has to produce it. |
| `start.AddYears(n)` | `start.plusClamping(CalendarDuration.Of(n, 0, 0))` | A year is twelve months, so one span spells both. |
| `new System.DateTime(y, m, 1)` and `System.DateTime.DaysInMonth(y, m)` in the host | `d.StartOfMonth`, `d.EndOfMonth`, `d.DaysInMonth` | These arrived at #795 and need no span. |
| a host month difference | `a.calendarDurationUntil(b)` | Whole months first, then the days left over, both counts one sign. |
| `date + span` | `TRULIC2107` | An operator has room for one answer, and this question has two. |

**The two members are the decision, and the names are the record.**

```trulic ignore
/// A notice period that must land on a real date, or say it cannot.
pure NoticeExpiry(served: Date, months: Integer): Date
  rejects CalendarShiftFault
  verify "a short month has no 31st" {
    (Date("2026-01-31"), 1) rejects CalendarShiftFault.NoSuchDayInMonth
    (Date("2026-01-15"), 1) == Date("2026-02-15")
  }
{
  return served.plus(CalendarDuration.Months(months));
}
```

Rolling over to 1 March is not on offer, and that is deliberate — see
[language-reference §3.1](language-reference.md). If your host code rolled
over, the port is a real decision rather than a rename: pick the clamp or the
refusal, and write which one down.

**Do this, in order.**

1. Find every host `AddMonths` and `AddYears` on a value that reaches the
   domain. Each one is a rule the host was holding, and each one already made
   a choice.
2. For each, ask what the domain wants when the shifted month is short. There
   are two answers, and both have a name.
3. Write `plusClamping` where the last day of the short month is right — a
   subscription renewal, a monthly report boundary.
4. Write `plus` where a missing day is a business error. When the argument
   keeps the channel, declare `rejects CalendarShiftFault` and add a `verify` row
   that produces the kind. Use `plus` with `CalendarDuration.Days(days)` for a
   day-only span. [Calendar span constructor rules](language-reference.md#31-primitives)
5. Replace a host month difference with `a.calendarDurationUntil(b)`. Over a
   `Date` it is the inverse of `plusClamping`, so a round trip through the two
   lands back on `b`. Over a `LocalDateTime` it lands on `b`'s DATE wearing the
   receiver's clock — a span carries no time of day, so the clock is never
   restored by the round trip.
6. Do NOT reach for `CalendarDuration.Days(n)` where you want a day count.
   `a.daysUntil(b)` counts days, is total and exact, and the proof tier
   discharges it. A span is for shifting, not for counting.
7. Expect Z3 to refuse a `forall` claim over any of the three members. A month
   is not a fixed number of days, so no linear term gives the shifted label.
   Keep the `verify` rows: they execute.

**`match served.plus(span) { NoSuchDayInMonth => …  shifted => … }` is the
third option**, as it is for `.at(zone)` (§17.4): the handling form
(language-reference §4.2) answers the kind in place and binds the shifted date
(`probes/798-match-handles-a-calendar-shift`). A shift chained onto a member or
passed as an argument propagates like a bound one:
`probes/798-a-rejecting-shift-chained-and-passed` re-takes both.

**Rolling over IS reachable, and you write it yourself.** `plusClamping` then
`clamped.Day < served.Day` tells you the shift clamped, because a clamp is the
only way the day can shrink. From there the roll-over is
`clamped.plus(CalendarDuration.Days(1))`. The language does not offer it as a
third member, and this is why it does not have to.

**A span never touches an `Instant`.** An instant is a point on the timeline and
carries no calendar. Project it down with `.in(zone)` first, shift the label,
and convert back up with `.at(zone)` — which states the zone the calendar
question needed all along.

### 17.6 One whole number, one spelling per built-in

[ADR-0038](adr/0038-one-spelling-per-built-in.md) (#1246) left one whole-number
type, `Integer`, and gave each built-in exactly one spelling. `Int64`, `Int32`
and `Byte` are gone, and `DateTime` is spelled `LocalDateTime`.

| Before | After | Why |
| :--- | :--- | :--- |
| `Local: DateTime` | `Local: LocalDateTime` | The same zoneless label, the same host type (`System.DateTime`, `Kind.Unspecified`) and the same literal forms. Only the name moved, so a .NET reader does not take it for a point in time. |
| `Count: Int32`, `Big: Int64` | `Count: Integer` | One whole number. Every `Integer` is a `long` in C#. |
| `type Port: Int32` | `type Port: Integer check value >= 0 && value <= 65535 rejects …` | A range the rule cares about is a `check` clause, which the constructor runs and a proof reads. |
| `b: Byte` | `b: Integer` | `Bytes.get` gives an `Option<Integer>` in 0..255, and `Bytes.contains` takes an `Integer`. A `Bytes` literal `[0x00, 0xff]` is unchanged; `[256]` is `TRULIC2142`. |

**Do this, in order.**

1. Run `trulic compile fix`. It renames every `DateTime` in a type position and
   at a literal head to `LocalDateTime`, and declines in a system that declares
   a `DateTime` of its own.
2. Compile. Each width left is `TRULIC2159`, and its message says to write
   `Integer` and bound it with a `check` clause. Write the bound only where the
   domain has one: a wire format, a host column, a port number.
3. Look at each host seam. A value that was an `int` or a `byte` is a `long`
   now. Where a host API takes an `int`, cast in the adapter: the alias's
   `check` has already bounded the value, so `repo.Find((int)id.Value)` cannot
   overflow.

**What did not change.** `Integer` keeps its 64-bit run-time range and its
unbounded proof reading (ADR-0008). `Decimal`, `Instant`, `Date`, `Time`,
`Duration` and the rest keep their names, their host types and their rules.

## Next Steps

- [Language Reference](language-reference.md) — full syntax and type system specification
- [Design Philosophy](design-philosophy.md) — core principles and design decisions
- [Architecture & Tooling](architecture.md) — compiler pipeline and host integration
