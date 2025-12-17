# Trulic Language Specification (v1.5)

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
- **No Traps (Safe Math)**: Execution never crashes. Arithmetic overflows, division by zero, and array bounds are strictly handled via automatic error propagation (Result Monad) and AST rewriting.
- **Null-Free Core**: `null` does not exist within the language. Missing data is exclusively modeled via `Option<T>`.
- **Implicit Context**: A strictly defined, minimal `context` object provides frozen system metadata (Time, Cause ID, Seed). It cannot be extended.
- **Output Guards**: Type invariants are enforced at the return boundary of functions via deep recursive validation.

## 2. File Structure & Modules

- **Extension**: Source files use `.trulic`.
- **Module Definition**: Files declare a module namespace.
- **Visibility**: Types and functions are `public` by default; `private` restricts usage to the current module.

```
module Finance.Banking

import Finance.Common as Common {
  types: [Currency]
}

```

### 2.1 The Implicit Context

Every execution environment provides a global, immutable system variable named `context`.

```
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

| Trulic TypeSystem Backend (Default)NodaTime BackendNotes |                        |                 |                                       |
| -------------------------------------------------------- | ---------------------- | --------------- | ------------------------------------- |
| `Integer`                                                | `long`                 | `long`          | 64‑bit signed. Guarded arithmetic.    |
| `Decimal`                                                | `decimal`              | `decimal`       | 128‑bit financial precision.          |
| `Byte`                                                   | `byte`                 | `byte`          | 8‑bit unsigned.                       |
| `Boolean`                                                | `bool`                 | `bool`          | `true` or `false`.                    |
| `String`                                                 | `string`               | `string`        | UTF‑8 text. **Cannot be null.**       |
| `Date`                                                   | `DateOnly`             | `LocalDate`     | No time component.                    |
| `Time`                                                   | `TimeOnly`             | `LocalTime`     | Time of day only.                     |
| `DateTime`                                               | `DateTimeOffset` (UTC) | `Instant`       | Strict UTC point in time.             |
| `ZonedDate`                                              | `ZonedDateTime`        | `ZonedDateTime` | Date+Time+Zone (for user scheduling). |
| `Duration`                                               | `TimeSpan`             | `Duration`      | Precise time span.                    |
| `Uuid`                                                   | `Guid`                 | `Guid`          | Canonical RFC 4122.                   |
| `Seed`                                                   | `TrulicSeed`           | `TrulicSeed`    | Opaque 64-bit state for PRNG.         |

### 3.2 Physical Units (Backed by UnitsNet)

Trulic provides type-safe physical units to prevent conversion errors. The backing types utilize the `UnitsNet` library if available, or generate lightweight structs if not.

| Trulic TypeBacking C# TypeExample Literal |                   |                      |
| ----------------------------------------- | ----------------- | -------------------- |
| `Weight`                                  | `UnitsNet.Mass`   | `10.kg`, `500.grams` |
| `Length`                                  | `UnitsNet.Length` | `100.meters`, `5.ft` |
| `Volume`                                  | `UnitsNet.Volume` | `10.liters`          |

```
// Usage
let load = 500.grams + 1.kg // Result is 1.5kg (Weight type)

```

### 3.3 Constrained Aliases

Aliases impart semantic meaning to primitives and can enforce validation logic.

- **Syntax**: `type <Name>: <BaseType> check <Condition> else <Error>`
- **Implementation**: Generates a C# `record struct` with a private constructor and a static `Create()` factory that runs the check.

```
type ZipCode: String
  check value.length == 5 else InvalidFormat("Zip must be 5 chars")

```

### 3.4 Standard Library (Built-in Aliases)

Trulic provides a standard library of constrained types to ensure consistency across projects.

| TypeBaseConstraint Logic |           |                                                    |
| ------------------------ | --------- | -------------------------------------------------- |
| `Email`                  | `String`  | Validates format (contains '@', domain structure). |
| `Url`                    | `String`  | Validates URI structure (http/https scheme).       |
| `CreditCard`             | `String`  | Validates Luhn algorithm & length.                 |
| `Percentage`             | `Decimal` | `0.0 <= value <= 100.0`.                           |
| `CountryCode`            | `String`  | ISO-3166-1 alpha-2 (e.g., "US", "SE").             |
| `CurrencyCode`           | `String`  | ISO-4217 (e.g., "USD", "EUR").                     |

### 3.5 Unions (Sum Types)

Unions are closed hierarchies representing mutually exclusive states.

- **Syntax**: `union <Name> { Variant1, Variant2(Type), ... }`
- **Implementation**: Transpiles to a C# `abstract record` with `sealed` nested records.
- **Exhaustiveness**: Enforced by the compiler via C# pattern matching.

```
union PaymentMethod {
  Cash
  Card(info: CardInfo)
}

