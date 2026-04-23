# Trulic: Domain Logic DSL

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

**Trulic** (from _Truth + Logic_) is a **domain-focused specification language** for expressing business rules and invariants as executable, verifiable logic.

Trulic is **not** a general-purpose programming language. It is designed to implement the **domain core / kernel** of an application: the part that defines what is valid, what transitions are allowed, and how business decisions are derived from inputs.

The intended output is host-language code (for example, C#), embedded inside a larger application that provides infrastructure, I/O, persistence, and orchestration.

---

## What is Trulic?

Trulic is a **Domain-Specific Language (DSL)** for modeling domain complexity. Verification blocks are executable assertions that prevent business-logic drift.

Write critical rules in `.trulic` files, and tooling translates them into host-language artifacts (for example, C#) to execute them.

Most business logic is expressed as `pure` functions. When controlled access to system data is required (such as a frozen "now" time, a correlation ID, or deterministic randomness), Trulic provides `contextual` functions with explicitly declared capabilities.

### Syntax Philosophy

Trulic's surface syntax follows C# conventions wherever possible — semicolons terminate statements, `if` conditions require parentheses, curly braces delimit blocks, and newlines are insignificant inside function bodies.

Where Trulic diverges from C#, it does so because the domain demands it:

- **`pure` / `contextual`** function modifiers replace access modifiers — purity and capability tracking are the relevant distinctions in a specification language
- **`check ... rejects`** constraints on types — data validity is a first-class language concept, not a runtime concern
- **`match` expressions with `=>`** — exhaustive pattern matching is essential for domain completeness
- **`verify` blocks** alongside functions — specifications and their proofs live together
- **`with { field: value }`** immutable updates — domain state is always immutable
- **`table` expressions** — decision tables are a natural domain modeling tool
- **`:` for type annotations and field bindings** — consistent declarative syntax throughout (`field: Type`, `field: value`)

---

## Key Classifications

| Category               | Description                                                                                                                                                                                                                                 |
| ---------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| **Language**           | Trulic is a small, standalone **domain-specific language** with its own syntax, type system, and semantics, focused exclusively on modeling business rules and invariants.                                                                  |
| **Tooling**            | Trulic is translated by a .NET Source Generator into explicit, predictable C# artifacts that live inside a larger application.                                                                                                                  |
| **Domain Guardrails**  | Trulic prevents _domain bugs_ (invalid states, missing data, illegal transitions) by construction. It does **not** attempt to mask low-level runtime defects, which remain the responsibility of the host language and surrounding tooling. |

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

## Curated Examples

The repository keeps a small, non-exhaustive set of examples focused on practical value:

- `examples/Shared.trulic` — shared aliases used by other example modules via imports
- `examples/Core.trulic` — core modeling patterns (traits, transitions, deep updates, decision table, division/rounding)
- `examples/EventsAndProjections.trulic` — write-side event emission and read-side projections
- `examples/Governance.trulic` — typed tags, governance metadata, and sanitization boundaries
- `examples/AdvancedPatterns.trulic` — contextual capabilities, generic envelopes, and bytes usage

---

## Summary

Trulic's goal is **domain correctness**, not universal runtime safety.

It prevents the most costly class of bugs — **invalid business logic** — while deliberately leaving low-level execution concerns to the host language and surrounding tooling.

This keeps the language small, honest, and suitable for long-lived domain cores.

---

## Priorities

Work is tracked as GitHub issues with tier labels rather than a separate roadmap document. Tiers reflect priority, not version milestones:

- **Tier 1** — [high-value, bounded-scope work up next](https://github.com/trulic/trulic/issues?q=is%3Aissue+is%3Aopen+label%3Atier-1)
- **Tier 2** — [important features that complete existing stories](https://github.com/trulic/trulic/issues?q=is%3Aissue+is%3Aopen+label%3Atier-2)
- **Tier 3** — [big bets that expand what Trulic can express](https://github.com/trulic/trulic/issues?q=is%3Aissue+is%3Aopen+label%3Atier-3)
- **Tier 4** — [long-term / ecosystem work](https://github.com/trulic/trulic/issues?q=is%3Aissue+is%3Aopen+label%3Atier-4)

### What's Next

A curated slice of the most impactful near-term work, refreshed quarterly:

- **Static exhaustiveness checking** ([#104](https://github.com/trulic/trulic/issues/104)) — catch missing `match` arms at compile time; foundation for hole detection
- **Enforced code formatter** ([#220](https://github.com/trulic/trulic/issues/220)) — one style, zero bikeshedding; gated in CI
- **Richer LSP** ([#118](https://github.com/trulic/trulic/issues/118)) — hover types, completions, semantic tokens
- **Taint analyzer: cross-module & declassification** ([#117](https://github.com/trulic/trulic/issues/117)) — finish the analyzer that already ships in-tree
- **Property-based verification** ([#200](https://github.com/trulic/trulic/issues/200)) — `verify law` blocks with quantified inputs

---

## Documentation

| Document | Description |
|----------|-------------|
| [Getting Started](docs/getting-started.md) | Quick-start guide, setup, and first example walkthrough |
| [Usage Guide](docs/usage-guide.md) | Practical walkthrough of modeling domains with Trulic |
| [Language Reference](docs/language-reference.md) | Full syntax, type system, functions, verification, events, and tags |
| [Design Philosophy](docs/design-philosophy.md) | Core philosophy and design principles |
| [Architecture & Tooling](docs/architecture.md) | Compiler pipeline, interoperability, and host integration |
| [Generated Docs](docs/generated/README.md) | Living documentation rendered from `examples/` and `stdlib/` |
| [Contributing](CONTRIBUTING.md) | Build from source, run tests, project structure |
| [VS Code Extension](vscode-extension/README.md) | Syntax highlighting for `.trulic` files |

---

## Branding

### Color Palette

| Color Name      | Hex Code | Usage                                                                                                                                                                  |
| --------------- | -------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Luminous Purple | #7C3AED  | The primary structural color. Applied to the emblem's canopy, core syntax keywords (shape, pure, verify), active UI states, and primary hyperlinks.                    |
| Vibrant Emerald | #10B981  | The semantic color of truth. Applied exclusively to passing verifications, valid state transitions, successful terminal output, and type names in syntax highlighting. |
| Purple Tint     | #F5F3FF  | Used for foundational surfaces. Applied as a background wash to group related logic blocks, highlight active IDE lines, and separate documentation sections.           |
| Deep Slate      | #0F172A  | The framing color. Applied to primary narrative typography, dark-mode code backgrounds, IDE window bounds, and structural layout borders.                              |
| Explicit Rose   | #E11D48  | The semantic color of rejection. Applied exclusively to compiler errors, unmet verification obligations, rejected domain transitions, and invalid inputs.              |

---

## License

MIT — see [LICENSE](LICENSE).
