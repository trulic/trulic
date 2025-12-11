# Trulic Language Specification (v1.3)

**Status**: Draft

A pure, contract-driven specification language designed for narrative readability and rigid logical guarantees. The name derives from Truth + Logic.

## 1. Core Principles

- **Total Purity**: All logic defined in Trulic is pure. Functions are deterministic and side‑effect free.
- **Contract‑First**: Behavior is defined via explicit preconditions (`validates`) and data invariants (`rules`).
- **Narrative Syntax**: Function signatures and invocations use prepositional parameters to mimic natural language.
- **No Traps (System Failures as Data)**: Execution never crashes. "Exceptions" (like overflow or division by zero) are modeled as first‑class `SystemError` values that propagate automatically.
- **Implicit Context**: A strictly defined, minimal `context` object provides frozen system metadata (Time, Trace ID). It cannot be extended.
- **Output Guards**: Type invariants are enforced at the return boundary of functions, not during intermediate construction.

## 2. File Structure & Modules

- **Extension**: Source files use `.trulic`.
- **Module Definition**: Files declare a module namespace.
- **Visibility**: Types and functions are `public` by default; `private` restricts usage to the current module.

```trulic
module Finance.Banking

import Finance.Common as Common {
  types: [Currency]
}
```

### 2.1 The Implicit Context

Trulic eschews explicit I/O. Every execution environment provides a global, immutable system variable named `context`.

- **Definition**: The structure is fixed by the Trulic runtime and cannot be extended by the user.
- **Usage**: The `context` variable is automatically available inside every pure function and rule scope.

```trulic
// Fixed System Definition (cannot be modified)
shape Context {
  // The "effective time" of the transaction.
  // Frozen at the start of execution; does not tick.
  moment: DateTime

  // The unique identifier for the current request/transaction.
  // Used as a root for deterministic UUID derivation.
  traceId: Uuid
}
```

## 3. Type System

Trulic employs a structural type system with strict primitive definitions.

### 3.1 Primitives

- `Integer`: 64‑bit signed whole numbers.
- `Decimal`: 128‑bit strict fixed‑point arithmetic (IEEE 754‑2008).
- `Byte`: 8‑bit unsigned integer.
- `Date`: ISO‑8601 `YYYY‑MM‑DD`.
- `Time`: ISO‑8601 `HH:MM:SS[.fffffffff]`.
- `DateTime`: ISO‑8601 `YYYY‑MM‑DDTHH:MM:SS[.fffffffff]Z` (UTC).
- `Uuid`: Canonical RFC 4122.
- `Duration`: Signed 128‑bit integer nanoseconds.
- `Boolean`: `true` or `false`.
- `String`: UTF‑8 immutable text sequences.

### 3.2 Constrained Aliases

Aliases impart semantic meaning to primitives and can enforce validation logic.

- **Syntax**: `type <Name>: <BaseType> check <Condition> else <Error>`
- **Behavior**: `check` acts as an Output Guard. It is enforced when a function returns a value of this type.

```trulic
// Simple Alias (Semantic only)
type AccountId: String

// Constrained Alias (Validation logic)
type ZipCode: String
  check value.length == 5 else InvalidFormat("Zip must be 5 chars")

type Age: Integer
  check value >= 18 else AgeRestricted("Must be an adult")
```

### 3.3 Unions (Sum Types)

Unions allow data to take on distinct forms. They enable representing mutually exclusive states.

- **Syntax**: `union <Name> { Variant1, Variant2(Type), ... }`
- **Exhaustiveness**: `match` must handle all variants.
- **Equality**: Structural matching of variant + payload.

```trulic
union PaymentMethod {
  Cash
  Check(number: Integer)
  Card(info: CardInfo)
}
```

### 3.4 Optionality

Built‑in `Option<T>`:

- `Some(T)`, `None`.
- Used for optional fields or return values.
- Must be handled via `match`.

```trulic
shape Customer {
  id: Uuid
  middleName: Option<String>  // Explicitly optional
}

let name = match customer.middleName {
  Some(n) => n
  None    => ""
}
```

### 3.5 System Failures ("No Trap" Guarantee)

```trulic
error SystemError {
  MathOverflow
  DivisionByZero
  IndexOutOfBounds
  InvalidCast
}
```

- **Implicit Compatibility**: `SystemError` is implicitly part of all `Result` unions.
- **Automatic Promotion**: Arithmetic or array access failures automatically produce `SystemError`.
- **Handling**: Callers may pattern match or propagate.

### 3.6 Shapes & Deferred Validation