```

### 3.6 Optionality (The "Air Lock")

Trulic enforces a **Null-Free Fortress**. `null` is illegal in Trulic logic.

- **Type**: `Option<T>`
- **Variants**: `Some(T)`, `None`.
- **Implementation**: Mapped to a C# `readonly struct Option<T>` that enforces explicit unwrapping.
- **The Air Lock Strategy**: The generated C# entry points typically accept nullable types (`string?`) for compatibility but immediately validate and convert them to `Option<string>` or reject them (return `Error`) before entering the Trulic domain logic.

### 3.7 System Failures ("No Trap" Guarantee)

All arithmetic and logic operations are implicitly wrapped in a `Result` type.

```
error SystemError {
  MathOverflow
  DivisionByZero
  IndexOutOfBounds
}

```

### 3.8 Shapes & Rules (Error Accumulation)

Shapes define `rules` (invariants). Validation is deep and recursive.

- **Accumulation**: The `rules` block behaves like an **Accumulator**. It executes **all** checks within the block. If multiple checks fail, the resulting error contains a list of all failures, not just the first one.
- **Implementation**: Transpiles to C# `record` types.
- **Validation**: A `Validate()` method is generated that recursively checks all children. This method is called automatically at function return boundaries (Output Guards).

```
shape TransferParams {
  amount: Money
  ledger: Map<AccountId, Money>

  rules {
    // Both are checked. If both fail, result contains 2 errors.
    check amount > 0 else InvalidAmount("Must be positive")
    check ledger.length > 0 else EmptyLedger("Must have accounts")
  }
}

```

### 3.9 Collection Operations (Multi-Paradigm)

Trulic supports both **LINQ-style** (Fluent C#) and **Functional-style** naming for collection operations. These are pure, functional operations that return new collections.

- **Backing Types**: `TrulicList<T>` and `TrulicMap<K,V>` (wrappers around `System.Collections.Immutable`).
- **Equality**: Structural (Value) Equality is enforced.

| OperationLINQ NameFunctional Name |                        |                                     |
| --------------------------------- | ---------------------- | ----------------------------------- |
| Transformation                    | `.Select(x => ...)`    | `.map(x => ...)`                    |
| Filtering                         | `.Where(x => ...)`     | `.filter(x => ...)`                 |
| Reduction                         | `.Aggregate(seed, fn)` | `.fold(seed, fn)` / `.reduce(fn)`   |
| Existence                         | `.Any(x => ...)`       | `.exists(x => ...)` / `.some(...)`  |
| Universality                      | `.All(x => ...)`       | `.forall(x => ...)` / `.every(...)` |
| Sorting                           | `.OrderBy(x => ...)`   | `.sort(x => ...)`                   |
| First Item                        | `.FirstOrNone()`       | `.head()`                           |

## 4. Pure Functions & Execution Model

Trulic functions are pure, transparent, and transpiled via AST rewriting.

### 4.1 Signature & Return Types

Pure functions must explicitly declare their return type, including the error union. Type inference is intentionally **disabled** for function signatures to ensure explicit public contracts and API stability.

```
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

**Trulic Source:**

```
// 'a' and 'b' might be Results from previous steps
let total = (a * b) + tax

```

**Generated C# (Conceptual):**

```
// The compiler automatically "binds" or "maps" the operators
var _t1 = SafeOps.Mul(a, b); // Handles Result<int> * Result<int>
if (_t1.IsError) return _t1.Error;

var _total = SafeOps.Add(_t1.Value, tax); // Handles Result<int> + int
if (_total.IsError) return _total.Error;

var total = _total.Value;

```

### 4.3 Implicit Context Injection

The `context` variable is automatically available in every scope.

- **Implementation**: The compiler injects `Context ctx` as the first argument to every generated static method.
- **Derivation**: Deterministic UUID generation (`causeId`) and PRNG (`seed`) relies on this context.

```
// Usage
let id = Uuid.derive(context.causeId, "tag")

```

### 4.4 Deterministic Randomness

Access to randomness is strictly controlled via `context.seed`.

```
// Returns a new seed state and the random value
let (nextSeed, randomInt) = context.seed.nextInteger()

```

### 4.5 The Pipe Operator (`|>`)

Trulic supports the F# style pipe operator for chaining functions. The pipe operator is **Result-Aware** (Auto-Lifting).

- **Syntax**: `x |> f` is equivalent to `f(x)`.
- **Error Handling**: If `x` is a `Result.Error`, the pipe short-circuits and `f` is not called; the error is propagated.

```
// Piped (Result-Aware)
let final = item |> GetPrice |> ApplyDiscount |> CalculateTax

```

## 5. Architecture & Tooling

The Trulic compiler is built as a **.NET Source Generator**.

### 5.1 Compiler Stack

