# Design Philosophy

> [Back to README](../README.md)

## Core Philosophy

Trulic operates on a **Correct by Construction** philosophy focused on preventing domain bugs while remaining explicit about what it does _not_ guarantee.

### 1. Total Purity & Explicit Capabilities

Logic in Trulic is deterministic. Trulic separates domain logic into three function kinds:

- **`pure` functions**: the default for business rules. They cannot access time, randomness, IDs, or any external systems.
- **`contextual` functions**: boundary adapters that may access explicitly declared **capabilities** (`Moment`, `CauseId`, `Collation`) via a `using [...]` clause.
- **`extern` functions**: signature-only declarations for **domain primitives** — operations that are conceptually pure but whose body cannot be expressed in Trulic source (e.g., cryptographic hashes, encoding routines). Extern declarations are only legal inside dedicated `extern module Foo` files; application code does not declare extern (see [ADR-0001](adr/0001-extern-restricted-to-extern-modules.md)).

Capabilities are never global or ambient. They are explicitly declared per `contextual` function and supplied by the host/runtime.

This keeps the domain core predictable and testable while still allowing controlled interaction at the boundary when required.

**Termination by construction:** every Trulic function provably terminates. User functions cannot recurse, directly or transitively — the compiler rejects recursive call graphs. Iteration is reserved for built-in bounded operations: collection ops over finite collections, and compiler-controlled `projections` / `transitions` over event streams and state machines. This removes a class of correctness risk (non-termination, stack overflow) from the domain core and lets the verifier discharge claims without termination proofs. Recursive *type* definitions remain allowed for modeling self-referential domains; their traversal is a host concern.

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
- **Outcome Obligation**: Every outcome of every decision in a function body (an `if`'s sides, a `match` arm, a `when` guard's sides, a `table` row) is taken by a verify row, a proven claim or a sample, and an untaken one is named at its line (`TRULIC3005`, language-reference §6.6.1, `OutcomeObligationTests.OneRowOfATwelveArmMatch_NamesTheElevenArmsNoRowTakes`). A row counts wherever it runs, so a caller's rows take a helper's outcomes (`CallerRowsTests.ACallersRow_TakesTheCalleesOtherSide_AndTheObligationIsMet`). Cyclomatic complexity (CC, strict McCabe over the Trulic source, language-reference §6.6.2) measures how many paths a function has and sets no count of rows: a count can be met by rows that all take the same path.
- **No Dead Contract Members**: Every declared rejection kind must be reachable and demonstrated by at least one verification.
- **Build Enforcement**: The build pipeline fails if any function lacks required verifications or declares rejection kinds without proof. [language-reference §6.6.1](language-reference.md) says which diagnostic each obligation raises and whether a project may override it.

Verifications are used to demonstrate:

- Valid success outcomes (scaled by complexity)
- Expected domain error cases (all declared rejection kinds)
- Legal state transitions

This prevents under-specified or "happy-path-only" domain logic from evolving unnoticed.

### 6. Boundary Parsers (Parse, Don't Validate)

Trulic's fail-fast validation is correct for the domain core but problematic at boundaries where UX forms, APIs, and batch imports need accumulated error reporting.

The language model distinguishes two validation artifacts for each type:

- **Core Validator (`Validate`)**: Fail-fast validation used by Trulic constructors, function boundaries, and the domain core. It stops at the first failure to keep the domain model pure and efficient.
- **Accumulating Parser (`Parse` / `ParseDraft`)**: Gathers *all* validation errors across an object graph and returns a full error list anchored to structural paths. Intended for host-layer UX, API, and batch-import needs; it never changes the core execution model.

Both surfaces are generated from the same Trulic source. The accumulating shape — `ParseError` (`Path`, `Code`, `Message`, `Meta`) and `ParseResult` (`Value`, `Errors`, `IsSuccess`) — is a binding contract:

- **Schema**: `docs/spec/parse-result.schema.json`, versioned in `docs/spec/parse-result.CHANGELOG.md`.
- **Error-code vocabulary**: `docs/parse-codes.md`.
- **Usage**: the "Accumulating boundary validation" section of `docs/usage-guide.md`.

`Parse(input)` accumulates every error; `ParseDraft(input)` validates only present fields for in-progress form input. This enables better UX (all errors at once), stable API contracts (consistent error paths/codes), and complete error reports for imports — without compromising domain correctness. The cross-aggregate-facts half of the boundary story (the Preconditions pattern) is covered in the usage guide §15.1.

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

### 6. Refuse Rather Than Pretend

When Trulic's tooling cannot give a meaningful answer, it refuses rather than producing a misleading one.

Examples of this principle in action:

