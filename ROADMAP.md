# Roadmap

> [Back to README](README.md)

## Version Roadmap

The language is versioned into incremental milestones. Each version is self-contained and useful. Complex features are split across versions: the syntax is locked in early, heavy analysis is deferred.

**Core principle: strict syntax, deferred analysis.** The MVP compiler parses the full language surface so developers can write `.trulic` files immediately. Heavy static analysis (taint tracking, graph proving, trace fingerprinting) ships in later versions.

| Version | Theme | Highlights |
|---------|-------|------------|
| **v0.1** ✅ | MVP Compiler | Full syntax parsed. Shapes, unions, aliases, traits, pure/contextual functions, transitions (dumb generation), events (`emits *`), decision tables (literals + catch-all), tags (metadata-only), verify blocks (flat obligations), projections. Emit C# + xUnit. |
| **v0.2** ✅ | Arithmetic & Deep Updates | Division & rounding (7 modes), deep path `with` (dot-notation, no indexers), TCC-scaled verification, full collection ops, transition exhaustiveness warnings, implicit input binding facade, `extern` keyword for host-provided functions. |
| **v0.3** ✅ | Full Type System & Event Analysis | Deep path indexers + optimizer, explicit `emits` unions + call-graph analysis, decision table intervals + exhaustiveness, user-defined generics, trait aliasing, physical units. |
| **v0.4** ✅ | Governance & Documentation | Tag propagation + taint analysis + blocking, forbidden transitions, transition graph proving + Mermaid, living documentation JSON, `fulfills`, stdlib (Security, Encoding, Money). |
| **v0.5** ✅ | LSP & Developer Experience | Language server implementation: diagnostics, go-to-definition, hover, completions, document symbols, and semantic tokens for full IDE integration. |
| **v0.6** | Verification Depth & DX | UFCS, trace fingerprinting, replay tokens, mandatory governance transitions, accumulating boundary parsers, BusinessCalendar, hole detection. |
| **v0.7** | Process Orchestration | Sagas with compensations, unified DomainOutcome, data requests/effects, temporal epochs, adapters, lifecycle journeys. |
| **v0.8** | Advanced Verification & Exports | Mutation testing, adversarial fuzzing, Gherkin/DMN export, semantic diffing, auto-structured errors, package manager. |
| **v0.9+** | Platform Expansion | WASM Simulator/WASI, OpenTelemetry, NodaTime, versioned shapes, Set\<T\>, recurrence rules. |

### MVP Simplifications (v0.1)

These features parse full syntax but defer complex analysis to later versions:

