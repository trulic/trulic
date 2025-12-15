# Trulic Language Specification (v1.4)

**Status:** Architecture Lock (Targeting .NET / C#)

A pure, contract-driven specification language designed for narrative readability and rigid logical guarantees. The name derives from **Truth + Logic**.

---

## 1. Core Principles

* **Total Purity**: All logic defined in Trulic is pure. Functions are deterministic and side‑effect free.
* **Contract‑First**: Behavior is defined via explicit preconditions (`check`) and data invariants (`rules`). Checks are **accumulating**; multiple failures are reported together.
* **Verified Builds (Compile‑Time Testing)**: Scenarios are not unit tests that can be skipped. They are compiler assertions. The Trulic compiler executes all defined scenarios during the build. If a scenario fails, the project **fails to compile**.
* **Logic Completeness**: The compiler mandates **100% Branch Coverage** on user‑defined logic. Code that is not executed by at least one scenario is considered *Dead Code* and triggers a compilation error.
* **Narrative Syntax**: Function signatures and invocations use prepositional parameters to mimic natural language.
* **No Traps (Safe Math)**: Execution never crashes. Arithmetic overflow, division by zero, and array bounds are handled via automatic error propagation (`Result` monad) and AST rewriting — not runtime exceptions.
* **Null‑Free Core**: `null` does not exist within the language. Missing data is exclusively modeled via `Option<T>`.
* **Implicit Context**: A strictly defined, minimal `context` object provides frozen system metadata (Time, Trace ID). It cannot be extended.
* **Output Guards**: Type invariants are enforced at the return boundary of functions.

---

## 2. File Structure & Modules

* **Extension**: Source files use `.trulic`.
* **Module Definition**: Files declare a module namespace.
* **Visibility**: Types and functions are `public` by default; `private` restricts usage to the current module.

```trulic
module Finance.Banking

import Finance.Common as Common {
  types: [Currency]
}
```

---

### 2.1 The Implicit Context

Every execution environment provides a global, immutable system variable named `context`.

```trulic
shape Context {
  // Frozen "now" time.
  moment: DateTime

  // The unique root identifier for deterministic UUID derivation.
  traceId: Uuid
}
```

---

## 3. Type System & C# Mapping

Trulic employs a structural type system that is transpiled to idiomatic, safe C# types.

### 3.1 Primitives

| Trulic Type | Backing C# Type | Notes                                 |
| ----------- | --------------- | ------------------------------------- |
| Integer     | long (Int64)    | 64‑bit signed, arithmetic is guarded. |
| Decimal     | decimal         | 128‑bit financial precision.          |
| Byte        | byte            | 8‑bit unsigned.                       |
| Boolean     | bool            | true / false.                         |
| String      | string          | UTF‑8 text. Cannot be null.           |
| Date        | DateOnly        | ISO‑8601 YYYY‑MM‑DD.                  |
| Time        | TimeOnly        | ISO‑8601 HH:MM:SS.                    |
| DateTime    | DateTimeOffset  | UTC enforced.                         |
| Uuid        | Guid            | Canonical RFC 4122.                   |
| Duration    | TimeSpan        | Signed 128‑bit integer nanoseconds.   |

---

### 3.2 Constrained Aliases

Aliases impart semantic meaning to primitives and can enforce validation logic.

* **Syntax**: `type <Name>: <BaseType> check <Condition> else <Error>`
* **Implementation**: Generates a C# `record struct` with a private constructor and a static `Create()` factory that runs the check.

```trulic
type ZipCode: String
  check value.length == 5 else InvalidFormat("Zip must be 5 chars")
```

---

### 3.3 Unions (Sum Types)

Unions are closed hierarchies representing mutually exclusive states.

* **Syntax**: `union <Name> { Variant1, Variant2(Type), ... }`
* **Implementation**: Transpiles to a C# `abstract record` with sealed nested records.
* **Exhaustiveness**: Enforced by the compiler via C# pattern matching.

```trulic
union PaymentMethod {
  Cash
  Card(info: CardInfo)
}
```

**Generated C# Structure (Conceptual):**

```csharp
public abstract record PaymentMethod {
    private PaymentMethod() {}

    public sealed record Cash() : PaymentMethod;
    public sealed record Card(CardInfo info) : PaymentMethod;
}
```

---

### 3.4 Optionality ("The Air Lock")

Trulic enforces a *Null‑Free Fortress*.

* **Type**: `Option<T>`
* **Variants**: `Some(T)`, `None`
* **Implementation**: Mapped to a C# readonly `struct Option<T>` enforcing explicit unwrapping.
* **Air Lock Strategy**: Generated C# entry points may accept nullable inputs (`string?`) but immediately validate and convert to `Option<T>` or return an error before entering Trulic logic.

---

### 3.5 System Failures ("No Trap" Guarantee)

All arithmetic and logic operations are implicitly wrapped in a `Result` type.

```trulic
error SystemError {
  MathOverflow
  DivisionByZero
  IndexOutOfBounds
}
```

---

### 3.6 Shapes & Data Structures

Shapes define rules (invariants). Validation is deep and recursive.

* **Implementation**: Transpiles to C# `record` types.
* **Validation**: A `Validate()` method recursively checks all children. Automatically invoked at function return boundaries.
* **Accumulating Failures**: The `rules` block behaves as an accumulator. All checks are evaluated before reporting failure. If multiple checks fail, the returned error contains a collection of all violations.
* **Composition**: Shapes can inherit fields from other shapes using `includes`. This allows refining rules for different lifecycle stages.

```trulic
shape TransferParams {
  amount: Money
  ledger: Map<AccountId, Money>

  rules {
    check amount > 0 else InvalidAmount("Must be positive")
    check ledger.count > 0 else EmptyLedger("Must have accounts")
  }
}

shape VerifiedTransfer includes TransferParams {
  // Inherits amount and ledger
  rules {
    check amount < 1_000_000 else LimitExceeded
  }
}
```

---

### 3.7 Collection Operations

Pure operations for `List<T>` and `Map<K,V>`.

* **Backing Types**: `TrulicList<T>` and `TrulicMap<K,V>` (wrappers around `System.Collections.Immutable`).
* **Equality**: Structural (value) equality is enforced.
* **Behavior**: Lists are 0‑indexed. Out‑of‑bounds access returns `Result<T, SystemError>` or `Option<T>` depending on the method.

---

### 3.8 Standard Library (Types & Validation)

Trulic provides a rich standard library of semantic types with built-in validation rules, eliminating the need to manually define common constraints.

* **Standard Types**: `Email`, `Url`, `CreditCard`, `Percentage` (0-100), `CountryCode`, `CurrencyCode`. Possible more in future versions.
* **Built-in Predicates**: Common validation logic is exposed as methods on primitives (e.g., `.matches()`, `.isCreditCard()`).

**Usage:**

Simply using the type enforces the rule.

```trulic
shape User {
  // Automatically validates format.
  // Returns "InvalidEmail" error if malformed.
  contact: Email 
  
  // Custom validation using built-in methods
  sku: String
  rules {
    check sku.matches("^[A-Z]{3}-\\d{3}$") else InvalidSku
  }
}
```

---

## 4. Pure Functions & Execution Model

Trulic functions are pure, transparent, and transpiled via AST rewriting.

### 4.1 Signature

Parameters use prepositional syntax.

```trulic
pure Transfer(
  amount: Money,
  from: AccountId
): Result<Accounts, TransferError>
```

---

### 4.2 Preconditions

Functions define constraints via `check` statements. Like `rules` blocks, these are accumulating. All preconditions are evaluated before the function body executes.

```trulic
pure Transfer(amount: Money, from: AccountId) {
  check amount > 0 else InvalidAmount
  check from.isActive else AccountSuspended
  
  // Logic executes only if all checks pass.
  // If both fail, the Result contains [InvalidAmount, AccountSuspended].
}
```

---

### 4.3 The "No Trap" Transpilation

Function bodies resemble C# or JavaScript but are parsed as a custom sub‑language. The compiler rewrites logic to ensure safety.

**Trulic Source:**

```trulic
let total = (price * quantity) + tax
```

**Generated C# (Conceptual):**

```csharp
var _t1 = SafeOps.Mul(price, quantity);
if (_t1.IsError) return _t1.Error;

var _total = SafeOps.Add(_t1.Value, tax);
if (_total.IsError) return _total.Error;

var total = _total.Value;
```

---

### 4.4 Implicit Context Injection

The `context` variable is automatically available in every scope.

* **Implementation**: The compiler injects `Context ctx` as the first argument to every generated static method.
* **Derivation**: Deterministic UUID generation relies on this context.

```trulic
let id = Uuid.derive(context.traceId, "tag")
```

---

## 5. Architecture & Tooling

The Trulic compiler is built as a **.NET Source Generator**.

### 5.1 Compiler Stack

1. **Frontend (Parsing)**: Uses **Pidgin** (parser combinator library) to parse `.trulic` files into a custom AST.
2. **Middle‑end (Interpreter & Analysis)**:

   * Semantic analysis (type checking, symbol resolution).
   * Verification interpreter executing all scenarios in‑memory during build.
   * Adversarial fuzzing: random valid input generation based on types.
   * AST rewriting: converts operators to `SafeOps`.
3. **Backend (Generation)**: Uses Roslyn `SyntaxFactory` to emit safe, formatted C# code.
4. **Visuals**: Automatically generates Mermaid diagrams representing logic flow and data structures.

---

### 5.2 Interoperability

Trulic creates a *Functional Core* within an *Imperative Shell*.

* **Input**: C# calls generated static methods. Inputs are validated at the Air Lock.
* **Output**: Pure C# records and `Result` values.

---


## 6. Verification & Scenarios

Scenarios act as mandatory executable specifications.

**Key Rule:** If a scenario fails, the code does **not compile**.

```trulic
scenario "Valid Transfer" {
  given StandardState
  when Transfer amount 100.00 from "A" to "B" using state
  then result.ledger["A"] == 900.00
}
```

---

### 6.1 Logic Completeness (100% Coverage)

To ensure system reliability, the compiler enforces **100% Branch Coverage** on user logic.

* **The Rule**: Every branch (`if` / `else` / `match` arm) must be executed by at least one scenario.
* **Violation**: Emits `TRU900: Incomplete Logic detected. Line X is never executed.`
* **The `unreachable` Keyword**: Developers must explicitly mark theoretically impossible paths.

```trulic
match status {
  Draft     => ...
  Confirmed => ...
  _ => unreachable("Status logic is exhaustive by design")
}
```

---

### 6.2 Replay Tokens

To facilitate *Zero‑Repro* debugging, the runtime supports generating **Replay Tokens**.

* **Trigger**: Any `SystemError` or explicit failure logging.
* **Format**: Base64‑encoded string containing function inputs + Context (Time/TraceID).
* **Usage**: Paste into the IDE to instantly instantiate a Scenario reproducing the failure.

---


## 7. Fixtures

Reusable constants for scenarios.

```trulic
fixture StandardState {
  state = Accounts {
    ledger = { "A": 1000.00, "B": 500.00 }
  }
}

```

---

## Future Considerations

The following features and ideas are not part of the current Trulic specification, but are under consideration for future versions:

### WASM Support

Trulic aims for universal logic reuse via the WASM Component Model.

* **Strategy**: Use NativeAOT‑LLVM to compile generated C# into a standalone `.wasm` module.
* **Interface**: Generate WIT (WebAssembly Interface Types) definitions for TypeScript, Rust, and Go.
* **Living Docs**: WASM module powers interactive documentation sites where scenarios can be executed in the browser.

### Replay Tokens (Zero-Repro Bug Reports)

**Concept:** Debugging production errors by instantly reproducing the state locally.

**Mechanism:**

- Runtime catches a SystemError or Rule Violation.
- Serializes the Context (Time, TraceId) and Input Arguments into a compressed Base64 string.
- Developer pastes this string into the IDE.
- The IDE spins up a temporary in-memory Scenario initialized with that exact data.

**Value:** Eliminates the "Works on my machine" problem entirely.

### Adversarial Fuzzing (The Auto-QA)

**Concept:** The compiler writes tests that the developer forgot.

**Mechanism:**

- The compiler analyzes Type Constraints (e.g., type Zip check len == 5).
- Uses a library like Bogus or FsCheck to generate thousands of valid random inputs.
- Feeds these inputs into pure functions during a "High Assurance" build mode.
- Output: If it finds a crash or rule violation, it auto-generates a .trulic scenario file that reproduces the failure.

**Value:** Finds edge cases (overflows, boundary conditions) that manual testing misses.

#### Visual Architecture (Auto-Diagrams)

**Concept:** Flowcharts that never go out of date.

**Mechanism:**

- Parser extracts the flow of data through Shapes and Functions.
- Emits a .mermaid file during the build.
- Visual Studio renders this as a live graph.

**Value:** Instant onboarding for new developers; visualization of complex state machines.