- **User recursion**: the verifier has no general termination check, so the language rejects user-written recursion outright rather than silently assuming termination.
- **Sampling a raw `String`**: random Unicode sampling gives false confidence on a function whose interesting inputs depend on lexical structure. The language refuses the claim and asks for a constrained alias (`Email`, `CountryCode`, etc.) with a generator derived from its `check` predicate.
- **`Decimal` rounding ops in Z3 discharge**: SMT reals cannot model banker's rounding, so the encoder statically refuses to prove a claim over a `Decimal` rounding-bearing operation; the sampler answers the claim, its badge reads `sampled(N)`, and the refusal still warns. A `rounded` division of a whole number by a positive whole literal is exact, and it discharges (#807).
- **Unprovable claims**: a `verify … forall` claim Z3 reached but could not close is a hard error (`TRULIC3007`), not a polite warning, and it is not sampled. The author must restrict the claim, or wait for the toolchain to widen.
- **A civil label converted to an instant**: a date and a time of day with no zone do not always name one point on the timeline, so `LocalDateTime.at(Zone)` refuses the two cases where they do not. This is the clearest example the language has, and it is worked below.

**The worked example: a label plus a zone is not always an instant.**

`2026-03-29T02:30` in `Europe/Stockholm` never happened — the clocks jumped from
02:00 to 03:00 that morning. `2026-10-25T02:30` there happened twice — they went
back from 03:00 to 02:00. The host pretends in both directions: it throws for the
first and silently picks standard time for the second, and neither answer is one
the caller stated.

Trulic refuses instead, and the refusal is a declared part of the contract:

```trulic emit
module Billing.Refusal

/// The instant a billing day starts at, in the customer's zone.
pure StartOfBillingDay(local: LocalDateTime, zone: Zone): Instant
  rejects DaylightSavingFault
  verify "a gap label and an overlap label each name their refusal" {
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

Three things follow, and no library gives all three.

- **The zone is unreachable by construction.** It arrives as a parameter, so the
  compiler proves it did not come from the machine. The signature renders into
  the doc artifact, and a business reader then sees which zone the rule means.
- **The refusal is written into the contract, not left to the caller.** Prior art
  returns an option value or takes a disambiguation flag; a caller can ignore the
  value, and a test suite need never exercise the flag. Here the two kinds are
  the function's declared contract, and Contract Rejection Obligations (Core
  Philosophy §5, and
  [language-reference §6.6.1](language-reference.md) for what the toolchain does
  with them) ask for a `verify` row producing each one. Those are the three rows
  above: a real gap label, a real overlap label, and the answer each gives.
  Delete a row and the build fails naming the kind (`TRULIC3002`).
- **Refusing is not the only answer offered.** `.atEarlier(zone)` and
  `.atLater(zone)` are total, and choosing one is the author stating a policy
  rather than the tooling guessing. Refuse Rather Than Pretend is about not
  inventing an answer, not about withholding one.

The full rule, with the rows the obligation demands, is in
[language-reference §3.1](language-reference.md).

A `refused` state surfaced to the developer (yellow decoration in the LSP, distinct from `unverified`) is the honest signal that a tool reached a documented boundary. Silent fallbacks corrode trust in the rest of the verification surface.

---

### 7. Always-Up-to-Date Documentation

Trulic separates audiences by artifact. Source code is authored by developers using a syntax tuned for rigour. Living documentation, generated from the same source, is the surface stakeholders read — rationale blocks, `because` clauses, fulfills IDs, and rendered narrative are designed for non-developer comprehension. The two audiences collaborate; they do not both author.

Trulic generates **product-owner-friendly documentation** directly from the same source that produces host-language artifacts.

- **Always Current**: Documentation is derived from the tooling semantic model (types, rules, functions, and verification blocks), so it stays in lockstep with the logic.
- **Verification-Driven Specs**: Verifications are emitted as readable specifications, alongside the domain rules they assert.
- **No Failing Docs**: If a verification fails during execution, the build fails—so published docs are inherently consistent with verified behavior.
- **Two Delivery Channels**: Documentation is delivered through two surfaces, both produced from the same semantic model:
  - **IDE Integration**: XML doc comments emitted into generated C# for IntelliSense. Functions carry a `<remarks>` block listing their verified behaviors.
  - **Static Artifacts**: JSON and Markdown that every `trulic compile` renders. The JSON shape is locked to a versioned schema (`docs/spec/doc-artifact.schema.json`) for stable downstream consumption.

---

### 8. Unify Mechanism, Distinguish Meaning

Trulic unifies the mechanism, distinguishes the meaning. Two constructs that share an underlying mechanism but expose a distinction the language is **about** — capability contract, refusal tier, equality semantics, verification metric — stay distinct, because the distinction is the value. Two constructs that share both mechanism **and** user-visible meaning collapse to one. New features are evaluated on both axes before being added: does this introduce a new mechanism, a new meaning, or just a sibling of something we already have?

This explains, for example, why `pure` / `contextual` / `extern` stay three keywords (distinct capability contracts), why `verify` stay three keywords (distinct refusal tiers), and why `shape` / `entity` stay distinct (distinct equality semantics) — while `check` collapses across attachment sites, intents flatten into a single `IDomainIntent` bag, and division modes coexist under one `/` operator.