| Feature | v0.1 Shortcut | Full Version |
|---------|--------------|--------------|
| Event aggregation | ~~`emits *` blindly passes events up the call stack~~ v0.3: call-graph analysis | |
| Decision tables | ~~Exact literals + `_` only, mandatory catch-all~~ v0.3: interval arithmetic, exhaustiveness | |
| Governance tags | Metadata-only (C# attributes + docs) | v0.4 (taint analysis, flow tracking) |
| Deep path `with` | ~~Shallow updates only~~ ~~v0.2: dot-notation~~ v0.3: indexers + optimizer | |
| Transitions | ~~Dumb generation~~ v0.2: exhaustiveness warnings | v0.4 (graph proving + Mermaid) |
| Boundary parsers | ~~Fail-fast `Validate()` only~~ v0.2: input binding facade | v0.6 (accumulating parsers) |
| Verification | ~~Flat: 1 happy-path + 1 per rejection~~ v0.2: TCC-scaled | v0.6 (traces) → v0.8 (mutation) |
| Collection ops | ~~Basic `.length`, `.add`, `.get`~~ v0.2: full `.map`, `.filter`, `.fold`, etc. | |

> Spec sections are annotated with version tags (e.g., `Since v0.1`) indicating when each feature lands. Features with MVP simplifications note both the initial and full version.

## Future Directions

Proposed enhancements organized by target version. Cross-references point to related issues.

---

### v0.4 Targets

#### [Explicitly Banned Transitions — `forbidden` Paths](https://github.com/trulic/trulic/issues/86)

Allows the `transitions` block to include explicit `forbidden` paths that act as hard compiler constraints, preventing invalid state transitions (e.g., “Shipped” back to “Draft”) even if they would otherwise compile.

> Enables [#84 Governance Transitions](#mandatory-governance-transitions--the-data-sunset-rule), [#85 Lifecycle Journeys](#lifecycle-journeys--multi-step-verifications).

---

### v0.5 Targets

#### Language Server Protocol (LSP) Implementation

Implements a full language server for Trulic, enabling first-class IDE integration via the `trulic lsp` command. Covers:

- Diagnostics (syntax and semantic errors in the editor)
- Go-to-definition for shapes, types, functions, and modules
- Hover documentation for symbols
- Document symbols / outline view
- Basic completions for keywords, known shapes, and functions
- Semantic tokens for rich syntax highlighting

> Enables deeper editor adoption and completes the VS Code extension beyond syntax highlighting.

---

### v0.6 Targets

#### [Execution Trace Fingerprinting — Scenario Uniqueness](https://github.com/trulic/trulic/issues/42)

Changes the TCC satisfaction criteria so that each required scenario must exercise a *distinct* execution trace, preventing redundant tests that game the coverage metric.

> Enables [#82 Mutation Testing](#native-mutation-testing--anti-tautology-engine) and [#23 Adversarial Fuzzing](#adversarial-fuzzing) — three-layer verification quality strategy.

#### [Uniform Function Call Syntax (UFCS)](https://github.com/trulic/trulic/issues/29)

Allows pure functions to be called with dot syntax on their first argument (e.g., `order.Total()` instead of `Total(order)`), improving readability without introducing methods or mutability.

#### [Mandatory Governance Transitions — The “Data Sunset” Rule](https://github.com/trulic/trulic/issues/84)

If a shape contains fields tagged with `@PII` or `@Secret`, the compiler mandates the existence of a transition or function that declassifies or scrubs that shape, guaranteeing compliance (e.g., GDPR “Right to be Forgotten”) is built into the domain model.

#### [“Hole” Detection — What-If Generation](https://github.com/trulic/trulic/issues/80)

The compiler analyzes unions and shapes to flag unhandled business combinations in the documentation, prompting stakeholders to clarify missing requirements even when the code technically compiles.

> Enables [#76 Gherkin Export](#automated-gherkin--bdd-export) — detected holes can appear as “pending” Gherkin scenarios.

---

### v0.7 Targets

#### [Saga & Orchestration Proposal](https://github.com/trulic/trulic/issues/20)

Extends Trulic from a state-validation engine into a process-orchestration engine by introducing contracts, intents, and verifiable saga state machines. Models side-effects as declarative intents (`emit`, `request`, `schedule`) with scenario-based verification that simulates service responses and time.

> Enables [#87 Unified Domain Outcome](#unified-domain-outcome), [#21 Data Requests](#data-requests--the-effect-pattern), [#85 Lifecycle Journeys](#lifecycle-journeys--multi-step-verifications).

#### [Unified Domain Outcome](https://github.com/trulic/trulic/issues/87)

Merges the `emits` tuple and the saga `SagaOutcome<T>` into a single, graduated `DomainOutcome<T>` type. Creates one canonical “commit this atomically” contract that the host runtime handles uniformly.

#### [Data Requests — The Effect Pattern](https://github.com/trulic/trulic/issues/21)

Functions can return a `Request<T>` union (e.g., `NeedUser(id)`) to ask for data without performing I/O. The host fulfills it and resumes the function, keeping domain logic pure and testable.

#### [Native Temporal Epochs — Time-Bound Rules](https://github.com/trulic/trulic/issues/83)

An `epoch` construct that cleanly partitions rules by effective date (e.g., “Tax was 5% before 2024, 7% after”), replacing error-prone nested `if/else` logic on `Moment` capabilities.

#### [Adapter — Safe Import and Validation Layer for Existing C# Classes](https://github.com/trulic/trulic/issues/28)

An `adapter` construct that lets Trulic safely import existing C# classes by reflecting their structure, selectively mapping or renaming fields, enforcing domain-specific types, and applying validation rules.

#### [Lifecycle Journeys — Multi-Step Verifications](https://github.com/trulic/trulic/issues/85)

A `journey` block that strings together multiple transitions and capabilities across time into end-to-end narrative tests, catching holistic lifecycle issues that individual transition tests miss.

---

### v0.8 Targets

#### [Native Mutation Testing — Anti-Tautology Engine](https://github.com/trulic/trulic/issues/82)

During the build, the tooling automatically mutates operators in logic (e.g., swapping `>` for `>=`) and ensures `verify` blocks actually fail—providing mathematical proof that tests defend the code.

#### [Adversarial Fuzzing](https://github.com/trulic/trulic/issues/23)

Generates random inputs to stress-test pure functions, catching edge cases that hand-written scenarios miss. Completes the verification triad alongside trace uniqueness and mutation testing.

#### [Safe Inferential I18n — Auto-Structured Error Data](https://github.com/trulic/trulic/issues/69)

The compiler infers structured error payloads from `check` expressions (extracting thresholds, field names, operators) so frontends receive localizable, machine-readable error data without manual annotation.

> Enables [§3.6.3 Because Clauses](docs/language-reference.md#363-inline-rationale-because-clauses) — `because` clauses feed into the generated error descriptions.

#### [Automated Gherkin / BDD Export](https://github.com/trulic/trulic/issues/76)

Reverse-engineers `verify` blocks into plain-English Gherkin scenarios (`Given`, `When`, `Then`) and includes them in generated documentation.

#### [Visual Decision Model Export (DMN)](https://github.com/trulic/trulic/issues/77)

Emits Decision Model and Notation (DMN) tables or visual flowcharts for `table` blocks, making complex pricing tiers, shipping rules, or compliance matrices visually verifiable.

#### [Semantic Domain Diffing](https://github.com/trulic/trulic/issues/78)

A CLI tool that compares the AST of two versions and outputs a “Business Diff” (e.g., “Added ‘Frozen’ state to Account Status”), making Pull Requests meaningful for non-technical reviewers.

#### [Decentralized Source-Based Package Manager](https://github.com/trulic/trulic/issues/66)

A fully decentralized, source-based package manager where all dependencies are resolved directly from Git repositories and verified through AST-based logic hashing.

---

### v0.9+ Targets

#### [Visualizations & Enterprise Integration](https://github.com/trulic/trulic/issues/74)

Expands generated documentation with DMN export, traceable rationale linking, and live replay documentation where stakeholders interact with compiled logic in real-time.

#### [Interactive Domain Simulator — WASM Export](https://github.com/trulic/trulic/issues/79)

Compiles `.trulic` files into a standalone WebAssembly payload with an auto-generated UI, letting stakeholders experiment with domain logic interactively without the host application.

#### [WASM/WASI Support](https://github.com/trulic/trulic/issues/19)

Compile Trulic modules to WebAssembly for portable, sandboxed execution outside the .NET runtime.

#### [OpenTelemetry (OTEL) Integration](https://github.com/trulic/trulic/issues/22)

The Source Generator injects `Activity.Start()` / `Activity.Stop()` into every generated pure function, making observability always-on without manual instrumentation.

#### [NodaTime as an Optional Backend](https://github.com/trulic/trulic/issues/24)

Allows users to opt into NodaTime instead of system date types for temporal operations.

---

### Versioned Shapes & Inline Migrations

> **Target: v0.9+**

Native support for **Domain Evolution** to solve the “Temporal Coupling” problem, where strict validation rules in new code unintentionally reject valid historical data. By allowing shapes to define explicit versions (e.g., `shape Order v2`) and pure `migration` blocks, Trulic decouples the **Storage Contract** (what was saved) from the **Domain Contract** (what is valid now).

At runtime, a proposed parser would act as a “Tolerant Reader”: it would automatically detect legacy data versions, execute the defined migration logic to upcast them, and deliver a fully validated, current-version object to the domain core. This ensures zero-downtime deployments and keeps business logic pure by eliminating the need for “optional” fields solely to support legacy data.


## Missing Features and Limitations

> All items below are targeted for **v0.9+** unless otherwise noted.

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

