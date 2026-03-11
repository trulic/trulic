# Trulic: Domain Logic DSL (v0.3)

**Status**: Draft

## Table of Contents

- [Overview](#what-is-trulic)
- [Part 1: Language Specification](#part-1-language-specification)
- [Part 2: Architecture & Tooling](#part-2-architecture-tooling)
- [Part 3: Future Directions](#part-3-future-directions)
- [Part 4: Missing features and limitations](#part-4-missing-features-and-limitations)

## Curated Examples

The repository keeps a small, non-exhaustive set of examples focused on practical value:

- `examples/Shared.trulic` — shared aliases used by other example modules via imports
- `examples/Core.trulic` — core modeling patterns (traits, transitions, deep updates, decision table, division/rounding)
- `examples/EventsAndProjections.trulic` — write-side event emission and read-side projections
- `examples/SagaOrchestration.trulic` — saga state machines, contracts, intents, and scenario verification
- `examples/Governance.trulic` — typed tags, governance metadata, and sanitization boundaries
- `examples/AdvancedPatterns.trulic` — contextual capabilities, generic envelopes, and bytes usage

---

**Trulic** (from _Truth + Logic_) is a **domain‑focused specification language** for expressing business rules and invariants as executable, verifiable logic.

Trulic is **not** a general‑purpose programming language. It is designed to implement the **domain core / kernel** of an application: the part that defines what is valid, what transitions are allowed, and how business decisions are derived from inputs.

The intended output is host-language code (for example, C#), embedded inside a larger application that provides infrastructure, I/O, persistence, and orchestration.

---

## What is Trulic?

Trulic is a **Domain-Specific Language (DSL)** for modeling domain complexity. Verification blocks are executable assertions that prevent business‑logic drift.

It is intended to be embedded within a larger host application: write critical rules in `.trulic` files, and tooling can translate them into host-language artifacts (for example, C#) to execute them.

Most business logic is expressed as `pure` functions. When controlled access to system data is required (such as a frozen "now" time, a correlation ID, or deterministic randomness), Trulic provides `contextual` functions with explicitly declared capabilities.

## Branding

<svg style="position: left; margin-right: 10px;" viewBox="0 0 100px 100px" xmlns="http://www.w3.org/2000/svg">
    <style>
        :root {
            --c-primary: #7C3AED;
            --c-secondary: #10B981;
        }
    </style>
    <polygon points="5,25 95,25 85,38 15,38" fill="var(--c-primary)"></polygon>
    <rect x="20" y="50" width="60" height="10" fill="var(--c-primary)" rx="1"></rect>
    <rect x="35" y="38" width="12" height="57" fill="var(--c-secondary)"></rect>
    <rect x="53" y="38" width="12" height="57" fill="var(--c-secondary)"></rect>
    <rect x="47" y="50" width="6" height="10" fill="var(--c-primary)"></rect>
</svg>

### Color Palette

| Color Name      | Hex Code | Usage                                                                                                                                                                  |
| --------------- | -------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Luminous Purple | #7C3AED  | The primary structural color. Applied to the emblem's canopy, core syntax keywords (shape, pure, verify), active UI states, and primary hyperlinks.                    |
| Vibrant Emerald | #10B981  | The semantic color of truth. Applied exclusively to passing verifications, valid state transitions, successful terminal output, and type names in syntax highlighting. |
| Purple Tint     | #F5F3FF  | Used for foundational surfaces. Applied as a background wash to group related logic blocks, highlight active IDE lines, and separate documentation sections.           |
| Deep Slate      | #0F172A  | The framing color. Applied to primary narrative typography, dark-mode code backgrounds, IDE window bounds, and structural layout borders.                              |
| Explicit Rose   | #E11D48  | The semantic color of rejection. Applied exclusively to compiler errors, unmet verification obligations, rejected domain transitions, and invalid inputs.              |

---

## Key Classifications

| Category               | Description                                                                                                                                                                                                                                 |
| ---------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Language**           | Trulic is a small, standalone **domain-specific language** with its own syntax, type system, and semantics, focused exclusively on modeling business rules and invariants.                                                                  |
| **Tooling (Proposed)** | Trulic is intended to be translated by host-language tooling into explicit, predictable artifacts that live inside a larger application.                                                                                                    |
| **Domain Guardrails**  | Trulic prevents _domain bugs_ (invalid states, missing data, illegal transitions) by construction. It does **not** attempt to mask low-level runtime defects, which remain the responsibility of the host language and surrounding tooling. |

---

## Core Philosophy

Trulic operates on a **Correct by Construction** philosophy focused on preventing domain bugs while remaining explicit about what it does _not_ guarantee.

### 1. Total Purity & Explicit Capabilities

Logic in Trulic is deterministic. Trulic separates domain logic into two function kinds:

- **`pure` functions**: the default for business rules. They cannot access time, randomness, IDs, or any external systems.
- **`contextual` functions**: boundary adapters that may access explicitly declared **capabilities** (e.g., `Moment`, `CauseId`, `Seed`) via a `using [...]` clause.

Capabilities are never global or ambient. They are explicitly declared per `contextual` function and supplied by the host/runtime.

This keeps the domain core predictable and testable while still allowing controlled interaction at the boundary when required.

### 2. Contract-First (Valid by Construction)

Behavior is defined via explicit preconditions and data invariants (`check`).

- **Fail-Fast Validation**: Data cannot exist in an invalid _domain_ state within Trulic. Core validation happens at construction or at domain boundaries and stops at the first failure.
- **Accumulating Validation is Host-Only**: Any "validate all" behavior is provided by tooling as a host-facing helper and is not part of the domain core’s execution model.
- **Explicit Constraints**: Checks are first-class citizens, ensuring that types like `Email` or `ZipCode` always satisfy their domain requirements.

### 3. Verified Builds (Executable Specifications)

In Trulic, **tests are not separate from domain logic**. Verification blocks are written alongside the functions they specify.

- Verification blocks are executed by a verification runner against the domain logic artifacts produced by tooling.
- If a verification fails during execution, the build fails.
- Verifications serve as executable documentation of allowed business behavior.
- Verifications run against the same domain logic that the host uses in production, keeping test behavior aligned with runtime behavior.

### 4. Explicit Domain Failures

Trulic focuses on making _domain-level_ failures explicit and visible in the type system.

- **Null-Free Core**: Missing data is modeled using `Option<T>`.
- **Business Errors as Data**: Expected domain failures are modeled using `Result<T, E>`.

Trulic does not attempt to universally mask low-level runtime defects (such as arithmetic overflow or invalid indexing). These remain programmer responsibilities and are treated as defects, not domain outcomes.

### 5. Logic Completeness via Contract-Based Verification Obligations

Public domain logic is expected to be fully specified via verification blocks.

Trulic uses **Contract-Based Verification Obligations** to ensure completeness:

- **Contract Verification Obligations**: For every exported/public function:
  - **Happy Path Obligation**: At least one verification must exist where the function returns a success outcome.
  - **Contract Rejection Obligations**: For each declared rejection kind in the function's signature/contract, at least one verification must exist where the function returns that rejection kind.
  - **Closed Rejection Set**: It is a compile/verifier error if a function rejects with a kind not declared in its contract.
- **Trulic Cyclomatic Complexity (TCC)**: The number of required happy-path verifications increases based on cyclomatic complexity computed from the Trulic AST/IR (not emitted host artifacts), using the formula: `requiredHappy = 1 + floor((TCC - 1) / 4)`.
- **No Dead Contract Members**: Every declared rejection kind must be reachable and demonstrated by at least one verification.
- **Build Enforcement**: The build pipeline fails if any function lacks required verifications or declares rejection kinds without proof.

Verifications are used to demonstrate:

- Valid success outcomes (scaled by complexity)
- Expected domain error cases (all declared rejection kinds)
- Legal state transitions

This prevents under-specified or "happy-path-only" domain logic from evolving unnoticed.

### 6. Boundary Parsers (Parse, Don't Validate)

Trulic's fail-fast validation is correct for the domain core but problematic at boundaries where UX forms, APIs, and batch imports need accumulated error reporting.

The language model distinguishes two distinct validation artifacts for each type. Tooling may provide both:

- **Core Validator (`Validate`)**: Fail-fast validation used by Trulic constructors, function boundaries, and the domain core. It stops at the first failure to keep the domain model pure and efficient.
- **Host Helper (`ValidateAll` / `ParseAccumulating`)**: Accumulates all validation errors across object graphs and returns a full error list. This helper is intended for host-layer UX and API needs and never changes the core execution model.

**Proposed host artifacts (illustrative):**

```csharp
public sealed record ParseError(
    string Path,     // JSONPath-style: "customer.email", "items[2].price"
    string Code,     // e.g. "InvalidEmail", "OutOfRange", "MissingRequired"
    string? Message,
    object? Meta
);

public sealed record ParseResult<T>(
    T? Value,
    IReadOnlyList<ParseError> Errors
)
{
    public bool IsSuccess => Errors.Count == 0;
}
```

**Proposed host parsers/helpers:**

- `ParseX(dto)` / `ParseAccumulatingX(dto)` for each exported type - accumulates all errors
- `ParseXDraft(dto)` for draft mode - validates only present fields
- `ValidateAll()` - host helper for accumulating all check failures

**Standard error codes:** `MissingRequired`, `InvalidFormat`, `OutOfRange`, `InvalidEmail`, `UnknownUnionTag`, `EmptyList`

This enables better UX (all errors at once), stable API contracts (consistent error paths/codes), and operational efficiency (complete error reports for imports/config) without compromising domain correctness.

---

## Design Principles

### 1. Pure, Deterministic Domain Logic

All Trulic functions are deterministic. `pure` functions are the default; `contextual` functions access declared capabilities while remaining deterministic.

- No I/O
- No global state
- No ambient context
- All dependencies are explicit inputs

This makes domain logic predictable, testable, and refactor‑safe.

---

### 2. Valid Domain States Only

Domain data is modeled using **constrained aliases**, **shapes**, and **unions**.

- Values are validated at construction
- If a value exists in Trulic, it is valid by domain rules
- Illegal combinations of data are not representable

Examples of prevented bugs:

- `Email` values without an `@`
- Orders without line items
- State transitions that skip required steps

---

### 3. Explicit Absence and Failure

Trulic does not allow `null`.

- Optional data is modeled with `Option<T>`
- Business failures are modeled with `Result<T, E>`

This makes all _domain‑level_ failure paths visible in the type system and forces callers to handle them explicitly.

#### The Rejection Concept

Trulic uses a unified **rejection** model across the language to express domain-level failures:

- **Type Constraints**: Types can _reject_ invalid values during construction
  - Syntax: `type Email: String check value.contains("@") rejects InvalidEmail`
  - If validation fails, construction is rejected with the specified error

- **Function Returns**: Functions declare what errors they can _reject with_
  - Syntax: `pure Calculate(x: Money): Money rejects CalculationError`
  - Functions use `reject ErrorVariant` to return errors
  - The success path uses plain `return value` without wrapping

- **Scenario Assertions**: Scenarios verify that operations _reject_ as expected
  - Syntax: `rejects ErrorVariant` or `rejects with ErrorVariant { ... }`
  - Tests that the function rejected with the expected error type

This consistent use of "rejection" terminology creates a clear mental model: domain logic validates inputs and operations, **rejecting** those that don't meet requirements, rather than "failing" (which implies bugs) or "throwing exceptions" (which implies runtime errors).

---

### 4. Domain Errors vs Runtime Defects

Trulic makes a clear distinction between:

- **Domain errors**: expected business outcomes (e.g., `InsufficientFunds`, `InvalidStateTransition`)
- **Runtime defects**: programming mistakes (e.g., division by zero, index out of range)

Domain errors:

- Are part of the function contract
- Are modeled using `Result` or `Option`
- Must be handled explicitly

Runtime defects:

- Are not lifted automatically into domain results
- Indicate bugs in the implementation
- Should be prevented through modeling, reviews, and testing

This separation keeps domain logic honest and avoids hiding defects behind generic error handling.

---

### 5. Verifications as Executable Domain Specifications

Trulic verification blocks describe **observable business behavior**, not implementation details.

- Verifications serve as executable specifications
- They document what the domain allows and forbids
- They guard against accidental business‑rule regressions

Verifications focus on **meaningful domain outcomes**, not exhaustive execution paths or low‑level edge cases.

---

### 6. Always-Up-to-Date Documentation

Trulic can generate **product-owner-friendly documentation** directly from the same source that produces host-language artifacts.

- **Always Current**: Documentation is derived from the tooling semantic model (types, rules, functions, and verification blocks), so it stays in lockstep with the logic.
- **Verification-Driven Specs**: Verifications are emitted as readable specifications, alongside the domain rules they assert.
- **No Failing Docs**: If a verification fails during execution, the build fails—so published docs are inherently consistent with verified behavior.
- **Structured for Tooling**: Documentation is emitted as a canonical JSON artifact (intended for downstream tooling to render into Markdown/HTML or other formats).
- **Co-Located with Output**: The JSON documentation is emitted next to the host-language artifacts.

---

## How Trulic Fits into an Architecture

Trulic enforces a **Functional Core / Imperative Shell** architecture.

1. **Domain Core (Trulic)**
   - Business rules
   - Domain invariants
   - State transitions

2. **Application Shell (Host Code)**
   - I/O
   - Persistence
   - APIs
   - Validation of raw input
   - Error recovery and retries

The shell feeds validated data into the Trulic core and reacts to the explicit domain outcomes it produces.

---

## Example

```trulic
module Commerce.Orders

rationale {
  Order submission follows a strict state machine to ensure
  payment is collected before fulfillment. Draft orders can
  be submitted once all validation passes.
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

  example Standard {
    Id: "11111111-1111-1111-1111-111111111111"
    Email: "test@example.com"
    Status: Draft
  }
}

shape User {
  Id: Uuid
  Role: String

  example Standard {
    Id: "22222222-2222-2222-2222-222222222222"
    Role: "Customer"
  }
}

pure Submit(order: Order, by: User): Order rejects OrderError
  verify "Order Submission" {
    // Success case - implicit Ok() unwrapping
    (Order.Standard, User.Standard) == Order.Standard with { Status: Submitted }

    // Error case - using rejects operator
    (Order.Standard with { Status: Submitted }, User.Standard) rejects InvalidStateTransition
  }
{
  match order.Status {
    Draft => return order with { Status: Submitted }
    _     => reject InvalidStateTransition
  }
}
```

---

## Summary

Trulic’s goal is **domain correctness**, not universal runtime safety.

It prevents the most costly class of bugs — **invalid business logic** — while deliberately leaving low‑level execution concerns to the host language and surrounding tooling.

This keeps the language small, honest, and suitable for long‑lived domain cores.

---

## Part 1: Language Specification

A pure, contract-driven specification language designed for narrative readability and rigid logical guarantees. The name derives from **Truth + Logic**.

### 1. Core Principles

- **Deterministic Logic**: `pure` is the default; `contextual` can access declared capabilities while remaining deterministic.
- **Contract‑First**: Behavior is defined via explicit preconditions and data invariants (`check`). Validation is **fail-fast**; only the first failing invariant is reported.
- **Verified Builds (Specification Runner)**: Verifications are not unit tests that can be skipped. They are executed by a verification runner against the domain logic artifacts produced by tooling. If a verification fails during execution, the build fails.
- **Logic Completeness via Contract-Based Scenario Obligations**: Tooling enforces complete specification of public contracts through deterministic, contract-driven obligations.
  - **Contract Verification Obligations**: Every public function requires at least one happy-path verification (scaled by Trulic Cyclomatic Complexity) and one verification per declared rejection kind.
  - **Trulic Cyclomatic Complexity (TCC)**: Computed from the Trulic AST/IR, ignoring binding/guards. Determines the number of required happy-path verifications via: `requiredHappy = 1 + floor((TCC - 1) / 4)`.
  - **No Dead Contract Members**: Every declared rejection kind must be demonstrated by at least one verification. No `unreachable` loopholes.
  - **Closed Rejection Set**: Functions cannot reject with kinds not declared in their contract.
  - **Build Enforcement**: Missing verification obligations or undeclared rejections cause the build to fail.
- **Safe Semantics (No Partial Operations)**: The standard library avoids partial operations. Arithmetic, indexing, and conversions are defined through checked or total operations that make failure explicit in the type system.
- **Null-Free Core**: `null` does not exist within the language. Missing data is exclusively modeled via `Option<T>`.
- **Explicit Capabilities**: System capabilities (time, causality, randomness) are explicitly declared per `contextual` function, not globally available.
- **Valid by Construction**: Domain types are valid by construction. If a value exists inside Trulic, it is guaranteed to be valid. Invalid data may only exist outside Trulic at the host boundary.
- **Implicit Input Binding**: The language model assumes an implicit input-binding phase at the host boundary. Host code may pass primitives (strings, numbers) that map to simple aliases or DTOs. Complex shapes must be explicitly constructed or mapped by the host. Inputs are parsed and validated before function execution.
- **Boundary Enforcement (Input Guards)**: Tooling is expected to validate every Trulic Alias or Shape parameter via deep recursive validation before core execution. Invalid inputs are rejected immediately with the standard validation error result.
- **Output Guards**: Type invariants are enforced at the return boundary of functions via deep recursive validation.

### 2. File Structure & Modules

- **Extension**: Source files use `.trulic`.
- **Module Definition**: Files declare a module namespace.
- **Visibility**: Types and functions are `public` by default; `private` restricts usage to the current module.
- **Module-Level Rationale**: High-level business context and documentation lives at the module level.

```trulic
module Finance.Banking

rationale {
  Banking operations follow strict regulatory requirements
  for transaction validation and audit trails. All money
  movements must be traceable and reversible within 30 days
  per federal guidelines.
}

import Finance.Common as Common {
  types: [Currency]
}
```

Practical import usage in this repository:

- Shared aliases module: `examples/Shared.trulic`
- Imported by core rules module: `examples/Core.trulic`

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

#### Handling Contextual Logic in Verifications

Verifications must be deterministic. For `contextual` functions, capabilities are passed as **named arguments** within the input tuple.

- **Implicit Injection:** If omitted, the test runner injects standard deterministic defaults (e.g., Epoch time for Moment)
- **Explicit Override:** Capabilities can be passed as named arguments to override defaults

```trulic
contextual Process(order: Order): ProcessedOrder
  rejects ProcessError
  using [Moment]

  verify "Time-dependent Processing" {
    // Implicit moment - uses default (Epoch time)
    (Order.Standard) is { ProcessedAt: "1970-01-01T00:00:00Z" }

    // Explicit moment override
    (Order.Standard, moment: "2025-01-01T00:00:00Z") is { ProcessedAt: "2025-01-01T00:00:00Z" }
  }
{
  // ...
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

**Triple-slash comments** are documentation comments that attach to the nearest AST node and are preserved in generated artifacts. Standard `//` comments remain private implementation details.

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

**Host Mapping (Illustrative):**

Triple-slash comments can be mapped to host-language documentation comments (for example, XML documentation in C#):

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

This enables **IDE documentation support** (for example, Visual Studio, VS Code) so developers can see domain specifications without leaving their editor.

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

**Rationale blocks** capture high-level business justifications separate from technical implementation. They are available at the module level.

**Syntax:**

```trulic
module Pricing.Discounts

rationale {
  Guest users have restricted discounts to prevent abuse
  of promotional codes without account verification.

  This policy was established after the Q3 2023 incident
  where automated bots exploited unlimited guest discounts.

  The 5% cap balances conversion optimization (allowing
  first-time buyers a small discount) with fraud prevention.
}

/// Calculates discount rate for guest users
pure CalculateDiscount(amount: Money, tier: Tier): Money
  verify {
    (Money(100.00, "USD"), Tier.Guest) == Money(5.00, "USD")
  }
{
  // ...
}
```

**Purpose:**

- **Context Preservation**: Captures the "why" behind business rules
- **Onboarding**: Helps new team members understand domain decisions
- **Audit Trail**: Documents business policy evolution
- **Product Owner Visibility**: Surfaces in generated documentation for non-technical stakeholders

**Host Mapping (Illustrative):**

Rationale blocks are **not** included in executable host artifacts but are preserved in:

1. **Documentation JSON**: Used for product-owner-friendly documentation
2. **Module-Level Documentation**: Added as module-level comments in host artifacts

#### 2.2.3 Verification Injection (Usage Examples)

**Verification Injection** automatically adds a **Verified Behavior** list to the `<remarks>` section of function documentation. This provides a concise reference to all verifications that demonstrate and validate the function's behavior.

**Purpose:**

- **Living Examples**: Verification references stay in sync with code because they're derived from passing tests
- **Discoverability**: Developers see which verifications validate each function without leaving their IDE
- **Context-Rich**: Includes descriptive verification names for business understanding
- **Verified Accuracy**: Only passing verifications appear in the list, ensuring documentation accuracy

**Mechanism:**

When verifications demonstrate a function's behavior, tooling can automatically:

1. Identifies which public functions are verified
2. Extracts the verification block names and assertions
3. Injects a "Verified Behavior" list in the function's `<remarks>` XML documentation
4. Maintains the list as verifications are added, modified, or removed

**Trulic Source:**

```trulic
/// Calculates the discount rate based on customer tier.
/// Guest users are capped at 5% to prevent promotional abuse.
pure CalculateTierDiscount(
  tier: CustomerTier,
  orderAmount: Decimal
): Decimal
  verify "Tier Discounts" {
    (CustomerTier.Guest, 100.0) == 5.0
    (CustomerTier.Standard, 100.0) == 10.0
    (CustomerTier.Premium("2023-01-01"), 100.0) == 15.0
  }
{
  match tier {
    Guest => return 5.0
    Standard => return 10.0
    Premium(_) => return 15.0
  }
}
```

**Illustrative Host Docs (C# Example):**

```csharp
/// <summary>
/// Calculates the discount rate based on customer tier.
/// Guest users are capped at 5% to prevent promotional abuse.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Verified Behavior:</strong>
/// <list type="bullet">
///   <item><description>Tier Discounts: Guest tier discount (5%)</description></item>
///   <item><description>Tier Discounts: Standard tier discount (10%)</description></item>
///   <item><description>Tier Discounts: Premium tier discount (15%)</description></item>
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
- A "Verified Behavior" list showing which test verifications validate this function
- The full context path: Feature → Rule → Scenario
- Confidence that the function is tested and the examples are accurate

**Combining with Manual Remarks:**

If the developer adds their own remarks in the `///` comments, the verification list is appended:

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
/// <strong>Verified Behavior:</strong>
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

Verification injection can be controlled per function:

- **Automatic** (default): All verifications for the function appear in the Verified Behavior list
- **Disabled**: Use a tooling directive or attribute to exclude verification injection for specific functions
- **Filtered**: Only verifications matching specific patterns can be injected using configuration

**Rationale Integration:**

When combined with module-level rationale blocks, the generated documentation provides complete context:

```trulic
module Pricing.Discounts

rationale {
  We prioritize long-term retention over one-time acquisition.
}

/// Calculates the final discount for a shopping cart.
pure Calculate(cart: Cart): Result<Money, Error>

  verify "VIP Discounts" {
    (Cart.Premium) is { Discount: 15.0 }
    (Cart.Standard) is { Discount: 10.0 }
  }
{
  // ...
}
```

Generates:

```csharp
/// <summary>
/// Calculates the final discount for a shopping cart.
/// </summary>
/// <remarks>
/// <para>Module Context: We prioritize long-term retention over one-time acquisition.</para>
/// <para>
/// <strong>Verified Behavior:</strong>
/// <list type="bullet">
///   <item><description>VIP Discounts: Premium cart discount (15%)</description></item>
///   <item><description>VIP Discounts: Standard cart discount (10%)</description></item>
/// </list>
/// </para>
/// </remarks>
public static Result<Money, Error> Calculate(Cart cart)
```

The rationale from the module is extracted and included as context in the remarks, alongside the verified behavior.

**Best Practices:**

1. **Verification Naming**: Use descriptive verification block names that clearly convey the behavior being verified
2. **Focused Verifications**: Create verifications that demonstrate distinct use cases of the function
3. **Clear Assertions**: Write clear input/output assertions that serve as documentation
4. **Balanced Coverage**: Include enough verifications to document behavior without overwhelming the reader
5. **Integration with Rationale**: Use rationale blocks at the module level to provide business context that complements the verification list

#### 2.2.4 Documentation Semantics

**Visibility Rules:**

- `///` comments are **always public** (visible in generated code and docs)
- `//` comments are **always private** (stripped from generated code)
- Rationale blocks are **public for documentation**, but not in executable host artifacts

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

### 3. Type System & Host Mapping (Illustrative)

Trulic employs a structural type system that can be mapped to idiomatic, safe host-language types.

### 3.1 Primitives

Example C# mapping:

| Trulic Type | Example C# Type        | Notes                                              |
| :---------- | :--------------------- | :------------------------------------------------- |
| `Integer`   | `long`                 | 64‑bit signed. Guarded arithmetic.                 |
| `Decimal`   | `decimal`              | 128‑bit financial precision.                       |
| `Byte`      | `byte`                 | 8‑bit unsigned.                                    |
| `Boolean`   | `bool`                 | `true` or `false`.                                 |
| `String`    | `string`               | UTF‑8 text. **Cannot be null.**                    |
| `Bytes`     | `ReadOnlyMemory<byte>` | Immutable binary data. Hex literals: `0xDEADBEEF`. |
| `Date`      | `DateOnly`             | No time component.                                 |
| `Time`      | `TimeOnly`             | Time of day only.                                  |
| `DateTime`  | `DateTimeOffset` (UTC) | Strict UTC point in time.                          |
| `ZonedDate` | `DateTimeOffset`       | Date+Time+Zone (for user scheduling).              |
| `Duration`  | `TimeSpan`             | Precise time span.                                 |
| `Uuid`      | `Guid`                 | Canonical RFC 4122.                                |
| `Seed`      | `TrulicSeed`           | Opaque 64-bit state for PRNG.                      |

### 3.2 Physical Units

Trulic provides type-safe physical units to prevent conversion errors. The backing implementation is a lightweight native subset inspired by `UnitsNet`, ensuring portability without external dependencies.

| Trulic Type | Example C# Type       | Example Literal      |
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
- **Host Mapping (Proposed)**: Map to a host-language value type that wraps the validated value.
  - **Host Boundary**: At the boundary between host code and Trulic, tooling can provide an implicit input-binding phase that validates primitives before the Trulic function executes.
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
- **Host Mapping (Proposed)**: Map to host-language sum types or tagged records with explicit pattern matching.

```trulic
union PaymentMethod {
  Cash
  Card(Info: CardInfo)
}
```

### 3.6 Shapes (Domain Records)

Shapes define invariants via `check` statements that establish domain constraints. Validation is deep, recursive, and fail-fast in the domain core.

- **Fail-Fast Validation**: Checks execute in order and stop at the first failure. Only one error is reported. This design choice reflects that domain types answer "is this valid?" rather than "what are all the things wrong with it?" Accumulating multiple failures is a UX concern for form validation, not a domain guarantee.
- **Naming**: Shape property names are PascalCase (C#-style properties).
- **Host Mapping (Proposed)**: Map to host-language record/struct types.
- **Validation**: Tooling is expected to provide deep recursive validation and optional accumulated validation helpers for host UX.
- **Valid by Construction**: Shapes represent canonical domain states. When multiple lifecycle states are needed, model them explicitly (distinct shapes or a state union field with `transitions`).

```trulic
// A canonical shape with strict invariants
shape Order {
  Id: Uuid
  Items: List<LineItem>
  
  check Items.length > 0 rejects EmptyOrder
}
```

#### 3.6.1 Declarative State Transitions (`transitions` block)

Trulic supports first-class state machines through the `transitions` block, which can be defined inline within `shape` definitions. This replaces imperative validation logic with structural definitions of valid state changes, enabling tooling-enforced correctness and automatic graph verification.

**The Problem:**

While Trulic supports Sum Types (Unions) to model states, developers traditionally had to implement state machines manually using imperative `match` statements inside `pure` functions. This approach has several issues:

1. **Buried Domain Rules**: The rules of the lifecycle (e.g., "An Order can only be Paid if it is currently Submitted") are hidden inside function implementations rather than being visible properties of the type definition.
2. **Fragility**: As complexity grows, it's easy to accidentally introduce "dead end" states or "orphan" states that are unreachable.
3. **Lack of Visibility**: There's no way to automatically visualize the entity's lifecycle for documentation.

**Solution: The `transitions` Block**

The `transitions on <StateField>` block uses a concise arrow syntax (`From => To`) to define valid state transition paths declaratively:

```trulic
union OrderStatus { Draft, Submitted, Paid, Shipped, Cancelled }

shape Order {
  // Data Fields
  Id: Uuid
  Status: OrderStatus
  Total: Money
  PaidAt: Option<DateTime>

  // The Lifecycle Definition
  transitions on Status {
    // Optional: Declare capabilities for contextual transitions
    using [Moment]

    // Transition: Submit order for processing
    Submit(user: User) {
      Draft => Submitted
        check user.IsActive rejects OrderError.Unauthorized
    }

    // Transition: Process payment (supports multiple source states)
    Pay(amount: Money) {
      [Draft, Submitted] => Paid
        check amount == Total rejects PaymentError.WrongAmount
        with { PaidAt: Some(Moment) }
    }

    // Transition: Ship the order
    Ship() {
      Paid => Shipped
    }

    // Transition: Cancel order (multiple source states)
    Cancel(reason: String) {
      [Draft, Submitted, Paid] => Cancelled
    }
  }
}
```

**Key Semantics:**

1. **Inline Definition**: The block is defined inside the `shape`, creating high cohesion between data and its lifecycle.
2. **Explicit State Field**: `transitions on Status { ... }` explicitly names the state-machine field, removing ambiguity when shapes contain multiple Union fields.
3. **Arrow Syntax**: `Draft => Submitted` is declarative. It replaces manual checks like `if (status != Draft) return Error`.
4. **Multiple Source States**: Use array syntax `[Draft, Submitted] => Paid` to allow transitions from multiple states to a single target state.
5. **Unified Capabilities**: The `using [...]` clause allows transitions to access capabilities (like `Moment` or `CauseId`) without polluting the function signature with infrastructure arguments, keeping the domain API clean.
6. **Immutable Updates**: The `with { ... }` clause specifies additional field updates that occur during the transition.
7. **Validation**: Use `check ... rejects` clauses to add business rule validation to transitions.

**Tooling Behavior (Proposed):**

- **Graph Verification**: Tooling analyzes the transition graph to detect:
  - **Unreachable States**: Variants in the Union that are never entered.
  - **Dead Ends**: Non-terminal states with no outgoing transitions.
- **Deterministic Binding**: Tooling binds every transition arrow to the explicitly declared field after verifying that the source/target variants belong to that field's Union type.
- **Documentation**: Tooling emits **Mermaid.js** state diagrams alongside the generated documentation, ensuring the "visual truth" always matches the logic.
- **Host Mapping (Proposed)**:
  - Host integrations can expose transition helpers (e.g., `Order.Submit(order, user)`).
  - Guards check the current state before applying transitions.
  - Capability inputs are supplied by the host when required.

**Host Usage (Illustrative):**

The host API can abstract state checking, allowing the host to focus on orchestration:

```csharp
// Host Application
public Result<Order, Error> ProcessPayment(Order currentOrder, Money amount)
{
    // Example host helper on the type
    // Note: 'Moment' is supplied by the host if required
    var result = Order.Pay(currentOrder, amount);

    return result switch
    {
        { IsSuccess: true } => Save(result.Value),
        { Error: InvalidState } => /* Logic prevented invalid transition */,
        { Error: PaymentError } => /* Business rule failed */
    };
}
```

**Benefits:**

1. **Declarative Clarity**: State machine rules are visible at a glance within the shape definition.
2. **Tooling Enforcement**: Invalid transitions are caught at compile time rather than at runtime.
3. **Automatic Documentation**: State diagrams are generated automatically and stay synchronized with code.
4. **Reduced Boilerplate**: No need to write repetitive state validation logic in every transition function.
5. **Graph Analysis**: Tooling can detect unreachable states, dead ends, and other state machine issues.

For a complete example, see `examples/Core.trulic`.

#### 3.6.2 Syntax Separators: Definitions vs Expressions

Trulic enforces a strict syntactic distinction between **definitions** (structure declarations) and **expressions** (evaluation contexts):

**Definitions use newlines/whitespace as separators:**

- Shape field declarations
- Union variant declarations
- Example blocks
- Error variant declarations

**Expressions and patterns use commas as separators:**

- Object constructors in code (e.g., `Order { Id: x, Status: Draft, }`)
- `with` expressions (e.g., `order with { Status: Paid, Items: [], }`)
- Pattern matching in `verify` blocks (e.g., `is { Total: 100.0, Status: Draft, }`)

**Rationale:**

1. **Host Alignment (C# example)**: This mirrors C# where class definitions use newlines (`class X { int A; int B; }`) while object initializers use commas (`new X { A=1, B=2, }`).

2. **Parser Safety**: Mandating commas in expressions prevents ambiguity in multi-line arithmetic expressions inside constructors.

3. **Visual Clarity**: The syntax distinction makes it immediately clear whether you're looking at a static definition or runtime evaluation.

**Trailing Commas:**

Trailing commas are **permitted** (but not required) after the final element in any multi-line expression or pattern block. This supports clean diffs and refactoring:

```trulic
// Definitions: No commas
shape Order {
  Id: Uuid
  Items: List<LineItem>
  Status: OrderStatus
}

// Expressions: Commas required, trailing comma allowed
let order = Order {
  Id: someId,
  Items: cart,
  Status: OrderStatus.Draft,  // trailing comma OK
}

// Pattern matching: Commas required
(order) is {
  Status: OrderStatus.Draft,
  Items.length: 1,  // trailing comma OK
}

// With expressions: Commas required
return order with {
  Status: OrderStatus.Paid,
  PaidAt: Some(Moment),  // trailing comma OK
}
```

### 3.7 Traits (Polymorphic Contracts)

A `trait` defines a read-only data contract — a subset of fields that a shape must possess. Traits enable safe polymorphism: write one function that works on any shape implementing the contract, without code duplication or structural guessing.

Shapes must **explicitly** declare conformance using the `:` syntax. This rejects implicit structural typing ("Duck Typing") to ensure refactoring safety, semantic intent, and predictable host code generation.

#### 3.7.1 Defining a Trait

A trait is a pure data contract with no implementation logic.

```trulic
/// Represents any entity that has a monetary value and a country.
trait Taxable {
    Total: Money
    Country: CountryCode
}
```

- Traits follow the same field declaration syntax as shapes (newline-separated, PascalCase names).
- Traits cannot contain `check` blocks, `transitions`, `example` blocks, or logic of any kind.

#### 3.7.2 Explicit Implementation

Shapes declare conformance in their definition header:

```trulic
shape Invoice : Taxable {
    Id: Uuid
    Total: Money         // Satisfies Taxable.Total
    Country: CountryCode // Satisfies Taxable.Country
    DueAt: DateTime
}
```

A shape implementing a trait must contain every field the trait requires, with matching names and types. Failure to satisfy the contract is a compile-time error at the shape definition site.

A shape can implement multiple traits:

```trulic
shape Invoice : Taxable, Auditable {
    // Must satisfy both Taxable and Auditable contracts
}
```

#### 3.7.3 Field Aliasing (`implement` block)

When a shape's domain-specific field names differ from the trait contract, an `implement` block provides explicit mapping:

```trulic
shape Order : Taxable {
    Id: Uuid
    OrderTotal: Money
    ShipTo: Address

    implement Taxable {
        Total = OrderTotal
        Country = ShipTo.Country
    }
}
```

Aliasing supports dot-path expressions for nested access. Without an `implement` block, field matching is by name and type.

#### 3.7.4 Usage in Functions

Traits can be used as parameter types. Because the concrete type is unknown at compile time, trait parameters are **read-only views** — the `with` update operator cannot be used on them.

```trulic
pure CalculateTax(item: Taxable): Money {
    match item.Country {
        "SE" => return item.Total * 0.25
        _    => return item.Total * 0.10
    }
}
```

#### 3.7.5 Host Mapping (Proposed)

Traits map 1:1 to host-language interfaces. Explicit declaration guarantees the interface is always generated, even if no Trulic function uses it — enabling host code to depend on it.

**Generated C# (Illustrative):**

```csharp
public interface ITaxable {
    Money Total { get; }
    CountryCode Country { get; }
}

public sealed record Invoice : ITaxable {
    public Money Total { get; init; }
    public CountryCode Country { get; init; }
    // ...
}
```

#### 3.7.6 Limitations

- **No `with` updates**: Traits are read-only views. Functions accepting traits are calculators or validators, not mutators.
- **No `check` blocks**: Validity is guaranteed by the implementing shape, not the trait.
- **Serialization**: The host cannot deserialize directly into a trait type — the concrete type must be resolved by the host before passing data to Trulic.

### 3.8 Generic Types

Trulic supports generic types through two mechanisms: **standard library containers** (`List<T>`, `Option<T>`, `Result<T, E>`, `Map<K, V>`) and **user-defined generic envelopes** (generic `shape` and `union` definitions). Both are instantiated with concrete domain types, preserving narrative readability.

#### 3.8.1 Design Philosophy: Data Envelopes, Not Generic Logic

**Generic data structures are allowed. Generic functions are forbidden.**

This constraint enforces a clear separation between structure and logic:

- **Standard Library**: Provides generic containers as **language intrinsics** (`List<T>`, `Option<T>`, `Result<T, E>`, `Map<K, V>`)
- **User-Defined Envelopes**: Users can define generic `shape` and `union` types for reusable structural patterns (`Page<T>`, `Range<T>`, `AsyncState<T>`)
- **Functions**: Must always operate on **concrete types**. Generic functions are forbidden.

**Why allow generic data but forbid generic logic?**

1. **Prevents "Generic Hell"**: Domain logic stays concrete and readable. A signature like `pure Search(): Page<Product>` is clear, while `pure Process<T>(item: T): T` obscures business intent.

2. **Maintains Verification Determinism**: Functions operate on concrete types, so verification remains deterministic and fast. No abstract constraint solving is required.

3. **Eliminates Structural Duplication**: Without generic envelopes, every paginated, ranged, or wrapped type requires a separate shape definition—violating DRY at the type level.

4. **Envelopes Are Just Containers**: Like `List<T>` or `Option<T>`, user-defined envelopes are structural templates. They carry no side effects and don't modify the execution model.

#### 3.8.2 Generic Instantiation Syntax

**Syntax**: `<BaseType><TypeArg>` or `<BaseType><TypeArg1, TypeArg2>`

```trulic
// ✅ Valid: Instantiating standard library generics with domain types
type OrderList: List<Order>
type MaybeEmail: Option<Email>
type ValidationResult: Result<Order, OrderError>
type ProductCatalog: Map<Sku, Product>

// ✅ Valid: Using generic types directly in shapes
shape Customer {
  Id: Uuid
  Orders: List<Order>
  PrimaryEmail: Option<Email>
  Preferences: Map<String, String>
}

// ✅ Valid: Generic types in function signatures
pure ProcessOrders(orders: List<Order>): Result<Receipt, OrderError>

// ✅ Valid: Concrete usage of user-defined generic envelopes
pure GetOrders(userId: Uuid): Page<Order>

// ❌ Invalid: Generic functions (forbidden)
// pure Process<T>(item: T): T  // Compile error: Generic functions not allowed
```

#### 3.8.3 Standard Library Generic Types (Language Intrinsics)

The following generic types are provided as **language intrinsics**:

| Generic Type   | Purpose                                | Variants/Methods                         |
| :------------- | :------------------------------------- | :--------------------------------------- |
| `Option<T>`    | Represents optional values (no `null`) | `Some(T)`, `None`                        |
| `Result<T, E>` | Represents operations that may fail    | `Ok(T)`, `Error(E)`                      |
| `List<T>`      | Immutable sequence of values           | `.map()`, `.filter()`, `.fold()`, etc.   |
| `Map<K, V>`    | Immutable key-value dictionary         | `.get()`, `.contains()`, `.keys()`, etc. |

**Type Parameter Constraints:**

- Generic type arguments must be concrete Trulic types (aliases, shapes, unions, or primitives)
- Type aliases cannot introduce type parameters (e.g., `type MyList<T>: List<T>` is forbidden)—use generic `shape` or `union` instead. Concrete nested generics like `List<Option<Email>>` are valid.
- Type arguments must satisfy any constraints imposed by the generic type (e.g., `Map` keys must be comparable)

#### 3.8.4 Examples of Generic Usage

**Type Aliases:**

```trulic
// Creating semantic aliases for commonly-used generic types
type EmailList: List<Email>
type OrderResult: Result<Order, OrderError>
type StockLevels: Map<Sku, Integer>
```

**In Shapes:**

```trulic
shape ShoppingCart {
  Id: Uuid
  Items: List<LineItem>              // Generic field
  Coupon: Option<CouponCode>         // Optional field (no null)
  Metadata: Map<String, String>      // Key-value store
}
```

**In Functions:**

```trulic
/// Validates a list of orders and returns successful validations.
/// Failed validations are logged but don't stop processing.
pure ValidateOrders(
  orders: List<Order>
): List<Result<Order, OrderError>> {
  return orders.map(order => ValidateOrder(order))
}

/// Finds a product by SKU in the catalog.
/// Returns None if product doesn't exist.
pure FindProduct(
  catalog: Map<Sku, Product>,
  sku: Sku
): Option<Product> {
  return catalog.get(sku)
}
```

**Nested Generics (Concrete):**

```trulic
// ✅ Valid: Concrete nested generics
shape OrderBatch {
  Orders: List<Order>
  Results: List<Result<Receipt, OrderError>>
  Metadata: Option<Map<String, String>>
}

// ✅ Valid: Using in verifications
verify "Order Validation" {
  ([Order.Draft, Order.Confirmed]) is { length: 2 }
}
```

#### 3.8.5 User-Defined Generic Envelopes

Users can define generic `shape` and `union` types to create reusable structural templates for common domain patterns.

**Syntax**: `shape Name<T> { ... }` or `union Name<T> { ... }`

```trulic
// Generic shape: reusable pagination envelope
shape Page<T> {
  Items: List<T>
  PageNumber: Integer
  PageSize: Integer
  TotalCount: Integer
}

// Generic shape: bounded range
shape Range<T> {
  Start: T
  End: T
}

// Generic union: async loading state
union AsyncState<T> {
  Idle
  Loading
  Loaded(Data: T)
  Failed(Reason: String)
}
```

**Concrete Consumption Only:** Functions must instantiate envelopes with concrete types. Generic functions remain forbidden.

```trulic
// ✅ Valid: Functions use concrete instantiations
pure SearchProducts(query: String): Page<Product>
pure GetPriceRange(category: Category): Range<Decimal>

// ✅ Valid: Type alias for a concrete instantiation
type OrderState: AsyncState<Order>

// ❌ Invalid: Generic function (forbidden)
// pure GetPage<T>(items: List<T>): Page<T>
```

**Instantiation Syntax:** Construct envelope values by specifying the concrete type argument.

```trulic
pure FirstPage(products: List<Product>): Page<Product> {
  return Page<Product> {
    Items: products,
    PageNumber: 1,
    PageSize: 50,
    TotalCount: products.length,
  }
}
```

#### 3.8.6 Working with Generic Types

**Option<T> (Null Safety):**

```trulic
// Pattern matching on Option
let maybeEmail: Option<Email> = Some("user@example.com")

match maybeEmail {
  Some(email) => // Use email here
  None => // Handle missing case
}

// Helper methods
let hasValue = maybeEmail.isSome()
let isEmpty = maybeEmail.isNone()
```

**Result<T, E> (Error Handling):**

```trulic
pure ProcessOrder(order: Order): Receipt
  rejects OrderError
{
  // Function returns receipt or rejects OrderError
  if order.Items.length == 0 {
    reject OrderError.EmptyOrder
  }
  return generateReceipt(order)
}

// Implicit unwrapping in verifications
verify "Process Order" {
  (Order.Valid) == Receipt.Standard  // Implicitly unwraps success
  (Order.Empty) rejects OrderError.EmptyOrder  // Matches rejection
}
```

**List<T> (Collections):**

```trulic
// Functional operations
let orders: List<Order> = [Order.Draft, Order.Confirmed]
let emails = orders.map(o => o.CustomerEmail)
let draftOrders = orders.filter(o => o.Status == OrderStatus.Draft)
let totalItems = orders.map(o => o.Items.length).sum()

// Accessing elements
let first = orders.first()  // Returns Option<Order>
let second = orders[1]      // Direct access (checked)
```

**Map<K, V> (Dictionaries):**

```trulic
// Creating and using maps
let inventory: Map<Sku, Integer> = {
  "WIDGET-001": 100,
  "GADGET-999": 50
}

let widgetStock = inventory.get("WIDGET-001")  // Returns Option<Integer>
let hasGadget = inventory.contains("GADGET-999")  // Returns Boolean
let allSkus = inventory.keys()  // Returns List<Sku>
```

#### 3.8.7 Migration from Non-Generic Code

If you have existing code that doesn't use generics explicitly:

```trulic
// Before: Implicit typing
shape Order {
  Items: LineItem[]  // Array syntax (if supported)
}

// After: Explicit generic typing (preferred)
shape Order {
  Items: List<LineItem>  // Clear generic instantiation
}
```

#### 3.8.8 Intrinsic Function Support

Tooling provides intrinsic functions for working with generic types. These are not user-definable and are provided by the runtime:

```trulic
// Option intrinsics
Option.some(value)     // Wraps value in Some
Option.none()          // Creates None

// Result intrinsics
Result.ok(value)       // Wraps value in Ok
Result.error(err)      // Wraps error in Error

// List intrinsics
List.empty()           // Creates empty list
List.of(items)         // Creates list from items
List.range(start, end) // Creates range

// Map intrinsics
Map.empty()            // Creates empty map
Map.fromList(pairs)    // Creates map from key-value pairs
```

### 3.9 Optionality (The "Air Lock")

Trulic enforces a **Null-Free Fortress**. `null` is illegal in Trulic logic.

- **Type**: `Option<T>`
- **Variants**: `Some(T)`, `None`.
- **Host Mapping (Illustrative)**: Mapped to a C# `readonly struct Option<T>` that enforces explicit unwrapping.

**Note**: See section 3.8 for comprehensive details on `Option<T>` as part of the generic type system.

### 3.10 System Failures (Explicit and Checked)

Operations that may fail (e.g., arithmetic overflow, division by zero, out-of-range access) are exposed through explicit, checked APIs. These failures must be modeled using `Result` or `Option`, making all failure paths visible in the type system.

**Note**: See section 3.8 for comprehensive details on `Result<T, E>` as part of the generic type system.

### 3.11 Collection Operations (Multi-Paradigm)

Trulic supports both **LINQ-style** (Fluent C#) and **Functional-style** naming for collection operations. These are pure, functional operations that return new collections.

- **Proposed Backing Types**: `TrulicList<T>` and `TrulicMap<K,V>` (wrappers around `System.Collections.Immutable`).
- **Equality**: Structural (Value) Equality is enforced.

**Note**: See section 3.8 for comprehensive details on `List<T>` and `Map<K, V>` as part of the generic type system.

| Operation      | LINQ Name              | Functional Name                     |
| :------------- | :--------------------- | :---------------------------------- |
| Transformation | `.Select(x => ...)`    | `.map(x => ...)`                    |
| Filtering      | `.Where(x => ...)`     | `.filter(x => ...)`                 |
| Reduction      | `.Aggregate(seed, fn)` | `.fold(seed, fn)` / `.reduce(fn)`   |
| Existence      | `.Any(x => ...)`       | `.exists(x => ...)` / `.some(...)`  |
| Universality   | `.All(x => ...)`       | `.forall(x => ...)` / `.every(...)` |
| Sorting        | `.OrderBy(x => ...)`   | `.sort(x => ...)`                   |
| First Item     | `.FirstOrNone()`       | `.head()`                           |

### 3.12 Iteration (Bounded)

Trulic supports bounded iteration over collections using a `foreach` loop to align with C# familiarity. Unbounded `while` loops are intentionally disallowed to preserve predictability and ensure all iteration is tied to a known collection size.

```trulic
foreach item in items {
  // collection-scoped logic
}
```

### 3.13 Projections (Verified Read Models)

Projections are deterministic transformations that reduce event streams into read models. This extends Trulic's correctness guarantees from write-side transitions to read-side aggregation.

#### Problem

While Trulic enforces correctness on the write side through transitions and validation, read-side logic (dashboards, reports) traditionally lives in the host language, creating:

- **Logic Drift**: Domain concepts exist in both Trulic and SQL/C#
- **Unverified Aggregation**: Event handling is error-prone without type safety
- **Governance Leakage**: Tags like `@PII` don't propagate to read models

#### Solution: Pure Left Folds

A projection is a **pure function** `(State, Event) -> State` that:

1. Starts from an `init` state
2. Handles each event with `when` clauses
3. Returns updated state immutably

```trulic
shape UserDashboard {
  UserId: Uuid
  TotalSpend: Money
  LastActive: Option<DateTime>
}

projection UserDashboard handles OrderEvent {
  // Identity (Initial State)
  init {
    UserId: Uuid.Empty,
    TotalSpend: 0.USD,
    LastActive: None,
  }

  // Pure Event Handlers
  when OrderPlaced(evt) {
    return state with {
      TotalSpend: state.TotalSpend + evt.Total,
      LastActive: Some(evt.Timestamp),
    }
  }

  when OrderRefunded(evt) {
    return state with {
      TotalSpend: state.TotalSpend - evt.Amount,
    }
  }
}
```

#### Semantics

**Completeness**: If the event union has unhandled variants, tooling can emit a warning to ensure no events are silently ignored.

**Total Purity**: Projections are strictly `(State, Event) -> State`. They cannot access databases, external services, or side effects, guaranteeing determinism and replayability.

**Implicit State Parameter**: Within each `when` handler, the current projection state is available via the implicit `state` parameter.

**Tag Propagation**: Governance tags (`@PII`, `@Secret`) automatically propagate from events to projection state through taint accumulation, preventing accidental data exposure.

**Host Mapping (Proposed)**: Tooling can emit reducer functions suitable for event sourcing frameworks, maintaining idiomatic host-language patterns.

#### Benefits

This completes the CQRS loop within Trulic:

| Side                    | Responsibility               |
| ----------------------- | ---------------------------- |
| **Transitions (Write)** | Produce events (Validation)  |
| **Projections (Read)**  | Consume events (Aggregation) |

Benefits:

- Logic reuse across write and read sides
- Zero-database testing of read models
- Governance continuity across data lifecycle

For a complete example, see `examples/EventsAndProjections.trulic`.

### 4. Functions & Execution Model

Trulic functions are pure or contextual, transparent, and translated by tooling.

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

**Host Mapping (Illustrative)**: Pure functions can be emitted as static methods with only user-declared parameters (no context or capability parameters).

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

**Host Mapping (Illustrative)**: Contextual functions can be emitted as static methods with capability parameters last as optional parameters. If not provided, the host runtime can supply them.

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

### 4.3 The "No Trap" Transformation & Operator Lifting

To maintain ergonomics while ensuring safety, tooling can perform **Operator Lifting**. This allows developers to write straightforward math expressions even when operands are wrapped in `Result<T>`.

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

To preserve host ergonomics without overload explosion, tooling can introduce an implicit input-binding phase at the host boundary before function execution.

- **Mechanism**: Tooling can generate a wrapper that:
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

### 4.7 Decision Tables (Combinatorial Logic)

Decision tables provide a declarative syntax for combinatorial business rules where multiple inputs determine an output value. They replace nested if/else chains with a grid-like structure that is easier to verify and maintain.

#### 4.7.1 Motivation

Implementing combinatorial rules (pricing grids, insurance tiers, shipping rates) using nested conditionals leads to:

- **Readability Issues**: Nested logic scatters return values across the screen, making it difficult to verify correctness
- **Correctness Gaps**: Detecting unreachable branches (shadowing) or missing cases (gaps) in complex nested logic is mathematically difficult
- **Verification Inflation**: Standard branching artificially inflates Trulic Cyclomatic Complexity (TCC), requiring excessive verifications for what is conceptually a single "lookup" operation

#### 4.7.2 Syntax

The `table` keyword takes a tuple of inputs and matches them against rows of predicates. Each row specifies patterns for inputs and maps to a result value:

```trulic
type ZipCode: String
  check value.length == 5 rejects InvalidZipCode("ZipCode must be 5 characters")

pure CalculateShipping(zip: ZipCode, weight: Weight): Money {
  return table (zip, weight) {
    // ZipCode (String)    Weight (Unit)    => Cost
    ("90210",              _)               => 50.00   // Beverly Hills surcharge
    ("10001",              > 10.kg)         => 25.00   // NYC Heavy
    ("10001",              _)               => 15.00   // NYC Light
    (_,                    > 50.kg)         => 100.00  // Heavy anywhere else
    (_,                    _)               => 10.00   // Standard flat rate
  }
}
```

Tables support:

- **Finite Domains**: Boolean and finite unions/enums (including aliases constrained to finite sets)
- **Bounded Open Domains**: Numeric/string/date aliases are allowed when predicates define explicit lower/upper bounds for the table domain
- **Aliases**: User-defined constrained types (e.g., ZipCode, Email)
- **Physical Units**: Weight, Distance, etc.
- **Wildcards**: `_` matches any value
- **Comparison Predicates**: `> value`, `>= value`, `< value`, `<= value`, `== value`
- **Literal Matches**: Exact value comparisons

#### 4.7.3 Semantics & Tooling Guarantees

Tooling enforces three critical properties:

1. **Exhaustiveness**:

- For finite or explicitly bounded table domains, all combinations must be covered by at least one row. A missing case is a compile-time error.
- For open domains that are not fully bounded compositionally, a wildcard catch-all row is required.

2. **Reachability (Dead Code Detection)**: Tooling detects shadowed rows—rules that can never be hit because a prior row matches a superset of inputs. This prevents the "First-Match Trap." Reachability is exact for finite/bounded domains and conservative for open domains.

3. **Determinism**: Tables evaluate top-down. The first matching row determines the result.

Example of shadowing (compile error):

```trulic
// ❌ Compile error: Row 2 is unreachable (shadowed by Row 1)
table (zip, weight) {
  (_,      _)         => 10.00   // Matches everything
  ("10001", > 10.kg)  => 25.00   // ❌ Never reachable
}
```

#### 4.7.4 Verification Obligations

To prevent under-testing of complex tables, Trulic introduces **TableComplexity**:

```
TableComplexity = Count(Distinct_Right_Hand_Side_Values)
```

The number of required happy-path verifications equals the number of distinct values the table can return.

**Reasoning**: If a table can return 5 different rates, the developer must provide at least 5 verifications to prove those specific rates are reachable and correct.

Example:

```trulic
pure CalculateShipping(zip: ZipCode, weight: Weight): Money
  verify "Shipping Rates" {
    // Must verify all 5 distinct outcomes (TableComplexity = 5)
    ("90210", 5.kg)   == 50.00   // Beverly Hills
    ("10001", 15.kg)  == 25.00   // NYC Heavy
    ("10001", 5.kg)   == 15.00   // NYC Light
    ("12345", 60.kg)  == 100.00  // Heavy elsewhere
    ("12345", 5.kg)   == 10.00   // Standard
  }
{
  return table (zip, weight) {
    ("90210", _)        => 50.00
    ("10001", > 10.kg)  => 25.00
    ("10001", _)        => 15.00
    (_,       > 50.kg)  => 100.00
    (_,       _)        => 10.00
  }
}
```

**Key Properties**:

- **TableComplexity** applies only to `table` expressions, not to standard `match` or `if/else`
- Duplicate right-hand-side values count as one (e.g., three rows returning `10.00` count as TableComplexity = 1 for that value)
- Tables do not contribute to standard TCC calculation (they are treated as single expressions for TCC purposes)

#### 4.7.5 Comparison to Pattern Matching

While `match` expressions work for single-variable decisions, tables offer advantages for multi-variable combinatorial logic:

| Feature                   | `match`         | `table`                                                                         |
| ------------------------- | --------------- | ------------------------------------------------------------------------------- |
| **Visual Structure**      | Linear list     | Grid-like rows                                                                  |
| **Multi-Variable Input**  | Requires guards | Native tuple support                                                            |
| **Exhaustiveness Check**  | Per variable    | Per combination for finite/bounded domains; catch-all required for open domains |
| **Reachability Analysis** | Limited         | Exact for finite/bounded domains; conservative for open domains                 |
| **Verification Metric**   | TCC-based       | TableComplexity-based                                                           |

When to use `table`:

- Multiple input variables determine the outcome
- Business rules form a natural grid or matrix
- Different combinations of inputs map to distinct values
- Domain experts need to verify rule completeness over finite/bounded domains (or via explicit catch-all)

When to use `match`:

- Single variable with multiple cases
- State machine transitions
- Union type discrimination
- Linear decision flow

### 4.8 Arithmetic Division (Safe & Decorated Strategies)

Trulic formalizes arithmetic division to eliminate "penny-shaving" bugs and enforce domain correctness. Division uses a **Multi-Mode Division Model** with three strategies:

1. **Exact Division**: Guarantees remainder-free operations (checked at runtime)
2. **Ratio Division**: High-precision unitless ratios when dividing same-unit types
3. **Decorated Division**: Explicit rounding strategies with scale or increment targets

#### 4.8.1 Single Division Rule

To ensure clarity and prevent ambiguous rounding scopes, Trulic enforces a strict syntactic rule:

> **A single statement or expression may contain at most one division operator (`/`).**

Complex formulas with multiple divisions must be split into named intermediate steps. This makes the domain meaning and rounding behavior explicit at each step.

```trulic
// ❌ Not allowed: Multiple divisions in one expression
let result = (a / b) * (c / d)

// ✅ Allowed: Named intermediate steps
let ratio1 = a / b
let ratio2 = c / d
let result = ratio1 * ratio2
```

#### 4.8.2 Division Matrix & Type Behavior

The following matrix defines behavior for numeric type combinations:

| Numerator   | Denominator | Standard `/` (Exact)                              | Standard `/` (Ratio)                | Decorated `rounded`                | Notes                                                                       |
| ----------- | ----------- | ------------------------------------------------- | ----------------------------------- | ---------------------------------- | --------------------------------------------------------------------------- |
| **Money**   | **Integer** | Returns `Money`<br>Rejects if rem ≠ 0             | N/A                                 | Returns `Money`<br>Rounds to cents | Use for splitting amounts                                                   |
| **Money**   | **Decimal** | Returns `Money`<br>Rejects if rem ≠ 0             | N/A                                 | Returns `Money`                    | Money value divided by decimal                                              |
| **Money**   | **Money**   | N/A                                               | Returns `Decimal`<br>High precision | Returns `Decimal`<br>Rounds ratio  | Units cancel, returns ratio                                                 |
| **Decimal** | **Integer** | Returns `Decimal`<br>Rejects if rem ≠ 0           | N/A                                 | Returns `Decimal`                  | Example: `10.5 / 2 = 5.25`                                                  |
| **Decimal** | **Decimal** | Returns `Decimal`<br>Rejects if rem ≠ 0           | N/A                                 | Returns `Decimal`                  | **GOTCHA**: `1.0 / 3.0` fails Exact Division                                |
| **Integer** | **Integer** | Returns `Decimal`<br>Rejects if not exact integer | N/A                                 | Returns `Integer` or `Decimal`     | **GOTCHA**: `5 / 2` returns `2.5` but rejects if result expected as Integer |

**Note on Integer/Integer:** Standard `/` operator on Integer/Integer returns `Decimal` to preserve fractional results. The operation rejects with `DivisionError` only if an exact integer result is expected but cannot be produced. For integer results, use Decorated Division (e.g., `rounded Floor to 0`).

#### 4.8.3 Exact Division

The standard `/` operator defaults to **Exact Division** for compatible operands. Runtime enforces remainder = 0.

**Behavior:**

- If the result is not exact, triggers **Domain Rejection** (`DivisionError`)
- Functions using this **must declare `rejects DivisionError`**
- Division by zero is a runtime defect (not a domain error), consistent with Trulic's philosophy

```trulic
// Money / Integer (Exact)
pure SplitBill(total: Money): Money
  rejects DivisionError {
  return total / 2  // Rejects if total is 10.01
}

// Integer / Integer returns Decimal
pure Average(a: Integer, b: Integer): Decimal
  rejects DivisionError {
  return (a + b) / 2  // Returns 3.0 for (2+4), 2.5 for (2+3)
}
```

#### 4.8.4 Ratio Division

When dividing same-unit types (e.g., `Money/Money`), the `/` operator produces a **high-precision unitless ratio**.

**Behavior:**

- Units cancel out
- Returns raw `Decimal` with maximum available precision
- No rounding is applied

```trulic
// Progress calculation (ratio)
let progress = paidAmount / totalAmount  // Returns 0.666... for 2/3
```

#### 4.8.5 Decorated Division (Explicit Rounding)

For operations where the result must fit into a specific grid, use **Decorated Division** with an explicit rounding strategy.

**Syntax:** `Left / Right rounded <Mode> <Target>`

The **Target** defines the rounding grid:

- **Scale:** `to <Integer>` — Rounds to N decimal places
- **Increment:** `by <Number>` — Rounds to the nearest multiple

```trulic
// Decimal division with rounding to 4 decimal places
let ratio = width / height rounded HalfUp to 4

// Integer division with ceiling (page count)
// 105 items / 10 per page = 11 pages
let pages = totalItems / itemsPerPage rounded Ceiling to 0

// Money allocation with rounding
let perPerson = totalBill / guestCount rounded HalfUp to 2

// Rounding to nearest increment (e.g., nearest nickel)
let roundedPrice = rawPrice / 1 rounded HalfUp by 0.05
```

#### 4.8.6 Rounding Modes

Trulic supports the following rounding modes for Decorated Division:

| Mode             | Behavior                                  | Use Case                         |
| ---------------- | ----------------------------------------- | -------------------------------- |
| **HalfUp**       | Nearest neighbor; ties away from zero     | Standard tax calculations        |
| **HalfEven**     | Nearest neighbor; ties to even (Banker's) | Financial statistics             |
| **AwayFromZero** | Rounds magnitude up                       | Symmetric markup                 |
| **TowardsZero**  | Rounds magnitude down (truncate)          | Symmetric truncation             |
| **Ceiling**      | Towards positive infinity                 | Mathematical bounds, page counts |
| **Floor**        | Towards negative infinity                 | Tax brackets                     |
| **Euclidean**    | Remainder always non-negative             | Mathematical modulo              |

#### 4.8.7 Edge Cases & Gotchas

**Decimal Exactness:**
`Decimal / Decimal` in Exact Division is strict. `1.0 / 3.0` will reject because the result is non-terminating. Developers must use Decorated Division with rounding.

```trulic
// ❌ Fails in Exact Division
let result = 1.0 / 3.0

// ✅ Use Decorated Division
let result = 1.0 / 3.0 rounded HalfUp to 4
```

**Integer Truncation:**
Unlike many languages, `5 / 2` does **not** equal `2`. It equals `2.5` (Decimal) or rejects (if assigned to Integer without rounding).

```trulic
// ❌ Fails: Cannot assign 2.5 to Integer without rounding
let result: Integer = 5 / 2

// ✅ Use Decorated Division to get Integer result
let result = 5 / 2 rounded Floor to 0  // = 2
```

**Scale vs. Precision:**
`to 2` refers to decimal places (scale), not significant figures. `0.001 / 1 rounded HalfUp to 2` becomes `0.00`.

**Negative Zero:**

- `(-0.001) / 1 rounded TowardsZero to 2` results in `0.00` (truncates toward zero)
- `(-0.001) / 1 rounded AwayFromZero to 2` results in `-0.01` (rounds away from zero)

### 5. With Expressions & Immutable Updates

Trulic embraces **immutability** as a core principle. All data structures (shapes, unions, aliases) are immutable by default. To update values, Trulic provides the **`with` expression**, which creates a modified copy of an existing value while preserving the original.

The `with` expression syntax has been designed to handle both **shallow field updates** and **deep nested updates** via dot-notation and indexers, eliminating verbose boilerplate for complex domain models.

### 5.1 Basic With Syntax (Shallow Updates)

The simplest form of `with` updates top-level fields of a shape or union:

```trulic
shape Order {
  Id: Uuid
  Status: OrderStatus
  Total: Money
}

pure UpdateStatus(order: Order, newStatus: OrderStatus): Order {
  return order with { Status: newStatus }
}
```

**Characteristics:**

- Creates a new `Order` instance with the updated `Status` field
- All other fields (`Id`, `Total`) are copied from the original
- The original `order` remains unchanged

**Illustrative Host Output (C# Example):**

```csharp
public static Order UpdateStatus(Order order, OrderStatus newStatus) {
    return order with { Status = newStatus };
}
```

### 5.2 Deep Path Updates (Dot-Notation)

For deeply nested structures, Trulic supports **deep path assignments** using standard dot-notation. This allows you to update nested fields without manually reconstructing the entire hierarchy.

**Problem: Verbose Shallow Updates**

Without deep paths, updating a nested field requires manually copying each level:

```trulic
// Goal: Update the Quantity of the first line item
return order with {
    Items: order.Items.set(
        0,
        order.Items[0] with { Quantity: 5 }
    )
}
```

This is verbose, error-prone, and obscures the intent.

**Solution: Deep Path Syntax**

With deep paths, you can directly specify the path to the nested field:

```trulic
// Clean deep update syntax
return order with {
    Items[0].Quantity: 5
}
```

**How It Works:**

Tooling **desugars** deep paths into nested `with` chains automatically. You write the intent clearly, and tooling generates the correct immutable update operations.

### 5.3 Deep Path Syntax Rules

Deep paths in `with` blocks support:

1. **Dot-notation for nested fields:** `Config.Settings.IsEnabled`
2. **Array/list indexers:** `Items[0]`, `History[2]`
3. **Combinations:** `Items[0].Product.Price`, `Config.Servers[1].Host`
4. **Multiple paths in one block:**
   ```trulic
   order with {
       Items[0].Quantity: 5,
       Header.Status: Processing,
       Header.Audit.UpdatedBy: "System"
   }
   ```

**Path Resolution:**

- Paths are evaluated **left-to-right**
- Each segment must be a valid field or valid index
- Tooling validates paths at compile-time
- Type safety is fully preserved

### 5.4 Tooling Transformations (Proposed)

Deep path updates are **tooling transformations**, not runtime behavior. Tooling can transform deep paths into idiomatic host-language nested updates.

**Trulic Input:**

```trulic
let updated = current with {
    Config.Settings.IsEnabled: true,
    Config.Settings.MaxRetries: 3
}
```

**Illustrative Host Output (C# Example):**

```csharp
var updated = current with {
    Config = current.Config with {
        Settings = current.Config.Settings with {
            IsEnabled = true,
            MaxRetries = 3
        }
    }
};
```

**Key Points:**

- The transformation is deterministic and predictable
- No runtime overhead - same performance as manual nested updates
- Type safety is enforced at compile-time
- Each intermediate level maintains immutability

### 5.5 Array/List Indexers in Deep Paths

Deep paths support array indexing for collections:

```trulic
shape OrderHeader {
  OrderId: Uuid
  Status: OrderStatus
}

shape Order {
  Header: OrderHeader
  Items: List<LineItem>
}

// Update the quantity of a specific item
pure UpdateItemQuantity(
  order: Order,
  itemIndex: Integer,
  newQuantity: Quantity
): Order {
  return order with {
      Items[itemIndex].Quantity: newQuantity
  }
}
```

**Illustrative Host Output (C# Example):**

```csharp
public static Order UpdateItemQuantity(
    Order order,
    int itemIndex,
    Quantity newQuantity)
{
    return order with {
        Items = order.Items.SetItem(
            itemIndex,
            order.Items[itemIndex] with {
                Quantity = newQuantity
            }
        )
    };
}
```

**Index Validation:**

- Indexers are bounds-checked at runtime
- Out-of-bounds access results in a domain error (not a crash)
- Use with preconditions or guards to ensure valid indices

### 5.6 Multiple Deep Updates in One Block

You can update multiple nested paths in a single `with` block:

```trulic
shape AuditInfo {
  UpdatedBy: String
  UpdatedAt: DateTime
}

shape Header {
  Status: OrderStatus
  Audit: AuditInfo
}

shape Order {
  Header: Header
  Items: List<LineItem>
}

contextual ProcessOrder(order: Order): Order
  using [Moment]
{
  return order with {
      // Update nested header status
      Header.Status: OrderStatus.Processing,

      // Update nested audit info
      Header.Audit.UpdatedBy: "System",
      Header.Audit.UpdatedAt: Moment,

      // Update first item quantity
      Items[0].Quantity: 1
  }
}
```

**Optimization:**

Tooling can **optimize common paths** to avoid redundant copying:

**Before Optimization (Naive):**

```csharp
// Would create intermediate copies wastefully
order with { Header = order.Header with { Status = Processing } }
     with { Header = order.Header with { Audit = ... } }
```

**After Optimization:**

```csharp
// Tooling merges common path prefixes
order with {
    Header = order.Header with {
        Status = Processing,
        Audit = order.Header.Audit with {
            UpdatedBy = "System",
            UpdatedAt = moment
        }
    },
    Items = order.Items.SetItem(0, order.Items[0] with { Quantity = 1 })
}
```

### 5.7 Benefits of Deep Path Updates

**1. Readability:**
Deep paths eliminate structural noise and focus entirely on **what changed**, not how to reconstruct the object graph.

**2. Safety:**
Eliminates manual reconstruction errors (copying wrong variables, forgetting fields).

**3. Maintainability:**
When domain models evolve, deep path updates require fewer code changes.

**4. Philosophical Fit:**

- Maintains **total immutability**
- Preserves **declarative syntax**
- No imperative "draft" or mutation blocks

**5. Domain Modeling Freedom:**
Developers can model domain hierarchies naturally without fear of update complexity. Deep domain models remain practical.

### 5.8 Comparison: Before vs After

**Before (Shallow Updates Only):**

```trulic
// Verbose and error-prone
pure UpdateOrderDetails(order: Order): Order {
  return order with {
      Items: order.Items.set(
          0,
          order.Items[0] with {
              Quantity: order.Items[0].Quantity + 1,
              Product: order.Items[0].Product with {
                  Price: 15.99
              }
          }
      ),
      Header: order.Header with {
          Audit: order.Header.Audit with {
              UpdatedBy: "Admin"
          }
      }
  }
}
```

**After (Deep Path Updates):**

```trulic
// Clean and intent-focused
pure UpdateOrderDetails(order: Order): Order {
  return order with {
      Items[0].Quantity: order.Items[0].Quantity + 1,
      Items[0].Product.Price: 15.99,
      Header.Audit.UpdatedBy: "Admin"
  }
}
```

### 5.9 Limitations and Edge Cases

**Paths Must Be Concrete:**
Deep paths must be resolvable at compile-time. Dynamic property access is not supported:

```trulic
// ❌ Not allowed - dynamic path
let fieldName = "Status"
order with { Header[fieldName]: newValue }

// ✅ Allowed - concrete path
order with { Header.Status: newValue }
```

**Indexers Must Be Expressions:**
You can use variables or expressions for indexers:

```trulic
// ✅ Allowed - variable index
let index = 0
order with { Items[index].Quantity: 5 }

// ✅ Allowed - expression index
order with { Items[index + 1].Quantity: 5 }
```

**Optional Fields:**
When updating through optional fields, you must handle `None` cases:

```trulic
shape Order {
  Discount: Option<DiscountInfo>
}

// ❌ Tooling error if Discount could be None
order with { Discount.Amount: 10.0 }

// ✅ Correct - handle Option explicitly
match order.Discount {
  Some(discount) => order with { Discount: Some(discount with { Amount: 10.0 }) }
  None => order  // or reject, or create new discount
}
```

**Union Variants:**
Deep paths work with union payload fields:

```trulic
union OrderStatus {
  Draft
  Confirmed(At: DateTime, By: UserId)
}

// ✅ Allowed when Status is Confirmed variant
match order.Status {
  Confirmed(_, _) => order with { Status.By: newUserId }
  _ => order
}
```

### 5.10 When to Use Deep Paths

**Use deep paths when:**

- ✅ Updating nested fields in complex domain models
- ✅ Expressing intent clearly ("change this specific value")
- ✅ Reducing boilerplate for deep hierarchies
- ✅ Multiple related changes in one operation

**Avoid deep paths when:**

- ❌ The logic is complex and requires intermediate validation
- ❌ Multiple fields need computed values based on other fields
- ❌ The transformation is better expressed as a dedicated function

In such cases, prefer explicit helper functions with clear names that encapsulate the business logic.

### 6. Verification & Attached Verification Blocks

Trulic uses **Attached Verification Blocks** bound to functions either inline on the signature or immediately after the function body. This enforces "Verification by Definition" - the specification travels with the logic.

**Key Rule**: Verification blocks are executed by a verification runner that translates them into host-language tests (for example, xUnit in C#). If a verification fails during execution, the build fails.

### 6.1 The `verify` Block

The `verify` block is attached to functions and proves the function fulfills its contract (both success and failure cases).

- **Default Behavior**: Implicitly asserts `Ok(Value)` and unwraps the value
- **`rejects` Operator**: Implicitly asserts `Error(E)` and unwraps the error
- **Optional Description**: Provide a descriptive name for the verification block

```trulic
pure Transfer(
  amount: Money,
  from: AccountId,
  to: AccountId
): Accounts rejects TransferError

  verify "Account Transfers" {
    // Success assertion - implicit Ok() unwrapping
    (100.00, "A", "B") == Accounts { Ledger: { "A": 900.00, "B": 600.00 } }

    // Error assertion - using rejects operator
    (-50.00, "A", "B") rejects TransferError.NegativeAmount
  }
{
  // ...
}
```

### 6.2 Implicit Unwrapping

Success cases implicitly unwrap `Ok(Value)`, eliminating strict `Result` handling in tests:

```trulic
// Before (verbose): (input) is Ok(5)
// After (concise): (input) == 5
```

### 6.3 Pattern Matching in Verifications

For complex return types (shapes, unions), you can use pattern matching:

```trulic
pure ProcessOrder(order: Order): Receipt rejects OrderError

  verify {
    // Simple equality
    (Order.Standard) == Receipt { Id: "...", Total: 100.0 }

    // Pattern matching
    (Order.Standard) is { Total: 100.0, Status: Confirmed }
  }
{
  // ...
}
```

### 6.4 Table of Tuples

The input list in a `verify` block acts as a **Table of Tuples**, replacing rigid pipe-based tables:

```trulic
pure CalculateDiscount(amount: Decimal, tier: Tier): Decimal

  verify {
    (100.0, Tier.Guest) == 5.0
    (100.0, Tier.Standard) == 10.0
    (100.0, Tier.Premium) == 15.0
  }
{
  // ...
}
```

### 6.5 Contextual Capabilities in Verifications

For `contextual` functions, capabilities (like `Moment`, `Seed`, `CauseId`) are passed as **Named Arguments** within the input tuple.

- **Implicit**: If omitted, the test runner injects standard deterministic defaults (e.g., Epoch time)
- **Explicit**: If specific values are needed for logic (e.g., expiration), they are passed by name

```trulic
contextual ProcessOrder(order: Order): Receipt
  rejects OrderError
  using [Moment, CauseId]

  verify {
    // Implicit - uses default moment and causeId
    (Order.Standard) == Receipt { ProcessedAt: "1970-01-01T00:00:00Z" }

    // Explicit - override specific capabilities
    (Order.Standard, moment: "2024-01-01T12:00:00Z") == Receipt { ProcessedAt: "2024-01-01T12:00:00Z" }
  }
{
  // ...
}
```

### 6.6 Logic Completeness via Contract-Based Verification Obligations

To ensure system reliability and prevent under-specification, Trulic enforces **Logic Completeness** through **Contract-Based Verification Obligations**:

Verification is deterministic and contract-driven. It is objective, stable across codegen changes, and aligned with the function's declared contract.

#### 6.6.1 Contract Verification Obligations

**Definition**: For every exported/public Trulic function, specific verifications are required based on the function's contract and complexity.

**Required Verifications**:

1. **Happy Path Obligation**
   - At least one verification must exist where the function returns a success outcome.
   - The number of required happy-path verifications scales with the function's Trulic Cyclomatic Complexity (TCC).
2. **Contract Rejection Obligations**
   - For each declared rejection kind in the function's signature/contract, at least one verification must exist where the function returns that specific rejection kind.
   - All rejection kinds declared in the contract must be provably reachable.

**Contract Enforcement**:

- **Closed Rejection Set**: It is a compile/verifier error if a function rejects with a kind not declared in its contract.
- **No Dead Contract Members**: Every declared rejection kind must be demonstrated by at least one verification. If a rejection kind cannot be proven, it must be removed from the contract.
- **No Unreachable Annotations**: The `unreachable` mechanism is not supported. All declared rejection kinds must be reachable and demonstrable.

**Total Required Verifications**:

```
requiredTotal = requiredHappy + numberOfDeclaredRejectionKinds
```

Where `requiredHappy` is computed from TCC (see next section).

#### 6.6.2 Trulic Cyclomatic Complexity (TCC)

To improve confidence for complex business logic, the number of required happy-path verifications increases based on cyclomatic complexity computed over the **Trulic AST/IR**, not emitted C#.

**Key Rule: Ignore Binding + Guards**

Complexity is computed from the authored Trulic logic only, explicitly ignoring:

- Host boundary binding / DTO mapping
- Output guards / invariant enforcement scaffolding
- Tooling-generated validation code
- Tooling-generated deep-recursive guard checks

**Complexity Definition (Trulic CC / TCC)**

Per function:

- Start TCC = 1
- Add +1 for each:
  - `if` statement
  - `else if` clause
  - Case guard (`when` clause on match cases)
  - `&&` or `||` within condition expressions (boolean short-circuit operators)
- For `match` / pattern branching:
  - Add `(cases - 1)`
- For `table` expressions:
  - Do **not** add to TCC (table is treated as a single expression)
  - Instead, use **TableComplexity** for verification obligations (see below)

**TCC to Required Happy-Path Verifications Mapping**

```
requiredHappy = 1 + floor((TCC - 1) / 4)
```

So:

- TCC 1–4 → 1 happy verification
- TCC 5–8 → 2 happy verifications
- TCC 9–12 → 3 happy verifications
- TCC 13–16 → 4 happy verifications
- … and so on

**No Overrides**: No annotations, caps, or exemptions are supported in this model.

**TableComplexity (Decision Tables)**

For functions using `table` expressions, verification obligations are based on the distinct outcomes each table can produce:

```
TableComplexity(per table) = Count(Distinct_Right_Hand_Side_Values)
```

**Required Verifications**:

- **Single table, no other control flow**: `requiredHappy = TableComplexity`
- **Multiple tables in one function**: `requiredHappy = sum(TableComplexity for each table)`
- **Table(s) with other control flow (if/match/etc.)**: `requiredHappy = max(TCC-based, sum(TableComplexity))`

This ensures that every distinct outcome a table can produce is verified at least once.

Example:

```trulic
pure CalculateShipping(zip: ZipCode, weight: Weight): Money {
  return table (zip, weight) {
    ("90210", _)        => 50.00   // Distinct value 1
    ("10001", > 10.kg)  => 25.00   // Distinct value 2
    ("10001", _)        => 15.00   // Distinct value 3
    (_,       > 50.kg)  => 100.00  // Distinct value 4
    (_,       _)        => 10.00   // Distinct value 5
  }
}
// TableComplexity = 5 → requires 5 happy verifications
```

**Key Rules**:

- Duplicate right-hand-side values count as one (e.g., multiple rows returning `10.00` contribute 1 to TableComplexity)
- `table` expressions do not add to TCC; they are treated as single expressions
- See verification formula above for how tables combine with other control flow

#### 6.6.3 Verification Rules and Diagnostics

**Verification Failures**:

The build fails if any of the following conditions are not met:

1. **Missing Happy Verifications** (TRULIC2001):
   - A function has fewer happy-path verifications than required by its TCC.
   - Example: `TRULIC2001: Function ShipOrder has TCC=9 → requires 3 happy verifications; found 1.`

2. **Dead Contract Member** (TRULIC2002):
   - A function declares a rejection kind that is not demonstrated by any verification.
   - Example: `TRULIC2002: Function ShipOrder declares rejection Reject:PastCutoff but no verification demonstrates it.`

3. **Undeclared Rejection** (TRULIC2003):
   - A function rejects with a kind that is not declared in its contract.
   - Example: `TRULIC2003: Function ShipOrder rejected with Reject:InvalidCurrency which is not declared in its contract.`

4. **Incomplete Table Coverage** (TRULIC2004):
   - A `table` expression has distinct RHS outcomes that are not all covered by happy-path verifications. Each distinct RHS value must appear in at least one happy-path verification.
   - Example: `TRULIC2004: Function CalculateShipping has TableComplexity=5 (5 distinct RHS outcomes) → only 3 of these outcomes are covered by happy-path verifications.`

5. **Unreachable Table Row** (TRULIC2005):
   - A `table` expression contains a row that is shadowed by a previous row (dead code).
   - Example: `TRULIC2005: Table row 3 in CalculateShipping is unreachable (shadowed by row 1).`

6. **Non-Exhaustive Table** (TRULIC2006):
   - A `table` expression does not cover all possible input combinations.
   - Example: `TRULIC2006: Table in CalculateShipping is non-exhaustive. Missing coverage for: (zip: "99999", weight: 5.kg).`

**Rationale**: This contract-based approach is:

- **Objective**: Based on function signature and AST structure
- **Deterministic**: Same code always produces same obligations
- **Contract-Aligned**: Directly reflects the function's declared behavior
- **Stable**: Not affected by codegen implementation details
- **Simple**: Straightforward mapping from contracts to required verifications
- **Hard to Game**: Cannot be satisfied with artificial verifications that bypass actual logic

#### 6.6.4 Example

```trulic
// Function with TCC = 5 → requires 2 happy verifications + 2 rejection verifications
pure ProcessOrder(
  order: Order,
  inventory: Inventory
): Receipt rejects OrderError
  verify "Order Processing" {
    // Happy path verification 1: Draft order with stock
    (Order.DraftWithItems, Inventory.Sufficient) is { Status: Success }

    // Happy path verification 2: Confirmed order with stock
    (Order.ConfirmedWithItems, Inventory.Sufficient) is { Status: Success }

    // Rejection verification 1: Empty order
    (Order.Empty, Inventory.Sufficient) rejects OrderError.EmptyOrder

    // Rejection verification 2: Insufficient stock
    (Order.DraftWithItems, Inventory.Insufficient) rejects OrderError.InsufficientStock
  }
{
  // TCC breakdown:
  // Start: 1
  // +1 for if (empty order check)
  // +1 for if (stock availability check)
  // +2 for match with 3 cases (3-1=2)
  // Total TCC = 5

  if order.Items.length == 0 {
    reject OrderError.EmptyOrder
  }

  if !hasStock(order, inventory) {
    reject OrderError.InsufficientStock
  }

  match order.Status {
    Draft => return processAsDraft(order)
    Confirmed => return processAsConfirmed(order)
    Shipped => return processAsShipped(order)
  }
}

// Required verifications:
// - 2 happy-path verifications (TCC=5 -> 1 + floor(4/4) = 2)
// - 1 verification demonstrating OrderError.EmptyOrder
// - 1 verification demonstrating OrderError.InsufficientStock
// Total: 4 verifications required
```

### 6.7 Replay Tokens (Logic Identity)

To facilitate "Zero-Repro" debugging in production environments, the runtime supports generating Replay Tokens. To verify that the token matches the current code version, the token includes a Logic Hash.

- **Trigger**: On any runtime defect or explicit failure logging in production.
- **Format**: `TRULIC-v1::{ModuleHash}::{CommitSha}::{Base64ContextAndInputs}`.
  - **ModuleHash**: SHA-256 of the compiled Trulic logic (host artifacts). Ensures the rules haven't changed.
  - **CommitSha**: Git hash (if available) for source linking.
  - **Payload**: The Context and Inputs.
- **Usage**: Developers can paste this token into a test runner or IDE tool. If the Hash matches, a test instantiates with the captured inputs. If it mismatches, the tool warns that behavior may differ from production.
- **Integration**: Replay tokens can be used to generate new test cases or reproduce failures locally using the standard test suite and debugging tools.

### 7. Domain Events (First-Class Event Emission)

Trulic provides first-class support for **Domain Events** via the `emits` contract. This feature allows functions and state transitions to produce side-outputs (events) without compromising purity, requiring explicit "Emitter" capabilities, or forcing manual tuple return management.

This implements the **Writer Monad pattern** directly into the language semantics, treating events as accumulated data outputs rather than side effects.

### 7.1 Motivation

Domain events capture significant business occurrences as first-class outputs.

Trulic treats events as **mandatory output data** that is automatically aggregated by the tooling/runtime, maintaining the "Correct by Construction" philosophy while keeping signatures clean.

### 7.2 The `emits` Contract

Functions can declare an output stream of events using the `emits` keyword. Inside the body, the `emit` statement appends to this stream.

```trulic
union OrderEvent {
  ItemAdded(Sku: Sku)
  LimitExceeded
}

// Pure function, but produces events
pure AddItem(order: Order, item: LineItem): Order
  rejects OrderError
  emits OrderEvent  // <--- Contract
{
  if order.Items.length > 10 {
    emit OrderEvent.LimitExceeded // <--- Imperative emission
    reject OrderError.TooManyItems
  }

  emit OrderEvent.ItemAdded(item.Sku)
  return order with { Items: order.Items.add(item) }
}
```

**Key Points:**

- Functions remain **pure** - events are treated as mandatory output data, not side effects
- Events are part of the function's contract and must be declared explicitly
- The `emit` statement appends events to the function's output stream
- Multiple `emit` statements accumulate events in order

### 7.3 Declarative Transitions with Events

The `transitions` block supports an `emits` clause. This binds specific events to specific state changes, ensuring the event cannot be forgotten if the transition succeeds.

```trulic
shape Order {
  Status: OrderStatus

  transitions on Status {
    using [Moment, User] // Capabilities available for payload construction

    Submit(user: User) {
      Draft => Submitted
        // Event is emitted automatically upon successful transition
        emits OrderEvent.Submitted(Moment, user)
    }
  }
}
```

**Benefits:**

- Events are structurally tied to state transitions
- Impossible to forget to emit an event when a transition succeeds
- Declarative rather than imperative event emission
- Events can access capabilities (Moment, CauseId, etc.) for payload construction

### 7.4 Automatic Aggregation & Checked Propagation

Trulic handles the "plumbing" of moving events up the stack while enforcing **Explicit Contracts** to prevent hidden side effects.

**Runtime Behavior (The "Writer" Monad):**

When a function is invoked, the tooling/runtime automatically captures any emitted events and merges them into the caller's event list.

**Compile-Time Rule (Checked Propagation):**

If `ParentFunction` calls `ChildFunction`, and `ChildFunction` has an `emits ChildEvent` contract, then `ParentFunction` MUST also declare `emits` in its signature (either `ChildEvent` or a Union containing it).

This check requires whole-program call-graph analysis with transitive event propagation. Recursive and mutually-recursive functions are validated by fixed-point analysis over strongly connected call components.

The ergonomics are similar to checked exceptions: event unions can widen at each call level unless explicitly curated.

**Prototyping shorthand:** Tooling MAY support `emits *` to mean "propagate all events from callees" during early iteration. This is a temporary convenience for fast modeling and SHOULD be replaced with explicit event unions as the model stabilizes.

- **Error:** Calling an emitter from a function that claims to emit nothing.
- **Fix:** Add `emits` to the parent signature.

This guarantees that a developer can trust the signature of any function. If it doesn't say `emits`, it is guaranteed to be side-effect free, all the way down the call stack.

```trulic
// ✅ Valid: Parent declares it emits the union of events
pure Parent(order: Order): Order
  emits OrderEvent
{
  // Tooling automatically merges Child's events into Parent's stream
  return Child(order)
}

// ❌ Compile Error: Child emits events, but Parent signature hides them
pure SilentParent(order: Order): Order {
  return Child(order) // Error: Unhandled event emission from Child
}
```

**Example: Automatic Event Merging**

```trulic
/// Processes multiple items, demonstrating automatic event aggregation
pure AddMultipleItems(
  order: Order,
  items: List<LineItem>
): Order
  rejects OrderError
  emits OrderEvent  // MUST declare emits because AddItem emits events
{
  // Fold over items, accumulating the updated order
  // The tooling automatically merges events from each AddItem call
  return items.fold(order, (acc, item) => AddItem(acc, item))
}
```

### 7.5 Verification Syntax

The `verify` block is updated with an `emits` operator to assert on these side-outputs.

**Event Matching Strategies:**

1. **Type-Only Matching**: When you don't care about property values
2. **Named Property Matching**: For readable, explicit assertions (recommended)
3. **Partial Matching**: Check only the fields that matter for the test

```trulic
verify "Order Submission" {
    // 1. Type-only matching - verifies event type, ignores payload
    (Order.Draft, User.Standard)
      == Order.Submitted
      emits [
        OrderEvent.Submitted  // Matches any Submitted event
      ]

    // 2. Named property matching (recommended)
    // Clean, readable, uses object initialization syntax
    (Order.Draft, User.Standard)
      == Order.Submitted
      emits [
        OrderEvent.Submitted {
            SubmittedAt: Moment
            SubmittedBy: User.Standard
            Method: "Manual"
        }
      ]

    // 3. Partial matching - check only specific fields
    (Order.Draft, User.Standard)
      is { Status: Submitted }
      emits [
        OrderEvent.Submitted {
            SubmittedBy: User.Standard
            // Omitting SubmittedAt - only verify the user
        }
      ]
}
```

**Verification Features:**

- **Strict Ordering**: Assertions check the exact sequence of events
- **Type Matching**: `emits [EventType]` matches event type, ignoring payload
- **Named Properties**: `emits [EventType { Field: Value }]` readable property assertions
- **Partial Matching**: Omit properties you don't need to verify
- **Empty Events**: `emits []` asserts no events were emitted
- **Combined Assertions**: Test both return value and events in a single assertion

### 7.6 Tooling Strategy (Proposed)

Tooling performs **Operator Lifting** to transform `emits` functions into host methods returning a `DomainOutcome<T>` — the unified result type described in section 8.6.

**Trulic Source:**

```trulic
pure DoWork(): Data
  emits Event
```

**Illustrative Host Output (C# Example):**

```csharp
public static DomainOutcome<Data> DoWork()
{
    var _events = new List<IDomainEvent>();

    // ... logic ...
    _events.Add(new Event.Something());

    return new DomainOutcome<Data>(data, _events);
}
```

### 7.7 Benefits

1. **Clean Signatures**: No infrastructure concerns (Emitter<T>, tuples) pollute function signatures
2. **Automatic Aggregation**: Tooling merges events from nested function calls automatically
3. **Type Safety**: Events are part of the contract and checked at compile time
4. **Maintained Purity**: Functions remain pure - events are data outputs, not side effects
5. **Explicit Propagation**: Checked propagation prevents hidden event emission
6. **Verification Integration**: Events can be verified alongside business logic

For a complete example, see `examples/EventsAndProjections.trulic`.

### 8. Process Orchestration & Sagas

Most non-trivial domains involve multi-step processes: booking a trip requires locking a flight, reserving a hotel, and compensating if any step fails. Without sagas, Trulic can only verify isolated transitions — not real business workflows.

This section extends Trulic from a state-validation engine into a **process-orchestration engine** by introducing contracts, intent keywords, and verifiable saga state machines. Side effects are modeled as declarative **intents** — data describing what the host should do — keeping the domain core pure and testable.

#### 8.1 The `contract` Construct (Outbound Ports)

A `contract` defines an external service the domain depends on. It declares method signatures with Trulic types, allowing verification against symbolic services without referencing host implementations.

```trulic
contract FlightService {
  LockPrice(FlightId: Uuid) returns LockResult
  ReleaseLock(LockId: Uuid) returns Boolean
}

contract HotelService {
  BookRoom(Destination: String) returns BookingResult
}
```

**Constraints:**

- **Strict Serialization**: All arguments and return types must be valid Trulic types (shapes, unions, aliases, primitives) to guarantee Outbox Pattern compatibility.
- All `contract` methods must have a corresponding `returns` clause.

#### 8.2 Intent Keywords

Trulic separates **facts** (history) from **intents** (future actions) using three keywords:

| Keyword    | Intent               | Host Behavior                                |
| ---------- | -------------------- | -------------------------------------------- |
| `emit`     | **Fact** (Event)     | Publishes to message bus (fan-out).          |
| `request`  | **Command** (Action) | Invokes a specific service (point-to-point). |
| `schedule` | **Time** (Delay)     | Schedules a callback via the host scheduler. |

`emit` retains its existing semantics from section 7. The `request` and `schedule` keywords are available exclusively within saga `transitions` blocks.

#### 8.3 Saga State Machines

A saga is a `shape` whose `transitions` block uses intent keywords to model a multi-step process. Each transition produces a new state plus zero or more intents for the host to execute.

```trulic
union SagaStatus {
  AwaitingFlightLock(Destination: String)
  AwaitingHotel(LockId: Uuid)
  Confirmed(Flight: Uuid, Hotel: Uuid)
  Failed(Reason: String)
}

union LockResult { Locked(Id: Uuid); Failed }
union BookingResult { Success(Ref: Uuid); SoldOut }

shape TravelSaga {
  Id: Uuid
  Status: SagaStatus

  transitions on Status {
    using [Moment, CauseId]

    // Initiate the process
    Start(flight: Uuid, dest: String) {
      * => AwaitingFlightLock(Destination: dest)
        request FlightService::LockPrice(FlightId: flight)
    }

    // Handle response from FlightService
    HandleFlightLock(result: LockResult) {
      AwaitingFlightLock(dest) => match result {
        Locked(lockId) => AwaitingHotel(LockId: lockId)
          request HotelService::BookRoom(Destination: dest)
          schedule transition HandleTimeout() after 10.minutes

        Failed => Failed(Reason: "Could not lock flight")
      }
    }

    // Handle response from HotelService
    HandleHotel(result: BookingResult) {
      AwaitingHotel(lockId) => match result {
        Success(ref) => Confirmed(Flight: lockId, Hotel: ref)
          emit Event::TripBooked(Id: this.Id)

        SoldOut => Failed(Reason: "Hotel sold out")
          request FlightService::ReleaseLock(LockId: lockId)
      }
    }

    // Handle the scheduled timeout
    HandleTimeout() {
      AwaitingHotel(lockId) => Failed(Reason: "Timed out")
        request FlightService::ReleaseLock(LockId: lockId)
    }
  }
}
```

**Key Semantics:**

1. **Pure Intents**: The saga never performs I/O. `request` and `schedule` produce data (intents) that the host interprets.
2. **Pattern Matching on Responses**: Transitions can match on `contract` return types to handle success and failure paths.
3. **Scheduled Callbacks**: `schedule transition <Name>() after <Duration>` registers a time-based callback with the host.
4. **Graph Verification**: All existing transition graph analysis (unreachable states, dead ends) applies to saga state machines.

#### 8.4 Hybrid Compensation Model

Trulic supports two compensation strategies that can be mixed within the same saga.

**Declarative Compensation** — For simple "undo" actions, attach a `compensate with` clause to a `request`. The tooling tracks registered compensations and executes them if a later step fails.

```trulic
Start(flight: Uuid, dest: String) {
  * => AwaitingFlightLock(Destination: dest)
  request FlightService::LockPrice(FlightId: flight)
    compensate with FlightService::ReleaseLock(LockId: flight)
}
```

**Explicit Compensation** — For complex failure logic (retries, conditional paths, human escalation), write explicit failure transitions:

```trulic
HandleTimeout() {
  AwaitingHotel(lockId) => match lockId.IsHighValue {
    true => AwaitingManualIntervention(Reason: "High-value timeout")
      emit Alert::HumanNeeded
    false => Failed(Reason: "Timed out")
      request FlightService::ReleaseLock(LockId: lockId)
  }
}
```

#### 8.5 Saga Verification

Sagas are verified using the `scenario` block inside `verify`. A scenario simulates a conversation between the saga and the host using three keywords:

| Keyword    | Purpose                                          |
| ---------- | ------------------------------------------------ |
| `expect`   | Asserts the saga yielded a specific intent.      |
| `simulate` | Injects a fake response from a contract.         |
| `advance`  | Fast-forwards time to trigger scheduled timeouts.|

```trulic
verify "Travel Saga Lifecycle" {
  let flightId = "00000000-0000-0000-0000-000000000001"
  let dest = "Paris"

  scenario "Happy path: flight and hotel booked" {
    Start(flightId, dest)
      is { Status: AwaitingFlightLock }
      expect request FlightService::LockPrice(FlightId: flightId)

    simulate FlightService returns Locked(Id: "LOCK-123")
      is { Status: AwaitingHotel }
      expect request HotelService::BookRoom(Destination: dest)
      expect schedule transition HandleTimeout after 10.minutes

    simulate HotelService returns Success(Ref: "HOTEL-999")
      is { Status: Confirmed }
      expect emit Event::TripBooked
  }

  scenario "Timeout while waiting for hotel" {
    Start(flightId, dest)
    simulate FlightService returns Locked(Id: "LOCK-123")
      is { Status: AwaitingHotel }

    advance time 11.minutes
      is { Status: Failed(Reason: "Timed out") }
      expect request FlightService::ReleaseLock(LockId: "LOCK-123")
  }
}
```

**Verification Features:**

- **Contract-Aware Mocking**: `simulate` only accepts valid return types from the referenced contract. Invalid responses are compile errors.
- **Response Coverage**: The tooling warns when a `verify` block does not cover all variants of a contract's return union (e.g., testing `Success` but not `SoldOut`).
- **Compensation Verification**: Use `expect compensate` to assert that declarative compensations are registered correctly.
- **Trace Visualization**: Tooling can render `scenario` blocks as sequence diagrams for documentation.

#### 8.6 Unified Domain Outcome (Tooling)

All functions that produce side-outputs (`emit`, `request`, `schedule`) generate a single **`DomainOutcome<T>`** type in the host. This replaces the `emits` tuple with a graduated, unified result.

**Trulic Source:**

```trulic
// Simple event emitter
pure DoWork(): Data emits Event

// Saga transition
shape TravelSaga {
  transitions on Status { ... }
}
```

**Illustrative Host Output (C#):**

```csharp
// One type for ALL domain operations with side-outputs
public record DomainOutcome<TState>(
    TState NewState,
    IReadOnlyList<IDomainEvent> Events,           // from 'emit'
    IReadOnlyList<IServiceRequest> Requests,      // from 'request' (saga only)
    IReadOnlyList<IScheduledCallback> Schedules,  // from 'schedule' (saga only)
    IReadOnlyList<ICompensation> Compensations    // from 'compensate' (saga only)
);

// Pure emitters produce DomainOutcome with empty Requests/Schedules/Compensations
public static DomainOutcome<Data> DoWork() { ... }

// Saga transitions produce the full outcome
public static DomainOutcome<TravelSaga> Start(Guid flight, string dest) { ... }
```

**Benefits:**

1. **Atomic Persistence**: The host commits `NewState` + all intents in a single transaction (Outbox Pattern), preventing event loss between steps.
2. **Single Pipeline**: One `DomainOutcome` handler replaces separate persistence paths for emitters and sagas.
3. **Smooth Upgrade Path**: A function that starts as a simple emitter and later needs `request` or `schedule` does not change the host's persistence pipeline.

For a complete example, see `examples/SagaOrchestration.trulic`.

### 9. Attached Examples

To provide canonical test data without polluting the global namespace, Trulic introduces **Attached Examples**. Examples are defined _inside_ the shape or type definition using the `example` keyword and support **optional descriptions**.

```trulic
shape Order {
  Id: Uuid
  Email: Email
  Status: OrderStatus

  example Standard {
    Id: "11111111-1111-1111-1111-111111111111"
    Email: "test@example.com"
    Status: OrderStatus.Draft
  }

  example Premium("High-value order") {
    Id: "22222222-2222-2222-2222-222222222222"
    Email: "vip@example.com"
    Status: OrderStatus.Confirmed("2024-01-01T12:00:00Z")
  }
}

shape User {
  Id: Uuid
  Role: String

  example Standard {
    Id: "33333333-3333-3333-3333-333333333333"
    Role: "Customer"
  }
}
```

**Usage in Verifications:**

Examples are accessed via dot notation: `TypeName.ExampleName`

```trulic
pure ExampleUsingAttachedExamples(order: Order, user: User): Receipt
  verify {
    (Order.Standard, User.Standard) == Receipt { ... }
    (Order.Premium, User.Standard) is { Total: 1000.0 }
  }
{
  // ...
}
```

**Benefits:**

- **Namespace Hygiene**: Examples don't pollute the global namespace
- **Discoverability**: Examples are co-located with their type definition
- **Type Safety**: Examples are validated at compile time
- **Refactoring Safety**: Changing a type automatically breaks invalid examples

### 10. Typed Tags & Governance Metadata

Trulic supports typed tags to encode governance metadata (PII, ownership, security) in the type system with compile-time enforcement.

#### 10.1 Tag Definitions

```trulic
// Marker tags
tag PII propagates
tag Secret propagates blocks [Logging]

// Structured tags
tag DataOwner {
    Team: String
    Contact: Email
}
```

#### 10.2 Applying Tags

```trulic
@DataOwner(Team: "Compliance", Contact: "dpo@example.com")
shape User {
    @PII
    Email: Email
    @Secret
    PasswordHash: String
    Name: String
}
```

#### 10.3 Enforcement Mechanisms

##### Propagation

Tags marked `propagates` flow through transformations:

```trulic
pure ExtractDomain(email: @PII Email): String {
    return email.split("@")[1]  // Return is @PII String
}

pure Combine(a: @PII String, b: @Secret String): String {
    return a + b  // Return is @PII @Secret String (union rule)
}
```

##### Containment

Tags can block capabilities or other tags:

```trulic
// Block capability
tag Secret blocks [Logging]

contextual LogData(msg: String): Boolean using [Logging]

pure ProcessPassword(pwd: @Secret String): String {
    LogData(pwd)  // ❌ COMPILE ERROR
    return "processed"
}

// Block tag (data residency)
tag EU_Data blocks [US_Context]

pure HandleEUData(data: @EU_Data String): String {
    ProcessInUS(data)  // ❌ COMPILE ERROR
    return "handled"
}
```

##### Declassification

Explicitly declare output type to remove tags:

```trulic
pure Anonymize(input: @PII String): @Public String {
    return "REDACTED"
}

pure RemovePII(input: @PII @Secret String): @Secret String {
    return ExtractCredential(input)  // Removes @PII, keeps @Secret
}
```

#### 10.4 Governance Verification

Use `is ... tagged [@Tag]` in verify blocks to test tag propagation:

```trulic
tag PII propagates
tag Public

pure ExtractDomain(email: @PII Email): String
  verify "PII Propagation" {
    ("alice@example.com") is "example.com" tagged [@PII]
  }
{
    return email.split("@")[1]
}

pure Anonymize(input: @PII String): @Public String
  verify "Declassification" {
    ("sensitive@example.com") is "REDACTED" not tagged [@PII]
  }
{
    return "REDACTED"
}
```

Tooling performs flow analysis and compares inferred tags against assertions. Build fails if they don't match.

#### 10.5 Implementation

**Proposed Host Mapping:** Tags become host-language metadata and are exported to documentation artifacts for governance tools (Collibra, DataHub).

**Industry Alignment:** Supports GDPR/CCPA (PII isolation), BCBS 239 (data lineage), Data Contracts, and Zero Trust Architecture.

### 11. Standard Library Modules

Trulic provides specific modules to handle complex domain logic safely.

#### 11.1 Bytes Primitive

Immutable binary type with hex literal syntax (`0xDEADBEEF`). Methods: `.Length`, `.Slice(start, length)`, `.Concat(other)`.

#### 11.2 Standard.Security Module

Pure cryptographic and hashing functions. All randomness provided by caller.

Functions are organized conceptually but accessed directly under Security:

**Integrity functions**: `Security.Sha256`, `Security.Sha512`, `Security.HmacSha256`, `Security.HmacSha512`

**Password functions**: `Security.Argon2id`, `Security.BCrypt`, `Security.Pbkdf2`, `Security.Verify` (PHC format), `Security.Argon2idBytes`, `Security.BCryptBytes`, `Security.Pbkdf2Bytes`, `Security.VerifyArgon2idBytes`, `Security.VerifyBCryptBytes`, `Security.VerifyPbkdf2Bytes` (raw bytes)

> ⚠️ The test runner automatically clamps work factors to prevent test suite slowdowns.

**Utility functions**: `Security.MurmurHash3`, `Security.Crc32` (non-cryptographic)

**Legacy functions**: `Security.Md5`, `Security.Sha1` (INSECURE, legacy only)

**Types**: `HashAlgorithm` enum (SHA256, SHA512)

```trulic
pure ValidateLogin(hash: String, input: String): Boolean {
    return Security.Verify(hash, input)
}
```

#### 11.3 Standard.Encoding Module

Conversions between `Bytes` and `String`: `Encoding.ToHex`/`Encoding.FromHex`, `Encoding.ToBase64`/`Encoding.FromBase64`, `Encoding.ToUtf8`/`Encoding.FromUtf8`.

#### 11.4 Money

A specialized record preventing currency mismatches.

#### 11.5 BusinessCalendar (Proposed Backing: Nager.Date)

Safe date calculation logic.

## Part 2: Architecture & Tooling

The Trulic tooling is **proposed** as a **.NET Source Generator**.

### 1. Tooling Stack (Proposed Architecture)

1. **Frontend (Parsing)**: Could use **Pidgin** to parse `.trulic` files into a custom AST.
2. **Middleend (Analysis & Verification)**:
   - **Structural Verification**: Validates type safety, contract completeness, and semantic correctness via AST analysis.
   - **TCC Computation**: Calculates Trulic Cyclomatic Complexity from the AST to determine required verification obligations.
   - **Contract Validation**: Ensures all declared rejection kinds are demonstrated and no undeclared rejections occur.
3. **Backend (Code Generation)**: Could use **Roslyn SyntaxFactory** to emit two artifacts:

- **Domain Code**: Safe, idiomatic host-language implementation of the Trulic logic.
- **Test Suite**: Host test files translated from Trulic verification blocks. Each verification becomes a test case that exercises the domain code and validates contract obligations.

**Key Architectural Approach**: The tooling would translate verification blocks into standard host tests. This delegates execution to the host runtime, ensuring fidelity between testing and production while maintaining Logic Completeness guarantees via contract-based verification obligations.

### 2. Interoperability

Trulic creates a "Functional Core" within an "Imperative Shell".

### 3. Exposure Pattern (Facade & Implicit Entry)

To satisfy both performance and usability, the Source Generator would emit code in a "Dual Exposure" pattern.

1. **Static Core (Performance)**: The implementation would reside in a `public static partial class`.
2. **Interface Facade (Ergonomics)**: The generator would emit an interface and default implementation that serves as the **Implicit Entry Point**.

- **Mechanism**: Methods in the Facade accept raw host types (e.g., `string`) or Trulic types. Raw inputs are wrapped and passed to the core. Any Trulic Alias or Shape arguments are validated via deep recursive validation before execution, and invalid inputs are rejected with the standard validation error result.

```csharp
// Illustrative Interface Facade
public interface IOrderProcessing {
    // Allows calling with raw "12345" string; Facade validates Trulic inputs before core execution.
    Result<Order, OrderError> CreateOrder(string zip, string name);
}
```

### 4. Serialization & Persistence

Trulic treats serialization as a high-risk boundary. Tooling could generate artifacts to ensure data integrity at rest.

- **JsonConverters**: Custom `System.Text.Json` converters could be generated for all Aliases and Shapes. They enforce validation during deserialization, throwing standard `JsonException` if invariants are violated.
- **Persistence Hooks**: For document stores (e.g., RavenDB), tooling could generate validation extensions for `OnLoad` lifecycle events. Loaded objects are validated immediately to prevent invalid data from persisting unchecked within application memory.

### 5. Unified Domain Outcome & Saga Runner

When a Trulic function or saga transition produces side-outputs, the tooling generates a single `DomainOutcome<T>` record (see section 8.6). This unified type enables two additional generated artifacts:

**The Outbox-Ready Commit Path:**

The host persists `NewState` and all intents in a single database transaction. A background relay dispatches intents from the outbox table, guaranteeing at-least-once delivery without two-phase commits.

```csharp
public async Task Commit<T>(DomainOutcome<T> outcome)
{
    await using var tx = await db.BeginTransactionAsync();
    await db.SaveState(outcome.NewState);
    await db.SaveToOutbox(outcome.Events);
    await db.SaveToOutbox(outcome.Requests);
    await db.SaveToOutbox(outcome.Schedules);
    await tx.CommitAsync();
}
```

**The Abstract Saga Runner:**

For saga shapes, the tooling generates an abstract `TrulicSagaRunner<TSaga>` base class that handles state rehydration, message dispatch to the correct transition method, intent execution via abstract `SendRequest`/`PublishEvent`/`ScheduleTimeout` methods, and context propagation (`CauseId` trace headers).

## Part 3: Future Directions

Trulic is an evolving language. Proposed enhancements are ranked by priority below. Cross-references point from higher-priority issues to lower-priority ones they enable or depend on.

---

### Critical

Issues Trulic requires to be fully usable as a domain specification language.

#### [Adapter — Safe Import and Validation Layer for Existing C# Classes](https://github.com/trulic/trulic/issues/28)

An `adapter` construct that lets Trulic safely import existing C# classes by reflecting their structure, selectively mapping or renaming fields, enforcing domain‑specific types, and applying validation rules. Acts as a clean boundary layer for integrating legacy DTOs.

> **Fit:** extends-core — **Rationale:** No greenfield luxury—every real adoption starts with existing C# code. Without adapters, there is no practical migration path into Trulic.

---

### Must-Have

Essential for a complete, production-grade language.

#### [Data Requests — The Effect Pattern](https://github.com/trulic/trulic/issues/21)

Functions can return a `Request<T>` union (e.g., `NeedUser(id)`) to ask for data without performing I/O. The host fulfills it and resumes the function, keeping domain logic pure and testable.

> **Fit:** core — **Rationale:** Pure functions that cannot ask for additional data hit a wall the moment domain logic requires context beyond the initial input. This keeps purity intact while enabling real-world complexity.

#### [Execution Trace Fingerprinting — Scenario Uniqueness](https://github.com/trulic/trulic/issues/42)

Changes the TCC satisfaction criteria so that each required scenario must exercise a *distinct* execution trace, preventing redundant tests that game the coverage metric.

> **Fit:** core — **Rationale:** TCC is Trulic’s signature verification mechanism. Without trace uniqueness, developers can satisfy it with copy-paste scenarios—undermining the “correct by construction” promise.

> Enables [#82 Mutation Testing](#native-mutation-testing--anti-tautology-engine) and [#23 Adversarial Fuzzing](#adversarial-fuzzing) — together they form a three-layer verification quality strategy: uniqueness, mutation survival, and random stress testing.

#### [Explicitly Banned Transitions — `forbidden` Paths](https://github.com/trulic/trulic/issues/86)

Allows the `transitions` block to include explicit `forbidden` paths that act as hard compiler constraints, preventing invalid state transitions (e.g., “Shipped” back to “Draft”) even if they would otherwise compile.

> **Fit:** core — **Rationale:** Transition graphs define what *can* happen, but domains equally need to state what *must never* happen. Without `forbidden`, invalid paths are only caught by the absence of a handler—silent and fragile.

> Enables [#84 Governance Transitions](#mandatory-governance-transitions--the-data-sunset-rule) — forbidden paths complement governance rules to form a complete compliance layer, and [#85 Lifecycle Journeys](#lifecycle-journeys--multi-step-verifications) — journeys validate against forbidden paths.

#### [Uniform Function Call Syntax (UFCS)](https://github.com/trulic/trulic/issues/29)

Allows pure functions to be called with dot syntax on their first argument (e.g., `order.Total()` instead of `Total(order)`), improving readability without introducing methods or mutability.

> **Fit:** core — **Rationale:** Domain experts read `order.Total()` naturally; `Total(order)` reads like implementation code. UFCS bridges the readability gap while preserving Trulic’s no-methods-on-shapes rule.

#### [Safe Inferential I18n — Auto-Structured Error Data](https://github.com/trulic/trulic/issues/69)

The compiler infers structured error payloads from `check` expressions (extracting thresholds, field names, operators) so frontends receive localizable, machine-readable error data instead of flat strings—without any manual annotation.

> **Fit:** core — **Rationale:** `check` blocks already contain all the information needed for structured errors. Forcing developers to manually duplicate this into error messages defeats the “single source of truth” principle.

> Enables [#81 Because Clauses](#granular-because-clauses--micro-rationales) — `because` clauses feed into the generated error descriptions.

---

### Should-Have

Important enhancements that strengthen the language but do not block adoption.

#### [Native Mutation Testing — Anti-Tautology Engine](https://github.com/trulic/trulic/issues/82)

During the build, the tooling automatically mutates operators in logic (e.g., swapping `>` for `>=`) and ensures `verify` blocks actually fail—providing mathematical proof that tests defend the code.

> **Fit:** core — **Rationale:** Trulic’s pure, side-effect-free functions are ideal mutation targets. This is the natural second layer after trace uniqueness to guarantee verification quality.

#### [“Hole” Detection — What-If Generation](https://github.com/trulic/trulic/issues/80)

The compiler analyzes unions and shapes to flag unhandled business combinations in the documentation, prompting stakeholders to clarify missing requirements even when the code technically compiles.

> **Fit:** core — **Rationale:** Domain models often have implicit gaps. Surfacing them automatically turns the compiler into a requirements analyst, not just a syntax checker.

> Enables [#76 Gherkin Export](#automated-gherkin--bdd-export) — detected holes can appear as “pending” Gherkin scenarios.

#### [Granular “Because” Clauses — Micro-Rationales](https://github.com/trulic/trulic/issues/81)

An optional `because` keyword that attaches to `check` statements or state transitions, capturing *why* a particular threshold or rule exists. Strengthens traceability from requirement to implementation.

> **Fit:** core — **Rationale:** Generated documentation is Trulic’s differentiator, but documenting *what* without *why* still leaves stakeholders guessing. `because` closes that gap.

#### [Native Temporal Epochs — Time-Bound Rules](https://github.com/trulic/trulic/issues/83)

An `epoch` construct that cleanly partitions rules by effective date (e.g., “Tax was 5% before 2024, 7% after”), replacing error-prone nested `if/else` logic on `Moment` capabilities.

> **Fit:** core — **Rationale:** Regulatory domains are inherently temporal. Epochs make time-bound logic a first-class concern instead of a scattered conditional pattern.

#### [Lifecycle Journeys — Multi-Step Verifications](https://github.com/trulic/trulic/issues/85)

A `journey` block that strings together multiple transitions and capabilities across time into end-to-end narrative tests, catching holistic lifecycle issues that individual transition tests miss.

> **Fit:** extends-core — **Rationale:** Individual transition tests pass but the full lifecycle breaks—journeys catch these integration-level gaps in the domain model.

#### [Mandatory Governance Transitions — The “Data Sunset” Rule](https://github.com/trulic/trulic/issues/84)

If a shape contains fields tagged with `@PII` or `@Secret`, the compiler mandates the existence of a transition or function that declassifies or scrubs that shape, guaranteeing compliance (e.g., GDPR “Right to be Forgotten”) is built into the domain model.

> **Fit:** extends-core — **Rationale:** Compliance is a cross-cutting domain concern. Encoding it as a compiler constraint prevents it from being forgotten during feature development.

#### [Adversarial Fuzzing](https://github.com/trulic/trulic/issues/23)

Generates random inputs to stress-test pure functions, catching edge cases that hand-written scenarios miss.

> **Fit:** extends-core — **Rationale:** Pure functions with typed inputs are perfect fuzzing targets. This completes the verification triad alongside trace uniqueness and mutation testing.

#### [The `fulfills` Keyword for Verifications](https://github.com/trulic/trulic/issues/75)

Links `verify` blocks to external specification references (e.g., SpecKit task IDs), creating a traceable chain from requirement to proof.

> **Fit:** extends-core — **Rationale:** Enterprise adoption requires traceability from business requirements to executable proofs. `fulfills` bridges the gap between domain specs and project management.

#### [Decentralized Source-Based Package Manager](https://github.com/trulic/trulic/issues/66)

A fully decentralized, source‑based package manager where all dependencies are resolved directly from Git repositories and verified through AST‑based logic hashing. Enforces strict integrity, licensing, and vulnerability rules with a single authoritative lockfile.

> **Fit:** ecosystem — **Rationale:** Reusable domain modules need a distribution mechanism. Source-based resolution with logic hashing aligns with Trulic’s verification-first philosophy.

#### [Semantic Domain Diffing](https://github.com/trulic/trulic/issues/78)

A CLI tool that compares the AST of two versions and outputs a “Business Diff” (e.g., “Added ‘Frozen’ state to Account Status,” “Changed Guest Discount from 5% to 10%”), making Pull Requests meaningful for non-technical reviewers.

> **Fit:** tooling — **Rationale:** Domain experts review business logic changes, not code diffs. Semantic diffing makes PRs readable for the people who own the rules.

#### [Automated Gherkin / BDD Export](https://github.com/trulic/trulic/issues/76)

Reverse-engineers `verify` blocks into plain-English Gherkin scenarios (`Given`, `When`, `Then`) and includes them in generated documentation, giving POs an always-accurate BDD specification.

> **Fit:** tooling — **Rationale:** Many teams already use Gherkin. Auto-generating it from `verify` blocks eliminates the manual sync between specs and tests.

---

### Nice-to-Have

Valuable additions with lower urgency.

#### [Visual Decision Model Export (DMN)](https://github.com/trulic/trulic/issues/77)

Emits Decision Model and Notation (DMN) tables or visual flowcharts for `table` blocks, making complex pricing tiers, shipping rules, or compliance matrices visually verifiable.

> **Fit:** tooling — **Rationale:** DMN is an industry standard for decision modeling. Exporting to it gives Trulic interoperability with enterprise BPM toolchains.

#### [Visualizations & Enterprise Integration](https://github.com/trulic/trulic/issues/74)

Expands generated documentation with DMN export for decision tables, traceable rationale linking to issue trackers, and live replay documentation where stakeholders interact with compiled logic in real-time.

> **Fit:** tooling — **Rationale:** A broad visualization umbrella that enhances Trulic’s documentation story. Valuable but depends on several other features landing first.

> Enables [#79 WASM Simulator](#interactive-domain-simulator--wasm-export) — live replay documentation shares the same interactive foundation.

#### [Interactive Domain Simulator — WASM Export](https://github.com/trulic/trulic/issues/79)

Compiles `.trulic` files into a standalone WebAssembly payload with an auto-generated UI, letting stakeholders experiment with domain logic interactively without the host application.

> **Fit:** tooling — **Rationale:** A powerful demo and validation tool, but requires both the WASM pipeline and visualization infrastructure to exist first.

> Enables [#19 WASM/WASI Support](#wasmwasi-support) — shares the WASM compilation target.

#### [WASM/WASI Support](https://github.com/trulic/trulic/issues/19)

Compile Trulic modules to WebAssembly for portable, sandboxed execution outside the .NET runtime.

> **Fit:** ecosystem — **Rationale:** Broadens Trulic beyond .NET, but the primary C# host must mature first. A future growth vector.

#### [OpenTelemetry (OTEL) Integration](https://github.com/trulic/trulic/issues/22)

The Source Generator injects `Activity.Start()` / `Activity.Stop()` into every generated pure function, making observability always-on without manual instrumentation.

> **Fit:** ecosystem — **Rationale:** Useful in production, but observability is an operational concern—not a domain modeling one. Can be added at the host layer without language changes.

#### [NodaTime as an Optional Backend](https://github.com/trulic/trulic/issues/24)

Allows users to opt into NodaTime instead of system date types for temporal operations.

> **Fit:** ecosystem — **Rationale:** NodaTime is superior for temporal correctness, but Trulic’s `Moment` and `Duration` abstractions already insulate domain logic from the underlying implementation.

---

### Versioned Shapes & Inline Migrations

Native support for **Domain Evolution** to solve the “Temporal Coupling” problem, where strict validation rules in new code unintentionally reject valid historical data. By allowing shapes to define explicit versions (e.g., `shape Order v2`) and pure `migration` blocks, Trulic decouples the **Storage Contract** (what was saved) from the **Domain Contract** (what is valid now).

At runtime, a proposed parser would act as a “Tolerant Reader”: it would automatically detect legacy data versions, execute the defined migration logic to upcast them, and deliver a fully validated, current-version object to the domain core. This ensures zero-downtime deployments and keeps business logic pure by eliminating the need for “optional” fields solely to support legacy data.

## Part 4: Missing features and limitations

### Missing Set Theoretic Operations

The Standard Library includes List<T> and Map<K, V> as compiler intrinsics, but explicitly lacks a Set<T>.

**The Gap**: Domain logic frequently relies on set operations: "User roles must intersect with required permissions," or "Ensure tags are unique."

**Why it's needed**: Simulating sets using Lists ($O(n)$ containment) or Maps (boilerplate) is inefficient and obscures intent. First-class support for Set<T> and operators like union, intersection, and difference is critical for access control and categorization domains.

### Advanced Temporal Logic (Recurrence & Scheduling)

While BusinessCalendar and Duration exist, there is no mention of Recurrence Rules (e.g., "Every third Friday").

**The Gap**: Validating schedules (loan amortization, subscription billing) is core domain logic.

**Why it's needed**: Without a native Schedule or Recurrence type (similar to iCal standards), developers will be forced to implement complex, error-prone date math in pure functions, which is notoriously difficult to get right.

### Fixed-Size Arrays / Matrices

The spec mentions List<T> and Bytes, but implies dynamic sizing.

**The Gap**: Domains like logistics (container packing) or science often require fixed-size grids or matrices where Matrix[3][3] is a type distinct from Matrix[4][4].

**Why it's needed**: To prevent "Index Out of Range" runtime defects (which Trulic treats as defects, not domain errors), fixed-size types would allow compile-time verification of matrix operations.
