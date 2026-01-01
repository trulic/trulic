# Trulic Language Specification (v1.8)

**Status**: Architecture Lock (Targeting .NET / C#)

A pure, contract-driven specification language designed for narrative readability and rigid logical guarantees. The name derives from **Truth + Logic**.

## 1. Core Principles

- **Total Purity**: All logic defined in Trulic is pure. Functions are deterministic and side‑effect free.
- **Contract‑First**: Behavior is defined via explicit preconditions (`check`) and data invariants (`rules`). Validation is **fail-fast**; only the first failing invariant is reported.
- **Verified Builds (Compile-Time Testing)**: Scenarios are not unit tests that can be skipped. They are **compiler assertions**. The Trulic compiler executes all defined scenarios during the build. If a scenario fails, the project **fails to compile**.
- **Logic Completeness**: The compiler tracks branch coverage on user-defined logic.
  - **Release Builds**: 100% coverage is mandatory; gaps cause compilation **Errors**.
  - **Debug Builds**: Gaps generate **Warnings** to facilitate prototyping.
- **Narrative Syntax**: Function signatures and invocations use prepositional parameters to mimic natural language.
- **No Traps (Safe Math & Conversion)**: Execution never crashes. Arithmetic overflows, division by zero, and implicit data conversions are strictly handled via automatic error propagation (Result Monad) and AST rewriting.
- **Null-Free Core**: `null` does not exist within the language. Missing data is exclusively modeled via `Option<T>`.
- **Implicit Context**: A strictly defined, minimal `context` object provides frozen system metadata (Time, Cause ID, Seed). It cannot be extended.
- **Valid by Construction**: Domain types are valid by construction. If a value exists inside Trulic, it is guaranteed to be valid. Invalid data may only exist outside Trulic at the host boundary.
- **Implicit Input Binding**: The compiler introduces an implicit input-binding phase at the host boundary. Host code may pass primitives, DTOs, or already-validated types. Inputs are parsed and validated before function execution.
- **Output Guards**: Type invariants are enforced at the return boundary of functions via deep recursive validation.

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

Every execution environment provides a global, immutable system variable named `context`.

```trulic
shape Context {
  // Frozen "now" time (UTC).
  moment: DateTime

  // The unique root identifier for deterministic UUID derivation.
  // Represents the causality root (Request ID, Event ID, Correlation ID).
  causeId: Uuid

  // The root seed for deterministic randomness.
  // Opaque type; cannot be treated as a number.
  seed: Seed
}
```

## 3. Type System & C# Mapping

Trulic employs a structural type system that is **transpiled** to idiomatic, safe C# types.

### 3.1 Primitives (Configurable Backend)

Trulic types map to C# types based on the `<TrulicDateBackend>` configuration (`System` vs `NodaTime`).

| Trulic Type | System Backend (Default) | NodaTime Backend | Notes                                 |
| :---------- | :----------------------- | :--------------- | :------------------------------------ |
| `Integer`   | `long`                   | `long`           | 64‑bit signed. Guarded arithmetic.    |
| `Decimal`   | `decimal`                | `decimal`        | 128‑bit financial precision.          |
| `Byte`      | `byte`                   | `byte`           | 8‑bit unsigned.                       |
| `Boolean`   | `bool`                   | `bool`           | `true` or `false`.                    |
| `String`    | `string`                 | `string`         | UTF‑8 text. **Cannot be null.**       |
| `Date`      | `DateOnly`               | `LocalDate`      | No time component.                    |
| `Time`      | `TimeOnly`               | `LocalTime`      | Time of day only.                     |
| `DateTime`  | `DateTimeOffset` (UTC)   | `Instant`        | Strict UTC point in time.             |
| `ZonedDate` | `ZonedDateTime`          | `ZonedDateTime`  | Date+Time+Zone (for user scheduling). |
| `Duration`  | `TimeSpan`               | `Duration`       | Precise time span.                    |
| `Uuid`      | `Guid`                   | `Guid`           | Canonical RFC 4122.                   |
| `Seed`      | `TrulicSeed`             | `TrulicSeed`     | Opaque 64-bit state for PRNG.         |

### 3.2 Physical Units (Backed by UnitsNet)

Trulic provides type-safe physical units to prevent conversion errors. The backing types utilize the `UnitsNet` library if available, or generate lightweight structs if not.

| Trulic Type | Backing C# Type   | Example Literal      |
| :---------- | :---------------- | :------------------- |
| `Weight`    | `UnitsNet.Mass`   | `10.kg`, `500.grams` |
| `Length`    | `UnitsNet.Length` | `100.meters`, `5.ft` |
| `Volume`    | `UnitsNet.Volume` | `10.liters`          |

```trulic
// Usage
let load = 500.grams + 1.kg // Result is 1.5kg (Weight type)
```

### 3.3 Constrained Aliases (Validated Types)

Aliases impart semantic meaning to primitives and enforce validation logic. All constrained types are valid by construction—there is no "pending" or "unvalidated" state within Trulic.

- **Syntax**: `type <Name>: <BaseType> check <Condition> else <Error>`
- **Implementation**: Generates a C# `record struct` that wraps the validated value.
  - **Host Boundary**: At the boundary between host code and Trulic, the compiler generates an implicit input-binding phase that validates primitives before the Trulic function executes.
  - **Internal Invariant**: Once created, a constrained alias always holds a valid value. The type system guarantees validity.

```trulic
type ZipCode: String
  check value.length == 5 else InvalidFormat("Zip must be 5 chars")
```

### 3.4 Standard Library (Built-in Aliases)

Trulic provides a standard library of constrained types to ensure consistency across projects.

| Type           | Base      | Constraint Logic                                   |
| :------------- | :-------- | :------------------------------------------------- |
| `Email`        | `String`  | Validates format (contains '@', domain structure). |
| `Url`          | `String`  | Validates URI structure (http/https scheme).       |
| `CreditCard`   | `String`  | Validates Luhn algorithm & length.                 |
| `Percentage`   | `Decimal` | `0.0 <= value <= 100.0`.                           |
| `CountryCode`  | `String`  | ISO-3166-1 alpha-2 (e.g., "US", "SE").             |
| `CurrencyCode` | `String`  | ISO-4217 (e.g., "USD", "EUR").                     |

### 3.5 Unions (Sum Types)

Unions are closed hierarchies representing mutually exclusive states.

- **Syntax**: `union <Name> { Variant1, Variant2(Type), ... }`
- **Implementation**: Transpiles to a C# `abstract record` with `sealed` nested records (current) or native `union` types (future).
- **Forward Compatibility**: The backing implementation utilizes a **"Bridge Pattern"** (structs with pattern-matching support). This ensures zero-change migration to **Native C# Unions** (`union` / `enum class`) upon their release in future .NET versions.

```trulic
union PaymentMethod {
  Cash
  Card(info: CardInfo)
}
```

### 3.6 Shapes (Domain Records)

Shapes define `rules` (invariants) that establish domain constraints. Validation is deep, recursive, and fail-fast.

- **Fail-Fast Validation**: The `rules` block executes checks in order and stops at the first failure. Only one error is reported. This design choice reflects that domain types answer "is this valid?" rather than "what are all the things wrong with it?" Accumulating multiple failures is a UX concern for form validation, not a domain guarantee.
- **Implementation**: Transpiles to C# `record` types.
- **Validation**: A `Validate()` method is generated that recursively checks all children. This method is called automatically at function return boundaries (Output Guards).
- **Valid by Construction**: Shapes represent canonical domain states only. If multiple states are required (e.g., "Draft" vs "Published"), they must be modeled as distinct shapes with explicit conversions.

```trulic
// A canonical shape with strict invariants
shape Order {
  id: Uuid
  items: List<LineItem>
  rules {
    check items.length > 0 else EmptyOrder
  }
}
```

### 3.7 Optionality (The "Air Lock")

Trulic enforces a **Null-Free Fortress**. `null` is illegal in Trulic logic.

- **Type**: `Option<T>`
- **Variants**: `Some(T)`, `None`.
- **Implementation**: Mapped to a C# `readonly struct Option<T>` that enforces explicit unwrapping.

### 3.8 System Failures ("No Trap" Guarantee)

All arithmetic and logic operations are implicitly wrapped in a `Result` type.

```trulic
error SystemError {
  MathOverflow
  DivisionByZero
  IndexOutOfBounds
}
```

### 3.9 Collection Operations (Multi-Paradigm)

Trulic supports both **LINQ-style** (Fluent C#) and **Functional-style** naming for collection operations. These are pure, functional operations that return new collections.

- **Backing Types**: `TrulicList<T>` and `TrulicMap<K,V>` (wrappers around `System.Collections.Immutable`).
- **Equality**: Structural (Value) Equality is enforced.

| Operation      | LINQ Name              | Functional Name                     |
| :------------- | :--------------------- | :---------------------------------- |
| Transformation | `.Select(x => ...)`    | `.map(x => ...)`                    |
| Filtering      | `.Where(x => ...)`     | `.filter(x => ...)`                 |
| Reduction      | `.Aggregate(seed, fn)` | `.fold(seed, fn)` / `.reduce(fn)`   |
| Existence      | `.Any(x => ...)`       | `.exists(x => ...)` / `.some(...)`  |
| Universality   | `.All(x => ...)`       | `.forall(x => ...)` / `.every(...)` |
| Sorting        | `.OrderBy(x => ...)`   | `.sort(x => ...)`                   |
| First Item     | `.FirstOrNone()`       | `.head()`                           |

## 4. Pure Functions & Execution Model

Trulic functions are pure, transparent, and transpiled via AST rewriting.

### 4.1 Signature & Return Types

Pure functions must explicitly declare their return type, including the error union. Type inference is intentionally **disabled** for function signatures to ensure explicit public contracts and API stability.

```trulic
// Explicit contract required
pure Transfer(
  amount: Money,
  from: AccountId
): Result<Accounts, TransferError>
{
  ...
}
```

### 4.2 The "No Trap" Transpilation & Operator Lifting

To maintain ergonomics while ensuring safety, the AST rewriter performs **Operator Lifting**. This allows developers to write straightforward math expressions even when operands are wrapped in `Result<T>`.

### 4.3 Implicit Context Injection

The `context` variable is automatically available in every scope.

- **Implementation**: The compiler injects `Context ctx` as the first argument to every generated static method.

### 4.4 Deterministic Randomness

Access to randomness is strictly controlled via `context.seed`.

```trulic
// Returns a new seed state and the random value
let (nextSeed, randomInt) = context.seed.nextInteger()
```

### 4.5 The Pipe Operator (`|>`)

Trulic supports the F# style pipe operator for chaining functions. The pipe operator is **Result-Aware** (Auto-Lifting).

### 4.6 Implicit Input Binding (Host Boundary Only)

To preserve host ergonomics without overload explosion, the compiler introduces an implicit input-binding phase at the host boundary before function execution.

- **Mechanism**: The compiler generates a wrapper that:
  1. Accepts primitives (e.g., `string`, `decimal`), DTOs, or already-validated Trulic types from the host
  2. Parses and validates inputs before the Trulic function body runs
  3. Returns a deterministic error on the first validation failure (fail-fast)
- **Trulic Code**: Function signatures remain clean. An internal wrapper mechanism handles validation at the boundary; this is transparent to Trulic code.
- **Benefit**: Host code can call functions ergonomically (e.g., `Process("12345")`) while maintaining the guarantee that all values inside Trulic are valid by construction.

```trulic
// Clean Trulic signature
pure ShipOrder(order: Order): Result<Receipt, OrderError>

// Host can call with:
// - A primitive DTO (validated at boundary)
// - An already-validated Order instance
// Validation errors are returned as Result.Error, never thrown
```

## 6. Verification & Scenarios

Scenarios act as mandatory executable specifications.

**Key Rule**: If a scenario fails, the code **does not compile**.

```trulic
scenario "Valid Transfer" {
  given StandardState
  when Transfer amount 100.00 from "A" to "B" using state
  then result.ledger["A"] == 900.00
}
```

### 6.1 Logic Completeness (100% Coverage)

To ensure system reliability, the Trulic compiler enforces **100% Branch Coverage** on user logic.

- **Release**: Uncovered branches emit **Errors**.
- **Debug**: Uncovered branches emit **Warnings**.
- **Unreachable**: Developers must explicitly mark impossible paths using the `unreachable(...)` keyword.

### 6.2 Replay Tokens (Logic Identity)

To facilitate "Zero-Repro" debugging, the runtime supports generating Replay Tokens. To verify that the token matches the current code version, the token includes a Logic Hash.

- **Trigger**: On any `SystemError` or explicit failure logging.
- **Format**: `TRULIC-v1::{ModuleHash}::{CommitSha}::{Base64ContextAndInputs}`.
  - **ModuleHash**: SHA-256 of the compiled Trulic logic (AST). Ensures the rules haven't changed.
  - **CommitSha**: Git hash (if available) for source linking.
  - **Payload**: The Context and Inputs.
- **Usage**: Developers can paste this token into the IDE. If the Hash matches, the Scenario instantiates. If it mismatches, the IDE warns that behavior may differ.

## 7. Fixtures

Reusable constants for scenarios.

```trulic
fixture StandardState {
  state = Accounts {
    ledger = { "A": 1000.00, "B": 500.00 }
  }
}
```

## 8. Standard Library Modules

Trulic provides specific modules to handle complex domain logic safely.

### 8.1 Money

A specialized record preventing currency mismatches.

### 8.2 BusinessCalendar (Backed by Nager.Date)

Safe date calculation logic.