1. **Frontend (Parsing)**: Uses **Pidgin** (Parser Combinator library) to parse `.trulic` files into a custom Abstract Syntax Tree (AST).
2. **Middleend (Interpreter & Analysis)**:

   - **Semantic Analysis**: Type checking and symbol resolution.
   - **Verification (Interpreter)**: The compiler contains a lightweight Trulic Interpreter. It **executes** all `scenario` blocks in-memory during the build phase.
   - **Adversarial Fuzzing**: The compiler automatically generates random valid inputs based on Type definitions to stress-test pure functions.
   - **AST Rewriting**: Converts operators to `SafeOps` for code generation.

3. **Backend (Generation)**: Uses **Roslyn SyntaxFactory** to emit safe, valid, and formatted C# code directly into the user's project.
4. **Visuals**: Automatically generates **Mermaid** diagrams representing the logic flow and data structures alongside the code.

### 5.2 Interoperability

Trulic creates a "Functional Core" within an "Imperative Shell".

- **Input**: C# calls the generated static methods. Inputs are validated at the gate ("Air Lock").
- **Output**: Pure C# Records and Results.

### 5.3 Exposure Pattern (Generated Code)

To satisfy both performance and testability/DI requirements, the Source Generator emits code in a "Dual Exposure" pattern.

1. **Static Logic (Performance)**: The core implementation resides in a `public static partial class` named after the **Trulic Filename** (e.g., `OrderProcessing.trulic` -> `OrderProcessing` class). This is ideal for internal usage and scripting.
2. **Interface Facade (DI/Testing)**: The generator also emits an interface (e.g., `IOrderProcessing`) and a default implementation wrapper. This facade is responsible for injecting the `Context`.

```
// Generated Static Core
public static partial class OrderProcessing {
    // Requires manual context
    public static Result<Order, OrderError> CreateOrder(Context ctx, ...) { ... }
}

// Generated Interface
public interface IOrderProcessing {
    // Context is injected by the facade implementation
    Result<Order, OrderError> CreateOrder(...);
}

```

### 5.4 Future: WASM Support

Trulic aims for universal logic reuse via the **WASM Component Model**.

- **Strategy**: Use **NativeAOT-LLVM** to compile the generated C# code into a standalone `.wasm` module.
- **Interface**: Generate WIT (WebAssembly Interface Types) definitions.

## 6. Verification & Scenarios

Scenarios act as mandatory executable specifications.

**Key Rule**: If a scenario fails, the code **does not compile**.

```
scenario "Valid Transfer" {
  given StandardState
  when Transfer amount 100.00 from "A" to "B" using state
  then result.ledger["A"] == 900.00
}

```

### 6.1 Logic Completeness (100% Coverage)

To ensure system reliability, the Trulic compiler enforces **100% Branch Coverage** on user logic.

- **Configuration**: Trulic respects the standard `.csproj` build configuration (`Debug` vs `Release`).

  - **Debug**: Uncovered branches emit **Warnings** (Allows for work-in-progress/prototyping).
  - **Release**: Uncovered branches emit **Errors** (Prevents shipping unverified logic).

- **Violation**: If a branch is not hit (and the mode is Release), the compiler emits `TRU900: Incomplete Logic detected. Line X is never executed.`.
- **The "Unreachable" Keyword**: For defensive coding paths that are theoretically impossible to reach given current system constraints, developers must explicitly mark them.

```
match status {
  Draft => ...
  Confirmed => ...
  // Explicitly tell the compiler this path is intentional dead code
  _ => unreachable("Status logic is exhaustive by design")
}

```

### 6.2 Replay Tokens

To facilitate "Zero-Repro" debugging, the runtime supports generating Replay Tokens.

- **Trigger**: On any `SystemError` or explicit failure logging.
- **Format**: Base64 encoded string containing the function Inputs + Context (Time/CauseID/Seed).
- **Usage**: Developers can paste this token into the IDE to instantly instantiate a Scenario with the exact state that caused the failure.

## 7. Fixtures

Reusable constants for scenarios.

```
fixture StandardState {
  state = Accounts {
    ledger = { "A": 1000.00, "B": 500.00 }
  }
}

```

## 8. Standard Library Modules

Trulic provides specific modules to handle complex domain logic safely. These modules are largely implemented in Trulic itself (Self-Hosted) to ensure portability.

### 8.1 Money

A specialized record preventing currency mismatches.

```
shape Money {
  amount: Decimal
  currency: CurrencyCode
}

// Built-in Logic
// Money.add(m1, m2) -> Fails if currencies differ
// Money.allocate(total, ratios) -> Distributes cents correctly

```

### 8.2 BusinessCalendar (Backed by Nager.Date)

Safe date calculation logic.

```
// Usage
let dueDate = BusinessCalendar.addDays(context.moment.date, 5, CountryCode.US)
let isHoliday = BusinessCalendar.isHoliday(context.moment.date, CountryCode.SE)
```
