# Design Philosophy

> [Back to README](../README.md)

## Core Philosophy

Trulic operates on a **Correct by Construction** philosophy focused on preventing domain bugs while remaining explicit about what it does _not_ guarantee.

### 1. Total Purity & Explicit Capabilities

Logic in Trulic is deterministic. Trulic separates domain logic into three function kinds:

- **`pure` functions**: the default for business rules. They cannot access time, randomness, IDs, or any external systems.
- **`contextual` functions**: boundary adapters that may access explicitly declared **capabilities** (e.g., `Moment`, `CauseId`, `Seed`) via a `using [...]` clause.
- **`extern` functions**: signature-only declarations for host-provided implementations (e.g., cryptography, encoding).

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

This makes domain logic predictable, testable, and refactor-safe.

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

This makes all _domain-level_ failure paths visible in the type system and forces callers to handle them explicitly.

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
- They guard against accidental business-rule regressions

Verifications focus on **meaningful domain outcomes**, not exhaustive execution paths or low-level edge cases.

---

### 6. Always-Up-to-Date Documentation

Trulic generates **product-owner-friendly documentation** directly from the same source that produces host-language artifacts.

- **Always Current**: Documentation is derived from the tooling semantic model (types, rules, functions, and verification blocks), so it stays in lockstep with the logic.
- **Verification-Driven Specs**: Verifications are emitted as readable specifications, alongside the domain rules they assert.
- **No Failing Docs**: If a verification fails during execution, the build fails—so published docs are inherently consistent with verified behavior.
- **Two Delivery Channels**: Documentation reaches its audiences through two complementary surfaces, both produced from the same semantic model:
  - **Host XML doc comments**, emitted by the source generator into the generated C# alongside every public construct, surface in IDE IntelliSense without an extra build step. Functions in particular get a `<remarks>` block listing every verified behavior so consumers see the asserted contract on hover.
  - **Canonical JSON artifact**, produced on demand by `trulic compile docs`, is the stable machine-readable shape downstream tooling (doc sites, portals, governance reports) reads. The shape is locked to a versioned schema (`docs/spec/doc-artifact.schema.json`) so consumers can rely on it across releases.

