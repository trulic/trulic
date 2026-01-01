# Trulic Language Specification (v1.7)

**Status**: Architecture Lock (Targeting .NET / C#)

A pure, contract-driven specification language designed for narrative readability and rigid logical guarantees. The name derives from **Truth + Logic**.

## 1. Core Principles

- **Total Purity**: All logic defined in Trulic is pure. Functions are deterministic and side‑effect free.
- **Contract‑First**: Behavior is defined via explicit preconditions (`check`) and data invariants (`rules`). Checks are **accumulating**; multiple failures are reported together.
- **Verified Builds (Compile-Time Testing)**: Scenarios are not unit tests that can be skipped. They are **compiler assertions**. The Trulic compiler executes all defined scenarios during the build. If a scenario fails, the project **fails to compile**.
- **Logic Completeness**: The compiler tracks branch coverage on user-defined logic.
  - **Release Builds**: 100% coverage is mandatory; gaps cause compilation **Errors**.
  - **Debug Builds**: Gaps generate **Warnings** to facilitate prototyping.
- **Narrative Syntax**: Function signatures and invocations use prepositional parameters to mimic natural language.
- **No Traps (Safe Math & Conversion)**: Execution never crashes. Arithmetic overflows, division by zero, and implicit data conversions are strictly handled via automatic error propagation (Result Monad) and AST rewriting.
- **Null-Free Core**: `null` does not exist within the language. Missing data is exclusively modeled via `Option<T>`.
- **Explicit Capabilities**: System capabilities (time, causality, randomness) are explicitly declared per function, not globally available.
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

### 2.1 Function Kinds and Capabilities

Trulic distinguishes between two kinds of functions to maintain explicit contracts while supporting necessary system interactions:

#### Pure Functions

Pure functions are the default and preferred function kind:

```trulic
pure CalculateTax(amount: Money, rate: Percentage): Money {
  // Fully explicit inputs → outputs
  // Cannot access system capabilities
  // Freely composable
}
```

Characteristics:
- Cannot access system capabilities (time, IDs, randomness)
- Fully explicit inputs → outputs
- Freely composable
- All dependencies visible in signature
- Preferred for business logic

#### Contextual Functions

Contextual functions are boundary adapters that may access explicitly declared system capabilities:

```trulic
contextual LogTransaction(
  amount: Money,
  account: AccountId
): Result<Receipt, LogError> using [Moment, CauseId] {
  // Can access declared capabilities: moment, causeId
  // Used only where runtime interaction is required
}
```

Characteristics:
- Must be explicitly marked with `contextual` keyword
- Must declare required capabilities with `using [...]` clause after return type
- Capabilities are parameters, not global context
- Used only for system boundary interactions
- Cannot be called from pure functions

#### Available Capabilities

The following capabilities can be declared:

| Capability | Type | Purpose |
|:-----------|:-----|:--------|
| `Moment` | `DateTimeOffset` | Frozen "now" time (UTC) for the execution |
| `CauseId` | `Guid` | Deterministic causality root for ID derivation (Request/Event/Correlation ID) |
| `Seed` | `TrulicSeed` | Root seed for deterministic randomness (opaque type) |

Capabilities are:
- Not globals or ambient context
- Only accessible inside contextual functions
- Must be explicitly declared per function
- Passed as first parameters to the generated static method

Example with multiple capabilities:

```trulic
contextual ProcessOrder(
  order: Order,
  customer: CustomerId
): Result<Receipt, OrderError> using [Moment, CauseId, Seed] {
  // Has access to: moment, causeId, seed
  // Plus user parameters: order, customer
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

### 3.3 Constrained Aliases (Input Guards)

Aliases impart semantic meaning to primitives and can enforce validation logic. To support ergonomic usage (implicit conversion from strings), aliases support a "Pending Validation" state.

- **Syntax**: `type <Name>: <BaseType> check <Condition> else <Error>`
- **Implementation**: Generates a C# `record struct` capable of holding **Pending State**.
  - **Implicit Conversion**: The backing type includes a non-throwing implicit operator from its primitive base (e.g., `string` -> `ZipCode`). This operator marks the instance as "Pending Validation".
  - **Safety Accessors**: Public access to the raw value is available, but the type system ensures these "Pending" instances are intercepted by **Input Guards** (see Section 4.6) before logic execution.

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

### 3.6 Shapes & Partial Shapes (shape of)

Shapes define `rules` (invariants). Validation is deep and recursive.

- **Accumulation**: The `rules` block behaves like an **Accumulator**. It executes **all** checks within the block. If multiple checks fail, the resulting error contains a list of all failures.
- **Implementation**: Transpiles to C# `record` types.
- **Validation**: A `Validate()` method is generated that recursively checks all children. This method is called automatically at function return boundaries (Output Guards) and function entry points (Input Guards).

#### Partial Shapes (shape of)

To support different validation contexts (e.g., "Draft" vs "Published") or versioning without duplicating field definitions, Trulic supports Partial Shapes.

`shape DraftOrder of Order` creates a new shape that inherits fields from Order but does not inherit its rules. It can define its own looser (or stricter) rules.

This allows modules to share the "Schema" but enforce different "Contracts."

```trulic
// The Canonical Shape (Strict)
shape Order {
  id: Uuid
  items: List<LineItem>
  rules {
    check items.length > 0 else EmptyOrder
  }
}

// The Draft Shape (Loose)
// Inherits 'id' and 'items' fields automatically.
// Does NOT inherit the 'items.length > 0' rule.
shape DraftOrder of Order {
  // Can add extra fields if needed
  draftNotes: Option<String>

  rules {
    // Only check ID format, ignore empty items
    check id != Uuid.Empty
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

## 4. Functions & Execution Model

Trulic functions are pure or contextual, transparent, and transpiled via AST rewriting.

### 4.1 Function Kinds

#### Pure Functions

Pure functions have no access to system capabilities:

```trulic
pure Transfer(
  amount: Money,
  from: AccountId,
  to: AccountId
): Result<Accounts, TransferError> {
  // Cannot access time, IDs, or randomness
  // All dependencies explicit in signature
}
```

**C# Transpilation**: Pure functions are emitted as static methods with only user-declared parameters (no context or capability parameters).

#### Contextual Functions

Contextual functions explicitly declare required capabilities:

```trulic
contextual RecordTransfer(
  amount: Money,
  from: AccountId,
  to: AccountId
): Result<AuditLog, LogError> using [Moment, CauseId] {
  // Can access: moment (current time), causeId (correlation ID)
  // Plus user parameters: amount, from, to
}
```

**C# Transpilation**: Contextual functions are emitted as static methods with capability parameters first, followed by user parameters:

```csharp
public static Result<AuditLog, LogError> RecordTransfer(
    DateTimeOffset moment,        // Moment capability
    Guid causeId,                 // CauseId capability
    Money amount,                 // User parameter
    AccountId from,              // User parameter
    AccountId to                 // User parameter
)
```

### 4.2 Signature & Return Types

Functions must explicitly declare their return type, including the error union. Type inference is intentionally **disabled** for function signatures to ensure explicit public contracts and API stability.

### 4.3 The "No Trap" Transpilation & Operator Lifting

To maintain ergonomics while ensuring safety, the AST rewriter performs **Operator Lifting**. This allows developers to write straightforward math expressions even when operands are wrapped in `Result<T>`.

### 4.4 Capability Access in Contextual Functions

Capabilities are accessed as named parameters within contextual functions:

```trulic
contextual ProcessOrder(order: Order): Receipt using [Moment, CauseId, Seed] {
  // Access capabilities directly by name (camelCase)
  let timestamp = moment
  let correlationId = causeId
  let (nextSeed, randomValue) = seed.nextInteger()
  
  // Use in logic...
}
```

Each capability provides specific functionality:
- **moment**: Current UTC time as `DateTimeOffset`
- **causeId**: Correlation/causality ID as `Guid`
- **seed**: Deterministic random number generator as `TrulicSeed`

### 4.5 The Pipe Operator (`|>`)

Trulic supports the F# style pipe operator for chaining functions. The pipe operator is **Result-Aware** (Auto-Lifting).

### 4.6 Automatic Input Guards

To support ergonomic usage (implicit conversions) without runtime exceptions, the Trulic compiler injects **Preamble Validation** into every generated function.

- **Mechanism**: At the start of the function body, every parameter is checked. If a parameter is in a "Pending" or "Invalid" state, the function immediately halts and returns a `Result.Error`.
- **Benefit**: This allows consumers to call `Process("12345")` directly. Validation happens inside the function boundary, adhering to the **No Trap** guarantee (returning data errors instead of throwing exceptions).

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
