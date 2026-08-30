# Trulic: Domain Logic DSL

<img src="logo.png" alt="Trulic logo" width="96" align="left" />

<!-- mutation-score:start -->
[![Mutation score](https://img.shields.io/badge/mutation-69.2%25-yellow)](https://github.com/trulic/trulic/actions/workflows/mutation.yml)
<!-- mutation-score:end -->

<sub>Only a run that measured every shard refreshes this number: one that loses a shard, a subtree or the surface it writes to fails and leaves the badge where it stood (`WorkflowMutationHonestyTests`). So it is the last COMPLETE run's score rather than the last run's, and it says nothing about when that run was — the history it links to does. Targets are aspirational (🟢 at/above target); see [CONTRIBUTING](CONTRIBUTING.md#mutation-testing).</sub>

<sub>The badge scores `Trulic.Compiler`'s C# against the unit suite `Trulic.Compiler.Tests` alone, so it is a floor on assertion quality rather than a measure of how much of the repo is pinned. See [the mutation blind-spot map](docs/testing/mutation-blind-spot-map.md).</sub>

<!-- mutation-shards:start -->
**All shards: 69%** · **Semantic core (analysis + syntax + codegen-core): 69%**

| Shard | Score | Target | |
|---|---|---:|:--:|
| `analysis` | 63% | 90% | 🔴 |
| `syntax` | 76% | 90% | 🔴 |
| `codegen-core` | 77% | 85% | 🔴 |
| `codegen-docs` | 76% | 70% | 🟢 |
| `formatting` | 49% | 70% | 🔴 |
| `misc` | 75% | 80% | 🔴 |
<!-- mutation-shards:end -->

> [!IMPORTANT]
> **Trulic 0.x is an early preview.** The generated C# ABI, the `Trulic.Runtime`
> ABI, the `trulic.json` schema, and `.trulic` source compatibility may change
> between 0.x releases without a migration path. Pin a single Trulic toolchain
> version across producers and consumers of `.trulic` packages; expect breaking
> changes between preview releases.

**Trulic** (from _Truth + Logic_) is a **domain-focused specification language** for expressing business rules and invariants as executable, verifiable logic.

Trulic is **not** a general-purpose programming language. It is designed to implement the **domain core / kernel** of an application: the part that defines what is valid, what transitions are allowed, and how business decisions are derived from inputs.

The intended output is host-language code (for example, C#), embedded inside a larger application that provides infrastructure, I/O, persistence, and orchestration.

Trulic is built with Trulic: the toolchain's own business rules — verification outcome folding, diagnostic severity policy, obligation arithmetic, CLI and LSP surface decisions — are written as `.trulic` modules compiled into the compiler, verification runtime, CLI, and language server, held at 100% source coverage in CI. Their [rendered documentation](docs/generated/README.md) is committed in the repo.

---

## What is Trulic?

Trulic is a **developer-authored domain specification language**. Developers write `.trulic` source; stakeholders (analysts, product owners, compliance reviewers) read the generated living documentation. The language design centres on making the source rigorous for one audience and the output legible for the other.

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

## What Trulic Guarantees

- Every function terminates. Recursion is rejected.
- Every function is deterministic. Time and identity arrive only as declared
  capabilities, never ambiently.
- A value that exists is valid.
- A function exits only through the rejections it declares.
- A forbidden transition is unreachable, directly and transitively.
- Accepted source compiles. Trulic never emits C# that fails to build or means
  something other than the source.
- Every public function carries the verifications its contract requires, or the
  build fails.
- A verdict is Verified, Failed, Unverified, or Refused. Trulic refuses out loud
  rather than reporting a weaker check as green.
- Verified means the claim holds and no defect is reachable.
- The verifications are themselves checked. `compile mutate` rewrites the logic
  and reports every edit it derives that the verifications fail to catch.
- The documentation is rendered from the same model as the code.
- Nothing documented as shipped is missing, and nothing shipped contradicts the
  spec.

Not guaranteed:

- Defects throw. Overflow, division by zero, and out-of-bounds indexing are
  programmer errors, not domain outcomes.
- I/O, persistence, retries, and raw input validation belong to the host.

Both omissions are deliberate. They keep the language small, honest, and
suitable for long-lived domain cores.

0.x does not meet all of this yet. The mutation badges above are the current
honest number for what they measure, which is one input to this list rather
than a slice of it — the sentence beside them says what, and
[the mutation blind-spot map](docs/testing/mutation-blind-spot-map.md) says what
neither mutation mechanism can reach. A gap between this list and the shipped
behavior is a bug, not a scope decision.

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

error OrderError {
  InvalidStateTransition
}

shape Order {
  Id: Uuid
  Email: Email
  Status: OrderStatus

  example Standard {
    Id: "11111111-1111-1111-1111-111111111111"
    Email: "test@example.com"
    Status: OrderStatus.Draft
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

pure Submit(order: Order, actor: User): Order rejects OrderError
  verify "Order Submission" {
    // Success case - implicit Ok() unwrapping
    (Order.Standard, User.Standard) == Order.Standard with { Status: OrderStatus.Submitted }

    // Error case - using rejects operator
    (Order.Standard with { Status: OrderStatus.Submitted }, User.Standard) rejects OrderError.InvalidStateTransition
  }
{
  match order.Status {
    Draft => return order with { Status: OrderStatus.Submitted }
    _     => reject OrderError.InvalidStateTransition
  };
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

## Documentation

| Document | Description |
|----------|-------------|
| [Getting Started](docs/getting-started.md) | Quick-start guide, setup, and first example walkthrough |
| [Usage Guide](docs/usage-guide.md) | Practical walkthrough of modeling domains with Trulic |
| [Language Reference](docs/language-reference.md) | Full syntax, type system, functions, verification, events, and tags |
| [Diagnostic Codes](docs/diagnostics.md) | `TRULICnnnn` code ranges and the no-renumber stability contract |
| [Design Philosophy](docs/design-philosophy.md) | Core philosophy and design principles |
| [Architecture & Tooling](docs/architecture.md) | Compiler pipeline, interoperability, and host integration |
| [Generated Docs](docs/generated/README.md) | Living documentation rendered from `examples/`, `stdlib/`, and the toolchain's own dogfooded policy modules |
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
