# Trulic: Domain Logic DSL (v0.3)

**Status**: Draft

**Trulic** (from *Truth + Logic*) is a **domain‑focused specification language** for expressing business rules and invariants as executable, verifiable logic.

Trulic is **not** a general‑purpose programming language. It is designed to implement the **domain core / kernel** of an application: the part that defines what is valid, what transitions are allowed, and how business decisions are derived from inputs.

The generated output is idiomatic C#, intended to be embedded inside a larger .NET application that provides infrastructure, I/O, persistence, and orchestration.

---

## What is Trulic?

At its heart, Trulic is a **Domain-Specific Language (DSL)** for modeling domain complexity. It solves the problem of "business logic drift"—where requirements and implementation diverge—by treating specifications (scenarios) as executable, verifiable assertions.

It is designed to be embedded within a larger "host" application (currently .NET/C#). You write your critical domain rules in `.trulic` files, and the compiler generates the C# code to execute them.

Most business logic is expressed as `pure` functions. When controlled access to system data is required (such as a frozen "now" time, a correlation ID, or deterministic randomness), Trulic provides `contextual` functions with explicitly declared capabilities.

---

## Key Classifications

| Category              | Description                                                                                                                                                                                                                                 |
| --------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Language**          | Trulic is a small, standalone **domain-specific language** with its own syntax, type system, and semantics, focused exclusively on modeling business rules and invariants.                                                                  |
| **Compiler**          | Trulic is compiled via a .NET-based toolchain into idiomatic C# code intended to live inside a larger application. The generated code is explicit, predictable, and easy to debug.                                                          |
| **Domain Guardrails** | Trulic prevents *domain bugs* (invalid states, missing data, illegal transitions) by construction. It does **not** attempt to mask low-level runtime defects, which remain the responsibility of the host language and surrounding tooling. |

---

## Core Philosophy

Trulic operates on a **Correct by Construction** philosophy focused on preventing domain bugs while remaining explicit about what it does *not* guarantee.

### 1. Total Purity & Explicit Capabilities

Logic in Trulic is deterministic. Trulic separates domain logic into two function kinds:

* **`pure` functions**: the default for business rules. They cannot access time, randomness, IDs, or any external systems.
* **`contextual` functions**: boundary adapters that may access explicitly declared **capabilities** (e.g., `Moment`, `CauseId`, `Seed`) via a `using [...]` clause.

Capabilities are never global or ambient. They are explicitly declared per `contextual` function and supplied by the host/runtime.

This keeps the domain core predictable and testable while still allowing controlled interaction at the boundary when required.

### 2. Contract-First (Valid by Construction)

Behavior is defined via explicit preconditions (`check`) and data invariants (`rules`).

* **Fail-Fast Validation**: Data cannot exist in an invalid *domain* state within Trulic. Validation happens at construction or at the host boundary.
* **Explicit Constraints**: Rules are first-class citizens, ensuring that types like `Email` or `ZipCode` always satisfy their domain requirements.

### 3. Verified Builds (Executable Specifications)

In Trulic, **tests are not separate from domain logic**. Scenarios are written alongside the rules they specify.

* Scenarios are **transpiled** into standard .NET test suites that execute against the actual generated domain code.
* If a scenario fails during test execution, the build fails.
* Scenarios serve as executable documentation of allowed business behavior.
* Because scenarios are executed as standard .NET tests, you get perfect fidelity between testing and production—both use the same runtime.

### 4. Explicit Domain Failures

Trulic focuses on making *domain-level* failures explicit and visible in the type system.

* **Null-Free Core**: Missing data is modeled using `Option<T>`.
* **Business Errors as Data**: Expected domain failures are modeled using `Result<T, E>`.

Trulic does not attempt to universally mask low-level runtime defects (such as arithmetic overflow or invalid indexing). These remain programmer responsibilities and are treated as defects, not domain outcomes.

### 5. Logic Completeness via Instrumented Verification

Public domain logic is expected to be fully specified via scenarios.

To ensure completeness without requiring an interpreter, Trulic uses **Instrumented Verification**:

* **Semantic Coverage Probes**: The compiler injects "semantic probes" into the generated code to track:
  - **Decision-Point Coverage (DPC)**: Every logical branch defined in the Trulic source is exercised by a specific scenario.
  - **Scenario Obligation for Public Contracts (SOPC)**: Every public success and error outcome is explicitly demonstrated by a scenario.
* **Build Enforcement**: The build pipeline fails if the generated test suite reports unmet obligations (probes that were not hit).

Scenarios are used to demonstrate:

* Valid success outcomes
* Expected domain error cases
* Legal state transitions

This prevents under-specified or "happy-path-only" domain logic from evolving unnoticed.

---

## Design Principles

### 1. Pure, Deterministic Domain Logic

All Trulic functions are **pure** and deterministic.

* No I/O
* No global state
* No ambient context
* All dependencies are explicit inputs

This makes domain logic predictable, testable, and refactor‑safe.

---

### 2. Valid Domain States Only

Domain data is modeled using **constrained aliases**, **shapes**, and **unions**.

* Values are validated at construction
* If a value exists in Trulic, it is valid by domain rules
* Illegal combinations of data are not representable

Examples of prevented bugs:

* `Email` values without an `@`
* Orders without line items
* State transitions that skip required steps

---

### 3. Explicit Absence and Failure

Trulic does not allow `null`.

* Optional data is modeled with `Option<T>`
* Business failures are modeled with `Result<T, E>`

This makes all *domain‑level* failure paths visible in the type system and forces callers to handle them explicitly.

#### The Rejection Concept

Trulic uses a unified **rejection** model across the language to express domain-level failures:

* **Type Constraints**: Types can *reject* invalid values during construction
  - Syntax: `type Email: String check value.contains("@") rejects InvalidEmail`
  - If validation fails, construction is rejected with the specified error

* **Function Returns**: Functions declare what errors they can *reject with*
  - Syntax: `pure Calculate(x: Money): Money rejects CalculationError`
  - Functions use `reject ErrorVariant` to return errors
  - The success path uses plain `return value` without wrapping

* **Scenario Assertions**: Scenarios verify that operations *reject* as expected
  - Syntax: `rejects ErrorVariant` or `rejects with ErrorVariant { ... }`
  - Tests that the function rejected with the expected error type

This consistent use of "rejection" terminology creates a clear mental model: domain logic validates inputs and operations, **rejecting** those that don't meet requirements, rather than "failing" (which implies bugs) or "throwing exceptions" (which implies runtime errors).

---

### 4. Domain Errors vs Runtime Defects

Trulic makes a clear distinction between:

* **Domain errors**: expected business outcomes (e.g., `InsufficientFunds`, `InvalidStateTransition`)
* **Runtime defects**: programming mistakes (e.g., division by zero, index out of range)

Domain errors:

* Are part of the function contract
* Are modeled using `Result` or `Option`
* Must be handled explicitly

Runtime defects:

* Are not lifted automatically into domain results
* Indicate bugs in the implementation
* Should be prevented through modeling, reviews, and testing

This separation keeps domain logic honest and avoids hiding defects behind generic error handling.

---

### 5. Scenarios as Executable Domain Specifications

Trulic scenarios describe **observable business behavior**, not implementation details.

* Scenarios serve as executable specifications
* They document what the domain allows and forbids
* They guard against accidental business‑rule regressions

Scenarios focus on **meaningful domain outcomes**, not exhaustive execution paths or low‑level edge cases.

---

### 6. Always-Up-to-Date Documentation

Trulic will generate **product-owner-friendly documentation** directly from the same source that produces the executable C# output.

* **Always Current**: Documentation is derived from the compiler’s semantic model (types, rules, functions, and scenarios), so it stays in lockstep with the logic.
* **Scenario-Driven Specs**: Scenarios are emitted as readable Given/When/Then specifications, alongside the domain rules they assert.
* **No Failing Docs**: If a scenario fails during test execution, the build fails—so published docs are inherently consistent with verified behavior.
* **Structured for Tooling**: Documentation is emitted as a canonical JSON artifact (intended for downstream tooling to render into Markdown/HTML or other formats).
* **Co-Located with Output**: For now (pre-configuration), the JSON documentation is emitted next to the generated C# code.

---

## How Trulic Fits into an Architecture

Trulic enforces a **Functional Core / Imperative Shell** architecture.

1. **Domain Core (Trulic)**

   * Business rules
   * Domain invariants
   * State transitions

2. **Application Shell (Host Code)**

   * I/O
   * Persistence
   * APIs
   * Validation of raw input
   * Error recovery and retries

The shell feeds validated data into the Trulic core and reacts to the explicit domain outcomes it produces.

---

## Example

```trulic
module Commerce.Orders

// Fixtures use identifier-first syntax for better scannability
fixture StandardOrder("Basic draft order"): Order {
  Id: "o1"
  Email: "test@example.com"
  Status: Draft
}

fixture StandardUser("Default user"): User {
  Id: "u1"
  Role: Customer
}

type Email: String
  check value.contains("@")
  rejects InvalidEmail

union OrderStatus {
  Draft
  Submitted
  Paid
}

shape Order {
  Id: Uuid
  Email: Email
  Status: OrderStatus
}

pure Submit(order: Order, by: User): Order rejects OrderError {
  match order.Status {
    Draft => return order with { Status: Submitted }
    _     => reject InvalidStateTransition
  }
}

// Block-based scenario structure with feature/rule hierarchy
feature "Order Submission" {
  
  rule "Draft orders can be submitted" {
    
    scenario "Submission succeeds for valid draft" {
      given order = StandardOrder
      given user = StandardUser
      
      when Submit(order, by: user)
      
      then it.Status is Submitted
    }
  }
}
```

---

## Summary

Trulic’s goal is **domain correctness**, not universal runtime safety.

It prevents the most costly class of bugs — **invalid business logic** — while deliberately leaving low‑level execution concerns to the host language and surrounding tooling.

This keeps the language small, honest, and suitable for long‑lived domain cores.

---


# Trulic Language Specification

A pure, contract-driven specification language designed for narrative readability and rigid logical guarantees. The name derives from **Truth + Logic**.

## 1. Core Principles

- **Total Purity**: All logic defined in Trulic is pure. Functions are deterministic and side‑effect free.
- **Contract‑First**: Behavior is defined via explicit preconditions (`check`) and data invariants (`rules`). Validation is **fail-fast**; only the first failing invariant is reported.
- **Verified Builds (Smart Transpiler)**: Scenarios are not unit tests that can be skipped. They are **transpiled** into standard .NET test suites that execute against the actual generated domain code. The Trulic compiler verifies structural validity and generates both domain code and test code. If a scenario fails during test execution, the build fails.
- **Logic Completeness via Instrumented Verification**: The compiler ensures complete specification of public contracts and decision points through semantic probes injected into the generated code.
  - **Decision-Point Coverage (DPC)**: Tracks coverage on semantic decision points (not syntactic branches) via instrumentation.
  - **Scenario Obligation for Public Contracts (SOPC)**: Requires scenarios demonstrating all success outcomes of public functions, verified via probes.
  - **Release Builds**: Incomplete decision coverage or missing public contract scenarios cause the test suite to report failure, failing the build.
  - **Debug Builds**: Gaps cause the generated test suite to report warnings during test execution, but do not fail the build.
- **Safe Semantics (No Partial Operations)**: The standard library avoids partial operations. Arithmetic, indexing, and conversions are defined through checked or total operations that make failure explicit in the type system.
- **Null-Free Core**: `null` does not exist within the language. Missing data is exclusively modeled via `Option<T>`.
- **Explicit Capabilities**: System capabilities (time, causality, randomness) are explicitly declared per `contextual` function, not globally available.
- **Valid by Construction**: Domain types are valid by construction. If a value exists inside Trulic, it is guaranteed to be valid. Invalid data may only exist outside Trulic at the host boundary.
- **Implicit Input Binding**: The compiler introduces an implicit input-binding phase at the host boundary. Host code may pass primitives (strings, numbers) that map to simple aliases or DTOs. Complex shapes must be explicitly constructed or mapped by the host. Inputs are parsed and validated before function execution.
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
): Receipt 
  rejects LogError
  using [Moment, CauseId] {
  // Can access declared capabilities: Moment, CauseId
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

| Capability | Type             | Purpose                                                                       |
| :--------- | :--------------- | :---------------------------------------------------------------------------- |
| `Moment`   | `DateTimeOffset` | Frozen "now" time (UTC) for the execution                                     |
| `CauseId`  | `Guid`           | Deterministic causality root for ID derivation (Request/Event/Correlation ID) |
| `Seed`     | `TrulicSeed`     | Root seed for deterministic randomness (opaque type)                          |

Capabilities are:

- Not globals or ambient context
- Only accessible inside contextual functions
- Must be explicitly declared per function

#### Handling Contextual Logic in Tests (Context Fixture)

Tests must be deterministic. Trulic provides a built-in `Context` fixture to control system capabilities in scenarios.

* **Implicit Injection:** Values set in `Context` are automatically passed to `contextual` functions during scenario execution.
* **Explicit Override:** Capabilities can be passed as named arguments in `when` calls to override defaults.

```trulic
feature "Time-dependent Processing" {
  
  background {
    // Set default "Now" for all scenarios in this feature
    given Context with { 
      Moment: "2024-01-01T12:00:00Z" 
    }
  }
  
  rule "Orders use contextual time" {
    
    scenario "Time-dependent logic uses background context" {
      given order = StandardOrder
      
      // Compiler injects moment: "2024-01-01T12:00:00Z" from background
      when Process(order)
      
      then it.ProcessedAt is "2024-01-01T12:00:00Z"
    }
    
    scenario "Specific time override" {
      given order = StandardOrder
      
      // Explicitly override the injected value
      when Process(order, moment: "2025-01-01T00:00:00Z")
      
      then it.ProcessedAt is "2025-01-01T00:00:00Z"
    }
  }
}
```

Example with multiple capabilities:

```trulic
contextual ProcessOrder(
  order: Order,
  customer: CustomerId
): Receipt 
  rejects OrderError
  using [Moment, CauseId, Seed] {
  // Has access to: Moment, CauseId, Seed
  // Plus user parameters: order, customer
}
```

### 2.2 Documentation (Living Documentation)

Trulic promotes documentation to a **first-class language feature** to support "Living Documentation" for both Business Analysts and Developers. This solves three key problems:

1. **Lost Context**: Business rationale and domain rules are preserved through compilation
2. **Context Switching**: Developers see domain specifications directly in their IDE via IntelliSense
3. **Noise vs. Signal**: Clear distinction between implementation notes and domain specifications

#### 2.2.1 Triple-Slash Comments (`///`)

**Triple-slash comments** are documentation comments that attach to the nearest AST node and are preserved in generated code. Standard `//` comments remain private implementation details.

**Syntax:**
```trulic
/// Calculates the total discount based on customer tier.
/// Guest users are capped at 5% regardless of order size.
pure CalculateDiscount(amount: Money, tier: CustomerTier): Money {
  // Implementation note: TODO - optimize this calculation
  match tier {
    Guest => return amount * 0.05
    _ => return amount * 0.10
  }
}
```

**Attachable Nodes:**
- Functions (both `pure` and `contextual`)
- Type definitions (`type`, `shape`, `union`, `error`)
- Shape fields/properties
- Union variants
- Scenarios (for business-facing test documentation)

**C# Transpilation:**

Triple-slash comments are mapped to **XML Documentation Comments** (`///` in C#):

```csharp
/// <summary>
/// Calculates the total discount based on customer tier.
/// Guest users are capped at 5% regardless of order size.
/// </summary>
public static Money CalculateDiscount(Money amount, CustomerTier tier)
{
  // Implementation note: TODO - optimize this calculation
  // ...
}
```

This enables **IntelliSense support** in Visual Studio, VS Code, and other C# IDEs, allowing developers to see domain specifications without leaving their editor.

**Multiple Lines:**

Multiple consecutive `///` comments are concatenated:

```trulic
/// Validates order transitions according to business rules.
/// 
/// Orders must follow the state machine:
/// Draft → Confirmed → Shipped → Delivered
pure ValidateTransition(from: OrderStatus, to: OrderStatus): Boolean
```

#### 2.2.2 Rationale Blocks

**Rationale blocks** capture high-level business justifications separate from technical implementation. They are available for `feature` and `rule` nodes in scenarios.

**Syntax:**

```trulic
feature "Discount Pricing" {
  
  rationale {
    Guest users have restricted discounts to prevent abuse
    of promotional codes without account verification.
    
    This policy was established after the Q3 2023 incident
    where automated bots exploited unlimited guest discounts.
  }
  
  rule "Guest discount cap" {
    
    rationale {
      The 5% cap balances conversion optimization (allowing
      first-time buyers a small discount) with fraud prevention.
    }
    
    scenario "Guest users receive maximum 5% discount" {
      /// This scenario verifies the guest discount ceiling
      given user = GuestUser
      and amount = Money(100.00, "USD")
      
      when CalculateDiscount(amount, user.Tier)
      
      then it is Money(5.00, "USD")
    }
  }
}
```

**Purpose:**

- **Context Preservation**: Captures the "why" behind business rules
- **Onboarding**: Helps new team members understand domain decisions
- **Audit Trail**: Documents business policy evolution
- **Product Owner Visibility**: Surfaces in generated documentation for non-technical stakeholders

**C# Transpilation:**

Rationale blocks are **not** included in generated C# code but are preserved in:

1. **Generated Documentation JSON**: Used for product-owner-friendly documentation
2. **Test Class Remarks**: Added as XML `<remarks>` tags on generated test classes

Example test class:

```csharp
/// <summary>
/// Feature: Discount Pricing
/// </summary>
/// <remarks>
/// Rationale: Guest users have restricted discounts to prevent abuse
/// of promotional codes without account verification.
/// 
/// This policy was established after the Q3 2023 incident
/// where automated bots exploited unlimited guest discounts.
/// </remarks>
[TestFixture]
public class DiscountPricingTests
{
  // Generated test methods...
}
```

#### 2.2.3 Scenario Injection (Usage Examples)

**Scenario Injection** automatically adds a **Verified Scenarios** list to the `<remarks>` section of function documentation. This provides a concise reference to all scenarios that demonstrate and validate the function's behavior.

**Purpose:**

- **Living Examples**: Scenario references stay in sync with code because they're derived from passing tests
- **Discoverability**: Developers see which scenarios validate each function without leaving their IDE
- **Context-Rich**: Includes the feature and rule context for business understanding
- **Verified Accuracy**: Only passing scenarios appear in the list, ensuring documentation accuracy

**Mechanism:**

When scenarios reference a function in their `when` clause, the compiler automatically:

1. Identifies which public functions are used in each scenario
2. Extracts the scenario name and its feature/rule context
3. Injects a "Verified Scenarios" list in the function's `<remarks>` XML documentation
4. Maintains the list as scenarios are added, modified, or removed

**Trulic Source:**

```trulic
/// Calculates the discount rate based on customer tier.
/// Guest users are capped at 5% to prevent promotional abuse.
pure CalculateTierDiscount(
  tier: CustomerTier,
  orderAmount: Decimal
): Decimal {
  match tier {
    Guest => return 5.0
    Standard => return 10.0
    Premium(_) => return 15.0
  }
}

feature "Discount Pricing" {
  rule "Guest discount cap" {
    scenario "Guest users receive maximum 5% discount" {
      given tier = CustomerTier.Guest
      and amount = 100.0
      
      when CalculateTierDiscount(tier, amount)
      
      then it is 5.0
    }
  }
  
  rule "Standard tier benefits" {
    scenario "Standard customers receive 10% discount" {
      given tier = CustomerTier.Standard
      and amount = 100.0
      
      when CalculateTierDiscount(tier, amount)
      
      then it is 10.0
    }
  }
}
```

**Generated C# with Injected Scenarios:**

```csharp
/// <summary>
/// Calculates the discount rate based on customer tier.
/// Guest users are capped at 5% to prevent promotional abuse.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Verified Scenarios:</strong>
/// <list type="bullet">
///   <item><description>Discount Pricing: Guest discount cap: Guest users receive maximum 5% discount</description></item>
///   <item><description>Discount Pricing: Standard tier benefits: Standard customers receive 10% discount</description></item>
/// </list>
/// </para>
/// </remarks>
/// <param name="tier">Customer tier for discount calculation</param>
/// <param name="orderAmount">Order amount to calculate discount for</param>
/// <returns>Discount percentage (0-100)</returns>
public static decimal CalculateTierDiscount(
    CustomerTier tier,
    decimal orderAmount)
{
  // Implementation...
}
```

**IntelliSense Benefits:**

When a developer hovers over `CalculateTierDiscount` in their IDE, they see:

- The function's purpose from `///` comments (in the summary)
- A "Verified Scenarios" list showing which test scenarios validate this function
- The full context path: Feature → Rule → Scenario
- Confidence that the function is tested and the examples are accurate

**Combining with Manual Remarks:**

If the developer adds their own remarks in the `///` comments, the scenario list is appended:

```trulic
/// Calculates the discount rate based on customer tier.
/// 
/// We prioritize long-term retention over one-time acquisition.
/// This policy drives our tiered discount structure.
pure CalculateTierDiscount(tier: CustomerTier, amount: Decimal): Decimal
```

Generates:

```csharp
/// <summary>
/// Calculates the discount rate based on customer tier.
/// </summary>
/// <remarks>
/// <para>We prioritize long-term retention over one-time acquisition.</para>
/// <para>This policy drives our tiered discount structure.</para>
/// <para>
/// <strong>Verified Scenarios:</strong>
/// <list type="bullet">
///   <item><description>Discount Pricing: Guest discount cap: Guest users receive maximum 5% discount</description></item>
///   <item><description>Discount Pricing: Standard tier benefits: Standard customers receive 10% discount</description></item>
/// </list>
/// </para>
/// </remarks>
public static decimal CalculateTierDiscount(
    CustomerTier tier,
    decimal orderAmount)
```

**Configuration:**

Scenario injection can be controlled per function:

- **Automatic** (default): All scenarios using the function appear in the Verified Scenarios list
- **Disabled**: Use a compiler directive or attribute to exclude scenario injection for specific functions
- **Filtered**: Only scenarios from specific features or rules can be injected using configuration

**Rationale Integration:**

When combined with rationale blocks, the generated documentation provides complete context:

```trulic
feature "Discount Pricing" {
  rationale {
    We prioritize long-term retention over one-time acquisition.
  }
  
  rule "VIP Discount" {
    scenario "Premium members get enhanced discount" {
      when Calculate(cart)
      then it.Discount > standardDiscount
    }
  }
}

/// Calculates the final discount for a shopping cart.
pure Calculate(cart: Cart): Result<Money, Error>
```

Generates:

```csharp
/// <summary>
/// Calculates the final discount for a shopping cart.
/// </summary>
/// <remarks>
/// <para>We prioritize long-term retention over one-time acquisition.</para>
/// <para>
/// <strong>Verified Scenarios:</strong>
/// <list type="bullet">
///   <item><description>Discount Pricing: VIP Discount: Premium members get enhanced discount</description></item>
/// </list>
/// </para>
/// </remarks>
public static Result<Money, Error> Calculate(Cart cart)
```

The rationale from the feature is extracted and included as context in the remarks, alongside the verified scenarios.

**Best Practices:**

1. **Scenario Naming**: Use descriptive scenario names that clearly convey the behavior being verified
2. **Focused Scenarios**: Create scenarios that demonstrate distinct use cases of the function
3. **Meaningful Context**: Ensure feature and rule names provide business context
4. **Balanced Coverage**: Include enough scenarios to document behavior without overwhelming the reader
5. **Integration with Rationale**: Use rationale blocks at the feature level to provide business context that complements the scenario list

#### 2.2.4 Documentation Semantics

**Visibility Rules:**

- `///` comments are **always public** (visible in generated code and docs)
- `//` comments are **always private** (stripped from generated code)
- Rationale blocks are **public for documentation**, but not in C# code

**Attachment Behavior:**

Documentation comments attach to the **immediately following** AST node:

```trulic
/// This documents the Email type
type Email: String
  check value.contains("@") rejects InvalidEmail

/// This documents the entire Order shape
shape Order {
  /// This documents the Id field
  Id: Uuid
  
  /// This documents the Email field
  Email: Email
}
```

**Blank Lines:**

Blank lines between `///` comments and the target node break the attachment:

```trulic
/// This will NOT attach to CalculateDiscount
// (blank line breaks the connection)

pure CalculateDiscount(amount: Money): Money
```

**Best Practices:**

1. **Be Concise**: Keep `///` comments focused on "what" and "why", not "how"
2. **Use Rationale for Policy**: Capture business decisions and their context
3. **Document Public APIs**: All public functions should have `///` documentation
4. **Avoid Redundancy**: Don't restate what the code already says
5. **Think of Your Audience**: 
   - `///` for developers consuming the API
   - `rationale` for product owners and business analysts

## 3. Type System & C# Mapping

Trulic employs a structural type system that is **transpiled** to idiomatic, safe C# types.

### 3.1 Primitives

Trulic types map to C# types as follows:

| Trulic Type | Backing C# Type        | Notes                                 |
| :---------- | :--------------------- | :------------------------------------ |
| `Integer`   | `long`                 | 64‑bit signed. Guarded arithmetic.    |
| `Decimal`   | `decimal`              | 128‑bit financial precision.          |
| `Byte`      | `byte`                 | 8‑bit unsigned.                       |
| `Boolean`   | `bool`                 | `true` or `false`.                    |
| `String`    | `string`               | UTF‑8 text. **Cannot be null.**       |
| `Date`      | `DateOnly`             | No time component.                    |
| `Time`      | `TimeOnly`             | Time of day only.                     |
| `DateTime`  | `DateTimeOffset` (UTC) | Strict UTC point in time.             |
| `ZonedDate` | `DateTimeOffset`       | Date+Time+Zone (for user scheduling). |
| `Duration`  | `TimeSpan`             | Precise time span.                    |
| `Uuid`      | `Guid`                 | Canonical RFC 4122.                   |
| `Seed`      | `TrulicSeed`           | Opaque 64-bit state for PRNG.         |

### 3.2 Physical Units

Trulic provides type-safe physical units to prevent conversion errors. The backing implementation is a lightweight native subset inspired by `UnitsNet`, ensuring portability without external dependencies.

| Trulic Type | Backing C# Type       | Example Literal      |
| :---------- | :-------------------- | :------------------- |
| `Weight`    | `Trulic.Units.Weight` | `10.kg`, `500.grams` |
| `Length`    | `Trulic.Units.Length` | `100.meters`, `5.ft` |
| `Volume`    | `Trulic.Units.Volume` | `10.liters`          |

```trulic
// Usage
let load = 500.grams + 1.kg // Result is 1.5kg (Weight type)
```

### 3.3 Constrained Aliases (Validated Types)

Aliases impart semantic meaning to primitives and enforce validation logic. All constrained types are valid by construction—there is no "pending" or "unvalidated" state within Trulic.

- **Syntax**: `type <Name>: <BaseType> check <Condition> rejects <Error>`
- **Implementation**: Generates a C# `record struct` that wraps the validated value.
  - **Host Boundary**: At the boundary between host code and Trulic, the compiler generates an implicit input-binding phase that validates primitives before the Trulic function executes.
  - **Internal Invariant**: Once created, a constrained alias always holds a valid value. The type system guarantees validity.

```trulic
type ZipCode: String
  check value.length == 5 rejects InvalidFormat("Zip must be 5 chars")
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
- **Naming**: Union payload field names are PascalCase (C#-style properties).
- **Implementation**: Transpiles to a C# `abstract record` with `sealed` nested records (current) or native `union` types (future).
- **Forward Compatibility**: The backing implementation utilizes a **"Bridge Pattern"** (structs with pattern-matching support). This ensures zero-change migration to **Native C# Unions** (`union` / `enum class`) upon their release in future .NET versions.

```trulic
union PaymentMethod {
  Cash
  Card(Info: CardInfo)
}
```

### 3.6 Shapes (Domain Records)

Shapes define `rules` (invariants) that establish domain constraints. Validation is deep, recursive, and fail-fast.

- **Fail-Fast Validation**: The `rules` block executes checks in order and stops at the first failure. Only one error is reported. This design choice reflects that domain types answer "is this valid?" rather than "what are all the things wrong with it?" Accumulating multiple failures is a UX concern for form validation, not a domain guarantee.
- **Naming**: Shape property names are PascalCase (C#-style properties).
- **Implementation**: Transpiles to C# `record` types.
- **Validation**: A `Validate()` method is generated that recursively checks all children. This method is called automatically at function return boundaries (Output Guards).
- **Valid by Construction**: Shapes represent canonical domain states only. If multiple states are required (e.g., "Draft" vs "Published"), they must be modeled as distinct shapes with explicit conversions.

```trulic
// A canonical shape with strict invariants
shape Order {
  Id: Uuid
  Items: List<LineItem>
  rules {
    check Items.length > 0 rejects EmptyOrder
  }
}
```

### 3.7 Optionality (The "Air Lock")

Trulic enforces a **Null-Free Fortress**. `null` is illegal in Trulic logic.

- **Type**: `Option<T>`
- **Variants**: `Some(T)`, `None`.
- **Implementation**: Mapped to a C# `readonly struct Option<T>` that enforces explicit unwrapping.

### 3.8 System Failures (Explicit and Checked)

Operations that may fail (e.g., arithmetic overflow, division by zero, out-of-range access) are exposed through explicit, checked APIs. These failures must be modeled using `Result` or `Option`, making all failure paths visible in the type system.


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
): Accounts rejects TransferError {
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
): AuditLog 
  rejects LogError
  using [Moment, CauseId] {
  // Can access: Moment (current time), CauseId (correlation ID)
  // Plus user parameters: amount, from, to
}
```

**C# Transpilation**: Contextual functions are emitted as static methods with capability parameters last as optional parameters. If not provided, the trulic runtime will supply them.:

```csharp
public static Result<AuditLog, LogError> RecordTransfer(
    Money amount,                   // User parameter
    AccountId from,                 // User parameter
    AccountId to,                   // User parameter
    DateTimeOffset? moment = null,  // Moment capability
    Guid? causeId = null            // CauseId capability
)
```

### 4.2 Signature & Return Types

Functions must explicitly declare their return type, including the error union. Type inference is intentionally **disabled** for function signatures to ensure explicit public contracts and API stability.

### 4.3 The "No Trap" Transpilation & Operator Lifting

To maintain ergonomics while ensuring safety, the AST rewriter performs **Operator Lifting**. This allows developers to write straightforward math expressions even when operands are wrapped in `Result<T>`.

### 4.4 Capability Access in Contextual Functions

Capabilities are accessed as named parameters within contextual functions:

```trulic
contextual ProcessOrder(order: Order): Receipt 
  rejects OrderError
  using [Moment, CauseId, Seed] {
  // Access capabilities directly by name
  let timestamp = Moment
  let correlationId = CauseId
  let (nextSeed, randomValue) = Seed.nextInteger()

  // Use in logic...
}
```

Each capability provides specific functionality:

- **Moment**: Current UTC time as `DateTimeOffset`
- **CauseId**: Correlation/causality ID as `Guid`
- **Seed**: Deterministic random number generator as `TrulicSeed`

### 4.5 The Pipe Operator (`|>`)

Trulic supports the F# style pipe operator for chaining functions. The pipe operator is **Result-Aware** (Auto-Lifting).

### 4.6 Implicit Input Binding (Host Boundary Only)

To preserve host ergonomics without overload explosion, the compiler introduces an implicit input-binding phase at the host boundary before function execution.

- **Mechanism**: The compiler generates a wrapper that:
  1. Accepts primitives (e.g., `string`, `decimal`) that map to simpler parameters, or already-validated Trulic types from the host
  2. Parses and validates inputs before the Trulic function body runs
  3. Returns a deterministic error on the first validation failure (fail-fast)
- **Trulic Code**: Function signatures remain clean. An internal wrapper mechanism handles validation at the boundary; this is transparent to Trulic code.
- **Benefit**: Host code can call functions ergonomically (e.g., `Process("12345")`) while maintaining the guarantee that all values inside Trulic are valid by construction.

```trulic
// Clean Trulic signature
pure ShipOrder(order: Order): Receipt rejects OrderError

// Host can call with:
// - A primitive DTO (validated at boundary)
// - An already-validated Order instance
// Validation errors are returned as Result.Error, never thrown
```

## 6. Verification & Scenarios

Scenarios act as mandatory executable specifications using a block-based structure.

**Key Rule**: Scenarios are **transpiled** into standard .NET test suites. If a scenario fails during test execution, the build fails.

**Structure**: Scenarios are organized in a strict hierarchy: `Feature` → `Rule` → `Scenario`

**Calling Functions**: In `when` clauses, argument names are optional.

- You can pass arguments positionally: `when CalculateDiscount(100.0, 10.0)`
- Or by name for clarity: `when Transfer(amount: 100.00, from: "A", to: "B")`
- You may mix both; if you do, positional arguments must come first

```trulic
feature "Account Transfers" {
  
  background {
    given state = StandardState
  }
  
  rule "Valid transfers update balances" {
    
    scenario "Transfer deducts from source" {
      when Transfer(amount: 100.00, from: "A", to: "B", state: state)
      
      then Ledger["A"] is 900.00
    }
  }
}
```

**Asserting Return Values**: Use `it` to reference the return value of the `when` expression.

```trulic
scenario "Boolean return value" {
  when IsValid(order)
  
  then it is true
}

scenario "String return value" {
  when GetMessage()
  
  then it is "Hello"
}

scenario "Numeric return value" {
  when CalculateDiscount(100.0, 10.0)
  
  then it is 10.0
}
```

For complex return types (shapes, unions), you can assert members in two equivalent ways:

- **Inline**: use an explicit subject (e.g., `it.Total`)
- **Block form**: inside `then { ... }`, bare identifiers are treated as members of `it` (so `Total` means `it.Total`)

```trulic
scenario "Complex return value" {
  when ProcessOrder(order)
  
  then {
    Status is Confirmed
    Total is 100.00
  }
}
```

### 6.0 Table-Driven Scenarios

For scenarios that need to test multiple input combinations, use typed parameters with an `examples` block:

```trulic
rule "Pricing Logic" {

  // 1. Define Typed Parameters in scenario signature
  scenario "Bulk Pricing Calculation" (qty: Integer, expectedTotal: Decimal) {
    
    // 2. Use variables naturally (No <brackets>)
    given items = [ LineItem { Quantity: qty } ]

    when Calculate(items)

    then it.Total is expectedTotal
  }
  
  // 3. Provide Data in examples block
  examples {
    | qty | expectedTotal |
    | 1   | 10.00         |
    | 5   | 45.00         | // Discount applied
    | 10  | 80.00         | // Bulk discount
  }
}
```

### 6.1 Logic Completeness via Instrumented Verification (Decision-Point Coverage & Scenario Obligation)

To ensure system reliability and prevent under-specification, Trulic enforces **Logic Completeness** through **Instrumented Verification**:

Instead of executing scenarios during compilation, the compiler injects "semantic probes" into the generated code. These probes track which decision points and public contract outcomes have been exercised during test execution. The generated test suite validates that all obligations are met.

#### 6.1.1 Decision-Point Coverage (DPC) via Instrumentation

**Definition**: A decision point is any expression or construct that can yield multiple semantically distinct outcomes, where the compiler can identify the set of possible outcomes.

Decision points include:

- **`if` expressions**:
  - A standalone `if` without an `else` has **two** decision outcomes: the `if` body when the condition is `true`, and the implicit fall-through (no-op) when the condition is `false`.
  - An `if` / `else if` / `else` chain is treated as a **single** decision point whose decision outcomes are each explicit branch (`if`, every `else if`, and `else`). If the chain has no final `else`, there is an additional implicit fall-through outcome when no branch condition holds.
- **`match` expressions**: Each pattern arm represents a decision outcome.
- **`Option<T>` unwrapping**: `Some` and `None` cases represent decision outcomes.
- **`Result<T, E>` handling**: `Ok` and `Error` cases represent decision outcomes.
- **Boolean operators with early exit** (`&&`, `||`): Each short-circuit path represents a decision outcome.

Decision points **do not** include:

- Collection operations (`.map`, `.filter`, `.fold`) — these are data transformations, not control flow decisions.
- Arithmetic or string operations — these are deterministic calculations.
- Function calls themselves — the decision points within the called function are tracked separately.

**Instrumentation Approach**:

- The compiler injects a probe call at each decision outcome to track coverage. For illustration, a probe might record the module, function, decision identifier, and branch taken (e.g., a call like `RecordDecisionPoint("Module.Function", "decision-1", "branch-a")`), but the exact API surface is implementation-defined.
- During test execution, these probes record which decision outcomes were exercised.
- After all tests complete, the coverage report is validated against the required obligations.

**Coverage Rule**:

- Every decision point must be exercised by at least one scenario.
- **Release Builds**: Uncovered decision points cause the test suite to report failure, failing the build.
- **Debug Builds**: Uncovered decision points cause the generated test suite to report warnings during test execution, but do not fail the build.
- **Unreachable Paths**: Developers must explicitly mark logically impossible paths using `unreachable("reason")`.

**Rationale**: DPC via instrumentation focuses on semantic decisions rather than syntactic branches. Unlike line coverage tools (which can be gamed), semantic probes ensure that business logic decision points are explicitly tested. This approach also ensures perfect fidelity between testing and production, as both use the same .NET runtime.

#### 6.1.2 Scenario Obligation for Public Contracts (SOPC) via Instrumentation

**Definition**: Every `public` function must have at least one scenario demonstrating each **success outcome** (returning an `Ok` result with semantically distinct output states) and each **reachable error outcome**.

**Instrumentation Approach**:

- The compiler injects probes at each public function's success and error return points. In the generated code, this may appear as calls to a coverage API that records a contract identifier and an outcome identifier (illustrative example: `RecordContractOutcome(contractId, outcomeId)`).
- During test execution, these probes record which contract outcomes were exercised.
- After all tests complete, the coverage report validates that all public contract obligations are met.

**Obligation Rule**:

- If a public function can produce multiple semantically distinct success outputs (e.g., different states, different calculated values based on inputs), there must be scenarios demonstrating each distinct outcome.
- Functions returning `Result<T, E>` must have scenarios covering:
  - At least one success case (`Ok` path) for each distinct business outcome.
  - At least one error case for each reachable error variant in `E`.
- Functions with complex state machines (unions like `OrderStatus`) must demonstrate transitions between states.

**Exemptions**:

- `private` functions are not subject to SOPC (they are implementation details).
- Simple public functions may be exempted if they meet **all** of the following criteria:
  - No decision points (no `if`, `match`, `Option`/`Result` unwrapping).
  - Single, deterministic output for any valid input (e.g., `pure GetFullName(first: String, last: String): String = first + " " + last`).
  - No complex business logic or state transitions.
  - Examples: property concatenation, simple unit conversions, straightforward formatting.

**Release Builds**: Missing scenario obligations for public contracts cause the test suite to report failure, failing the build.
**Debug Builds**: Missing scenario obligations cause the generated test suite to report warnings during test execution, but do not fail the build.

**Rationale**: SOPC via instrumentation ensures that external API contracts are explicitly specified and validated. It prevents "API drift" where public functions evolve without corresponding specification updates. Unlike generic code coverage tools, SOPC probes track semantic obligations, not just line hits.

#### 6.1.3 Interaction Between DPC and SOPC

- **DPC** ensures internal logic correctness (all decision paths are tested).
- **SOPC** ensures external contract completeness (all public behaviors are specified).
- Together, they provide both **internal coverage** (no hidden bugs) and **external clarity** (clear contracts).

**Relationship**: For public functions, DPC and SOPC often require overlapping coverage. However, they serve distinct purposes:

- **DPC** applies to all functions (public and private) and requires coverage of all decision outcomes, including internal implementation details.
- **SOPC** applies only to public functions and requires coverage of semantically distinct contract outcomes (success cases and reachable error cases).
- A private function with decision points needs only DPC coverage.
- A public function needs both: DPC for all internal decision outcomes, and SOPC for all contract-level success/error outcomes.

**Example**:

```trulic
// Public function subject to both DPC and SOPC
pure CalculateDiscount(
  amount: Money,
  tier: CustomerTier
): Money rejects DiscountError
{
  // DPC: This 'match' creates 1 decision point with 3 decision outcomes (Bronze, Silver, Gold)
  match tier {
    Bronze => return amount * 0.05
    Silver => return amount * 0.10
    Gold => return amount * 0.15
  }
}

// SOPC requires scenarios demonstrating all three success outcomes:
feature "Discount Calculation" {
  
  rule "Discounts vary by customer tier" {
    
    scenario "Bronze tier gets 5% discount" {
      given amount = Money(100.00, "USD")
      and tier = CustomerTier.Bronze

      when CalculateDiscount(amount, tier)

      then it is Money(5.00, "USD")
    }

    scenario "Silver tier gets 10% discount" {
      given amount = Money(100.00, "USD")
      and tier = CustomerTier.Silver

      when CalculateDiscount(amount, tier)

      then it is Money(10.00, "USD")
    }

    scenario "Gold tier gets 15% discount" {
      given amount = Money(100.00, "USD")
      and tier = CustomerTier.Gold

      when CalculateDiscount(amount, tier)

      then it is Money(15.00, "USD")
    }
  }
}

// Note: In this example, DPC and SOPC require the same three scenarios
// because the match arms directly correspond to public success outcomes.
// If DiscountError had reachable error cases (e.g., NegativeAmount),
// SOPC would additionally require scenarios demonstrating those error outcomes.
```

**Implementation Note**: The compiler injects semantic probes via AST analysis during code generation. The generated test suite collects probe hits and validates coverage after all tests execute. This replaces the need for an interpreter while maintaining the same correctness guarantees.

### 6.2 Replay Tokens (Logic Identity)

To facilitate "Zero-Repro" debugging in production environments, the runtime supports generating Replay Tokens. To verify that the token matches the current code version, the token includes a Logic Hash.

- **Trigger**: On any `SystemError` or explicit failure logging in production.
- **Format**: `TRULIC-v1::{ModuleHash}::{CommitSha}::{Base64ContextAndInputs}`.
  - **ModuleHash**: SHA-256 of the compiled Trulic logic (generated C#). Ensures the rules haven't changed.
  - **CommitSha**: Git hash (if available) for source linking.
  - **Payload**: The Context and Inputs.
- **Usage**: Developers can paste this token into a test runner or IDE tool. If the Hash matches, a test instantiates with the captured inputs. If it mismatches, the tool warns that behavior may differ from production.
- **Integration**: Replay tokens can be used to generate new test cases or reproduce failures locally using the standard test suite and debugging tools.

## 7. Fixtures

Reusable constants for scenarios using identifier-first syntax with optional descriptions.

```trulic
// Identifier-first syntax improves code scannability
fixture StandardState("Base ledger state"): Accounts {
  Ledger: {
    "A": 1000.00,
    "B": 500.00
  }
}

fixture StandardUser("Default customer"): User {
  Id: "u1"
  Role: Customer
}
```

## 8. Standard Library Modules

Trulic provides specific modules to handle complex domain logic safely.

### 8.1 Money

A specialized record preventing currency mismatches.

### 8.2 BusinessCalendar (Backed by Nager.Date)

Safe date calculation logic.

# Architecture & Tooling

The Trulic compiler is built as a **.NET Source Generator**.

## 1. Compiler Stack (Smart Transpiler Architecture)

1. **Frontend (Parsing)**: Uses **Pidgin** to parse `.trulic` files into a custom AST.
2. **Middleend (Analysis & Instrumentation)**:
   - **Structural Verification**: Validates type safety, contract completeness, and semantic correctness via AST analysis.
   - **Probe Injection**: Identifies decision points and public contract outcomes, planning where to inject semantic probes.
3. **Backend (Code Generation)**: Uses **Roslyn SyntaxFactory** to emit two artifacts:
   - **Domain Code**: Safe, idiomatic C# implementation of the Trulic logic with injected semantic probes.
   - **Test Suite**: Standard .NET test files transpiled from Trulic scenarios. Each scenario becomes a test method that exercises the domain code and validates coverage obligations.

**Key Architectural Shift**: Instead of executing scenarios during compilation (interpreter approach), the compiler transpiles them into standard .NET tests. This delegates execution to the battle-tested .NET runtime, ensuring perfect fidelity between testing and production while maintaining Logic Completeness guarantees via instrumented verification.

## 2. Interoperability

Trulic creates a "Functional Core" within an "Imperative Shell".

## 3. Exposure Pattern (Facade & Implicit Entry)

To satisfy both performance and usability, the Source Generator emits code in a "Dual Exposure" pattern.

1. **Static Core (Performance)**: The implementation resides in a `public static partial class`.
2. **Interface Facade (Ergonomics)**: The generator emits an interface and default implementation that serves as the **Implicit Entry Point**.
   - **Mechanism**: Methods in the Facade accept raw C# types (e.g., `string`) or Trulic types. Raw inputs are wrapped and passed to the core, where **Input Guards** resolve their validity safely.

```csharp
// Generated Interface Facade
public interface IOrderProcessing {
    // Allows calling with raw "12345" string; Input Guards inside core handle validation.
    Result<Order, OrderError> CreateOrder(string zip, string name);
}
```

## 4. Serialization & Persistence

Trulic treats serialization as a high-risk boundary. The compiler generates artifacts to ensure data integrity at rest.

- **JsonConverters**: Custom `System.Text.Json` converters are generated for all Aliases and Shapes. They enforce validation during deserialization, throwing standard `JsonException` if invariants are violated.
- **Persistence Hooks**: For document stores (e.g., RavenDB), Trulic generates `Validate()` extensions that must be hooked into the database `OnLoad` lifecycle event. This prevents "Invalid Objects" (which bypass constructors via reflection) from existing unchecked within the application memory.