Shapes define `rules` (invariants). Validation is deep and recursive.

Rules enforce:

1. The value itself (Shape or Alias)
2. Nested Shapes/Aliases inside Unions/Options
3. Nested Shapes/Aliases inside Lists/Maps

If any rule fails, the entire `Ok` value becomes an error.

```trulic
shape TransferParams {
  amount: Money
  ledger: Map<AccountId, Money>

  rules {
    // Scalar Check
    check amount > 0 else InvalidAmount("Must be positive")

    // Collection Validation (forall)
    check forall id in ledger: ledger[id] >= 0
      else NegativeBalance("Ledger contains overdrafts")

    // Collection Validation (exists)
    check exists id in ledger: ledger[id] > 1000.00
      else LowVolume("Must have at least one VIP account")
  }
}
```

### 3.7 Collection Operations

Pure operations for `List<T>` and `Map<K,V>`:

- **Map Determinism**: Iteration is strictly sorted by key.
- **Safe Access**: Dangerous lookups return `Option<T>`.

Standard:

- `.get(key)`
- `.first()`
- `.map(fn)`, `.filter(fn)`, `.fold(seed, fn)`, `.contains(val)`

Aggregate:

- `.sum()`
- `.min()`, `.max()`
- `.any(fn)`, `.all(fn)`

### 3.8 UUID Operations

Trulic uses deterministic derivation.

```trulic
Uuid.derive(parent: Uuid, tag: String): Uuid
```

Example:

```trulic
let newId = Uuid.derive(context.traceId, "audit-entry-1")
```

## 4. Pure Functions

Functions return `Result<Success, Error>`.

### 4.1 Signature & Fixed Order

Parameters use prepositional syntax for strict ordering.

```trulic
pure Transfer(
  amount: Money,
  from: AccountId,
  to: AccountId,
  using: Accounts
): Result<Accounts, TransferError>
{
  ...
}
```

**Invocation Shorthand**: If a variable passed as an argument has the same name as the parameter label, it can be written once.

```trulic
// Instead of: when Transfer amount amount from from to to using state
when Transfer amount from to using state
```

### 4.2 Preconditions

```trulic
pure ApplyDiscount(
  amount: Decimal,
  rate: Decimal
): Result<Decimal, ValueError>
  check amount >= 0 else InvalidAmount("Amount must be positive")
  check rate >= 0.0 and rate <= 1.0 else InvalidRate("Rate must be 0.0 to 1.0")
{
  return amount * (1.0 - rate)
}
```

### 4.3 Body & Execution

```trulic
{
  // Implicit context access
  let isHoliday = context.moment.month == 12
  if isHoliday {
    fails TransferError.HolidayLockdown("No transfers in December")
  }

  let total = amount + using.ledger[from]

  let fee = match using.plan {
    Standard => 0.00
    Premium(discount) => 0.00 - discount
    _ => 5.00
  }

  let newLedger = using.ledger
    .set(from, using.ledger[from] - amount - fee)
    .set(to, using.ledger[to] + amount)

  return using with { ledger = newLedger }
}
```

## 5. Scenarios (Verification)

Scenarios act as executable specs.

### 5.1 Syntax

Setup uses chained `and`.
Context is optional.
`result` is an implicit variable for the output of `when`, unless overridden.

```trulic
scenario "Valid Transfer" {
  given Context {
    moment = 2023-12-25T10:00:00Z
  }

  and StandardState
  and ExtraFixture

  when Transfer amount 100.00 from "A" to "B" using state

  then result.ledger["A"] == 900.00
  and  result.ledger["B"] == 600.00
}
```

### 5.2 Asserting Failures

```trulic
scenario "Transfer too much" {
  given StandardState

  when Transfer amount 9999.00 from "A" to "B" using state

  fails InsufficientFunds
}
```

### 5.3 Parameterized Scenarios and override `result`

Table‑driven tests expand into multiple runs.

```trulic
scenario "Parameterized transfers"
  | amount | from | to |
  |  50.00 | "A" | "B" |
  | 150.00 | "B" | "A" |
{
  given StandardState

  when transferred = Transfer amount from to using state

  then transferred.ledger[from] <= 1000.00
}
```

## 6. Fixtures

Reusable constants for scenarios.

### 6.1 Definition & Inheritance

```trulic
fixture StandardState {
  state = Accounts {
    ledger = { "A": 1000.00, "B": 500.00 }
  }
}

fixture PromoState includes StandardState {
  promoActive = true

  state = state with {
    // delta updates
  }
}
```
