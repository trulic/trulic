# Trulic

A domain-specification language (and the .NET tooling that compiles it) for expressing business rules as executable, verifiable logic. This glossary defines the vocabulary used when discussing the **Trulic language** and the **compiler/runtime** that supports it.

Out of scope: general programming concepts (lexer, parser combinator, AST, source generator, etc.) and the full language reference, which lives in [docs/language-reference.md](docs/language-reference.md).

## Language

### Functions and capabilities

**Pure function**:
The default function kind. Cannot access time, identity, randomness, or any system state — outputs depend only on declared inputs. Marked with `pure`.
_Avoid_: deterministic function, side-effect-free function.

**Structural fold**
A pure function uses [`return fold`](docs/language-reference.md#structural-folds) to compute one value for a finite tree.
Each parent receives the results for its children. The input bounds the traversal.

**Contextual function**:
A boundary function that may read explicitly declared **capabilities** via a `using [...]` clause. Still deterministic given its inputs and capability values. Marked with `contextual`. Who may call one is stated by [`docs/language-reference.md` §4.4](docs/language-reference.md#44-capability-access-in-contextual-functions) and refused as TRULIC2119.
_Avoid_: impure function, effectful function.

**Extern function**:
A domain primitive declared in an `extern module`. The declaring library supplies the private C# implementation.
The generated wrapper is internal for a bare `extern`. A `public extern` makes that wrapper callable from the host.
See [extern functions](docs/language-reference.md#extern-functions) and [ADR-0005](docs/adr/0005-extern-host-implemented-not-host-callable.md).
_Avoid_: FFI, intrinsic, native function.

**Module constant**:
A named, typed value that a module declares with `const Name: Type = value`. The build computes it once from literals, other constants and pure functions, and refuses a cycle (TRULIC2210) or a value it cannot compute (TRULIC2211). See [§4.9](docs/language-reference.md#49-module-constants).
_Avoid_: global, static, configuration value.

**Visibility**:
Who can reach a declaration. Public, library-internal extern and private have
separate import and host-access rules; see [§2](docs/language-reference.md#2-file-structure--modules).
Visibility changes evidence measurements without changing executable logic.
`MutationRatchetTests.VisibilityToggle_InvalidatesMeasurementsWithoutChangingExecutableHash`
checks the public/private function toggle.

**Purity gate**:
The verify-time check (ADR-0005, TRULIC3011) that an extern's host C# implementation contains no impure construct — no banned BCL API (filesystem, network, console, ambient clock/locale, randomness, sync-over-async, reflection, interop), no `unsafe`/pointer/`stackalloc`. Mutable static state is a declaration-shape error (TRULIC4025, ADR-0058) checked in `dotnet build` too. A soundness floor: fixed `error` severity, not overridable via `trulic.json`. Impurity must be modelled as a **capability**, never laundered through an extern.
_Avoid_: linter, style check.

**Capability**:
A named input the host supplies to a contextual function or a transitions block — `Moment` (frozen now), `CauseId` (deterministic causality root), or `Collation` (linguistic text order). Capabilities are *parameters*, never globals or ambient context; at the host boundary they are required, non-nullable inputs (ADR-0011).
_Avoid_: effect, side effect, dependency, service.

**Explicit locale**:
A locale the caller names as a value, never one the machine supplies. Trulic bans *ambient* locale — the purity gate rejects `CultureInfo.CurrentCulture` and the current-culture comparers — but a named locale is an ordinary input. The same rule applies as to `Moment`: the clock is banned, a passed timestamp is not. This is why a locale-sensitive operation stays deterministic and stays `pure`.
_Avoid_: culture, culture-aware, locale-sensitive (unqualified — say ambient locale or explicit locale).

**Case mapping**:
The `toLower` / `toUpper` operation on a `String`, which takes an **explicit locale**. Its purpose is to normalize a grouping key, not to format text for display. It is deliberately *not* a case fold: it does not merge `ß` with `ss`, and it does not decompose `ﬀ`. Trulic offers no case fold, because the host platform exposes no case-folding API and a folding table would be a second, weaker source of Unicode data beside the one NFC already uses.
_Avoid_: case folding, case-insensitive comparison (that is **case-insensitive equality**), lowercasing.

**Case-insensitive equality**:
The `a.equalsIgnoringCase(b)` operation on two `String` values. It is defined as `a.toUpper(Locale.Invariant) == b.toUpper(Locale.Invariant)`, so it is a **case mapping** compared by code point, not a case fold: `ß` does not equal `SS`, and `ς` (the final sigma) equals `σ`, since both map up to `Σ`. It takes no locale. The comparison operators never fold; this named member is the one case-insensitive comparison. [§3.1.2](docs/language-reference.md#312-string-semantics) states its limits and the host case tables it reads; see ADR-0026.
_Avoid_: ignore-case equals, case fold.

### Types

**Typing pass** (also: **type inference**):
The one pass that gives every value of a module its type, its conversion and what each name resolves to, before any other rule reads a type. Every later reader (the analyzers, the emitter, the proof encoder, the docs and the editor) takes its answer. Signatures are written; bodies are inferred. See [§3.15](docs/language-reference.md#315-type-inference).
_Avoid_: type lookup, type resolution (for the pass as a whole).

**Shape**:
A domain record with **structural equality**. Use for value objects whose meaning is defined entirely by their fields (`LineItem`, `Money`, `Flags`).
_Avoid_: struct, record, DTO, value object.

**Entity**:
A record with **identity-based equality** — two instances are equal iff their identity field(s) match. Use for things that must be tracked across time (`Order`, `Customer`). Identity is inferred from `Id` / `{Name}Id`, or declared explicitly with `entity Foo(Field1, Field2) { ... }`. Entity identity is how the language models **sameness**. So `==` means declared equality wherever a type declares one — see [ADR-0021](docs/adr/0021-sameness-is-entity-identity.md) and §3.7.5. A verify row compares an entity the same way, so a field that its expected value writes beside the identity is an error ([ADR-0080](docs/adr/0080-a-row-checks-what-it-compares.md)).
_Avoid_: aggregate, model, identifiable.

**Trait**:
A read-only data contract — a named subset of fields a shape/entity must possess. Implementation is **explicit** (`shape Order : Billable`), never structural/duck-typed. Field aliasing is available via an `implement` block. Cannot carry checks, transitions, or logic.
_Avoid_: interface, mixin, protocol.

**Constrained alias** (also: **type alias**, **alias**):
A primitive given semantic meaning and validated by a `check` predicate. Always valid by construction within Trulic. Declared with `type Name: Base check ... rejects ...`. An inline name (`rejects OutOfRange("message")`) declares a member of the alias's own closed rejection set, scoped as `Name.OutOfRange`. See [Alias rejections](docs/language-reference.md#33-constrained-aliases-validated-types). The expression `Name(value)` is a **landing**. As a `match` subject it is the handling form. That boundary can carry verification rows. See [§6.1.4](docs/language-reference.md#614-alias-construction-verification).
_Avoid_: newtype, branded type, refinement type.

**Union**:
A closed sum type — mutually exclusive variants, exhaustively matched. Declared with `union Name { Variant1, Variant2(Field: Type) }`. A union whose variants all carry data, or some of which do, is a union; a set of bare constants is an **enum**.
_Avoid_: ADT, discriminated union, tagged union.

**Enum**:
A closed set of named constants, exhaustively matched, compiled to a host `enum`. Declared with `enum Name { Member1, Member2 = 5, Member3 as "wire_string" }`: an optional `= <integer>` fixes the host discriminant, an optional `as "<alias>"` is the wire string the boundary accepts and `.Text` renders. A member cannot carry data (TRULIC1011) — a case with a payload is a union variant.
_Avoid_: enumeration type, flags, constant set.

**Function call**:
A declared function takes its arguments after its name, as in `Clamp(raw, lo, hi)`. A module qualifier can precede the name. Labels select parameters and preserve evaluation order, as in `Shared.Clamp(raw, max: hi, min: lo)`. See [ADR-0082](docs/adr/0082-call-declared-functions-by-name.md) and [ADR-0083](docs/adr/0083-bind-call-arguments-by-name.md).

**Value member** (and **call member**):
A built-in member that takes no argument is a value: spelled in PascalCase and written without parentheses, as a field is (`s.Length`, `xs.FirstOrNone`, `m.Keys`, `d.StartOfMonth`), so a field pattern over a scalar reads it with the same spelling (`String { Length: 0 }`). A member that takes an argument is a call, spelled in lowercase with parentheses (`xs.take(2)`). A declaration's own field or case of the same name wins over a built-in member. The old lowercase spelling, or a value written as a call, is `TRULIC2175`, which `trulic compile fix` rewrites.
_Avoid_: property, getter, zero-arity call.

**Error**:
A union whose variants represent domain-level rejection kinds. Same syntax as `union`, distinct keyword to signal intent.
_Avoid_: exception, fault.

### Validity and rejection

**Rejection**:
The single, unified term for any domain-level "no" — type construction refusing an invalid value, a function returning an error, or a verify assertion expecting one. The verbs are `rejects` (declaring) and `reject` (statement).
_Avoid_: failure, throw, exception, error (when describing the act).

**Landing**:
A position where a base value becomes an alias value and the alias's checks run: an annotated `let`, a `return`, an argument, a record field, or `Alias(value)` (ADR-0041). A landing is a call that can reject. In a function whose `rejects` clause carries the rejection a failed check names, it rejects the function; elsewhere, and always inside a lambda, it throws `AliasValidationException`, so it must pass the **landing gate**.
_Avoid_: coercion, cast, implicit conversion (for the act of entering an alias).

**Landing gate**:
The proof that a landing the clause does not carry cannot fail (ADR-0042). `trulic compile` and the editor ask Z3 to prove the alias's checks from the facts in scope; an unproven landing is `TRULIC3020`, a locked error with a counterexample or the fact Z3 does not read. A numeric constant that fails its alias is a **sure failure**, `TRULIC2173`, even under a clause that carries it, and so is a carried landing that no value it can take passes. A proven landing keeps its run-time check, and a throw there is the **soundness alarm**, `TRULIC3021`.
_Avoid_: landing check, landing validation (the run-time check is the alias's `check`).

**`check`**:
A predicate that declares an invariant on a type, shape field set, or transition. Failure produces a rejection. Validation is **fail-fast** in the domain core — only the first failing check is reported.
_Avoid_: validate, assert, guard, predicate.

**`because`**:
A string-literal clause attached to a `check`, a transition or an extern that records the *why* in source. Optional but strongly preferred for compliance-bearing constraints; a `public extern` without one warns (an **extern justification**).
_Avoid_: comment, annotation, note.

**Extern justification**:
The `because "…"` clause of an extern (#1046): what the domain relies on in the host implementation, and why that is believed. Verify vectors check the implementation only on the inputs they name, so this is the trust the rest of the domain rests on. It is not logic: it moves no Logic Hash. A `public extern` without one is `TRULIC3019`, a warning `trulic.json` can raise or silence.
_Avoid_: extern comment, extern docs.

**Rationale block**:
A free-text block at the module level that captures high-level business context. Surfaced in generated docs and in the `<remarks>` of the module's emitted functions class.
_Avoid_: docstring, header comment.

**Statement block**:
The `{ … }` of a function body, an `if` branch or a `match` arm block. Each statement starts with `let`, `return`, `reject`, `emit`, `if` or `match`; a line break inside a statement is whitespace, and `;` is optional. A block has no implicit value: it gives one with `return` ([ADR-0056](docs/adr/0056-statement-and-item-list-separators.md)).
_Avoid_: body expression, trailing expression.

**Item list**:
`match` arms and rows, and a braced field list (`Order { … }`, `with { … }`, `init { … }`, `is { … }`, `example { … }`). A line break or a comma separates two items; a line break continues an item only after a trailing operator ([ADR-0056](docs/adr/0056-statement-and-item-list-separators.md)).
_Avoid_: record literal separators, comma list.

**Decision table**:
A `match` over two or more inputs, `match (zip, total) { (p, q) => r }`: each row has one pattern for each input, and the first row that matches gives the result. An input is a name or a field path, and each input runs once, from left to right. The guide shows the rows as a table ([ADR-0081](docs/adr/0081-match-decides-over-one-or-more-inputs.md)).
_Avoid_: `table` (the retired keyword), tuple match.

**Closed rejection set**:
The rule that a function may only reject with kinds declared in its contract (`rejects`). A function's `check … rejects` and an explicit body `reject` each require a clause that carries the rejection (ADR-0069). The contract is a set: `rejects MathError | WireId.OutOfRange` names whole errors, single members and alias rejections, joined by `|`. A caller propagates a callee's rejections only when the callee's set is inside its own. A landing's rejection counts like a `reject` statement (ADR-0041).
_Avoid_: checked exceptions, error contract.

**Source order**:
The order in which a statement runs what it reaches: each operand and argument once, left to right, as the source writes it. The first rejection or defect ends the statement, and a later operand does not run. A branch of `?:`, a `match` arm, the right operand of `&&` or `||` and a lambda body run only when reached. Generated C#, the evaluator, proofs and mutation runs follow the same order ([ADR-0072](docs/adr/0072-operands-run-once-in-source-order.md)).
_Avoid_: hoisting, early call.

**Defect**:
A programmer error that causes a runtime exception outside the domain rejection contract.
[§3.11](docs/language-reference.md#311-defects-vs-rejections-adr-0009) defines the closed set.
A proof must rule out defects across its domain. A sample can expose a defect only on an input it tries.
See [ADR-0009](docs/adr/0009-defects-throw-verified-means-defect-free.md).
An emitted bounded-integer comparison with a literal outside the 64-bit `Integer` runtime range is `TRULIC2054` before it can reach the host compiler.
_Avoid_: exception, panic, fault, error (reserve **rejection** for domain-level "no").

### State machines

**Transitions block**:
A `transitions { ... }` block on the type whose value is the state: inside a union (the whole value is the state) or `transitions on <StateField> { ... }` inside a shape/entity. It declares the valid state-machine arrows (`Submit: Draft => Submitted`). When a union declares the arrows, multiple records can [share its graph](docs/adr/0130-share-a-unions-transition-graph.md). May carry `init`, `check`, `with`, `using [...]`, `never` claims, named `verify` blocks, and per-transition `because`. A state a transition lists no arrow from is refused with the block's own `NotAllowed(State, Command)`. See [ADR-0039](docs/adr/0039-transitions-on-the-state-type-never-claims-and-a-block-owned-refusal.md) and [ADR-0053](docs/adr/0053-domain-governance-explicit-restoration-and-living-docs.md).
_Avoid_: state machine, FSM, lifecycle (use these for the *concept*, "transitions block" for the construct).

**Never claim**:
A `never From => To because "..."` claim that no arrow goes from `From` to `To` (`TRULIC2020` when one does), or a `never ever From => To` claim that no route of any length does (`TRULIC2026`, which prints the route). Both are errors when false.
_Avoid_: blocked transition, denied transition, banned path.

### Verification

**Verify block**:
The `verify "Name" { ... }` construct attached to a function, alias, or `transitions` block that lists executable assertions. An optional `because` clause explains the examples or claim. A function's blocks go last inside its body and never run with it. The subject determines which row forms apply; see [§6.1](docs/language-reference.md#61-the-verify-block).
_Avoid_: test, spec, unit test.

**History**:
A concrete example in a machine's `verify` block. Each `then` step acts on the state from the previous step. An `and` step checks a query and keeps that state. A flow history uses `given` and `expect` to check one transaction by identity. See [§3.6.1](docs/language-reference.md#361-declarative-state-transitions-transitions-block).

**State search**:
The search that a build makes for the states of a machine. It takes every command and fact from each legal start and compares whole records. A state **occurs** when a history enters it, **cannot occur** when a complete search finds none (`TRULIC3028`), and is **not reached** when the search left something out. A sampled history of [exploration](docs/language-reference.md#6105-explore-transition-histories) never shows that a state cannot occur. See [ADR-0132](docs/adr/0132-search-every-state-of-a-machine.md).
_Avoid_: model checking, unreachable state (that is the arrow graph alone, `TRULIC2021`).

**Host check**:
A C# test that runs the same steps against a rule and the host code around it, with the package `Trulic.HostTesting`. After each step it compares the answer, the saved state and the events. A **case** is the steps that run in order from one entry of the `transitions` block. A **difference** is a part where the host does not follow the rule. A case has no verdict when its host cannot be reset, run or read, or does not name a field. It tests the host, and gives no evidence for the rule. See [ADR-0116](docs/adr/0116-check-a-host-in-its-own-tests.md).
_Avoid_: conformance test, model-based test, verification.

**Verification obligation**:
The minimum evidence that every project must supply for success rows, rejections and live outcomes. Visibility changes the own-row obligation; the canonical requirements and caller-evidence boundaries are in [§6.6.1](docs/language-reference.md#661-contract-verification-obligations).
_Avoid_: coverage requirement, test obligation.

**Obligation map**:
The per-function counts of the verification obligation (#204), judged by the obligation diagnostics. The CodeLens shows the complete counts; documentation presents the summary described in [§2.2.5](docs/language-reference.md#225-what-the-rendered-pages-add).
_Avoid_: coverage report, coverage percentage.

**Outcome obligation**:
Every live outcome of a reported owner owes a verified row, a proven claim or a sampled run (`TRULIC3005`). The [owner and entry-domain rule](docs/language-reference.md#outcome-owners-and-entry-domains) defines the population and reachability. A row credits the outcomes its subject runs, including calls to helpers. Dead outcomes (`TRULIC3022`) owe no row. See the [caller diagnostic history contract](docs/language-reference.md#caller-diagnostic-history) for advisory former row labels.
_Avoid_: trace distinctness, distinct traces (the retired count).

**Cyclomatic complexity** (CC):
A source measure of paths that sets no number of rows, with an optional project ceiling. [§6.6.2](docs/language-reference.md#662-cyclomatic-complexity-cc) defines the function measure; [outcome owners](docs/language-reference.md#outcome-owners-and-entry-domains) defines the other owners.
_Avoid_: TCC (the retired name).

**Forall claim**:
A universal verification claim, written `verify "label" forall (…) [where …] { … }` on a function or in a `transitions` block. A value assertion applies where its calls return. A rejection assertion checks the subject’s outcome before that restriction. The [prover](docs/adr/0047-internal-smt-solver-and-z3-cross-check.md) attempts it first. When proof is unavailable, the sampler can try examples, boundaries and random inputs. Its badge is **Proven**, **Sampled(N)**, **Failed**, **Unverified** or **Refused**; see [the discharge states](docs/language-reference.md#693-four-state-outcome).
_Avoid_: proof, conjecture (removed keywords).

**Law**:
A row of a function's forall claim written `assert <condition>`: a `Boolean` that must hold for every input, which applies the subject with `it(…)` as often as it needs. It has no row call, so its domain is the bindings and the `where` clause. See [§6.9.8](docs/language-reference.md#698-laws-assert).
_Avoid_: property row, predicate row.

**Proven**:
The badge of a forall claim that holds throughout its domain, including defect-freedom.
Each assertion has a reachable input. The written filter must return a Boolean on every input the binding types admit.
A [verified result](docs/language-reference.md#693-four-state-outcome) alone can also mean that a sample passed.

**Sampled(N)**:
The badge of a forall claim for which every assertion passed on at least N admitted samples after a proof refusal.
A completed sample that misses an assertion leaves the claim **Unverified** unless another case fails.
See [ADR-0065](docs/adr/0065-evidence-for-each-sampled-assertion.md).

**Discovered property**:
A statement that Trulic found true of the current code and that no author requires, such as the **discovered limit** “every fee is at most 490”. It has a proof and a separate run, and it says nothing about what the policy requires. It never counts as a **Forall claim** or as **Evidence** of an outcome. See [§6.10.8](docs/language-reference.md#6108-discover-limits) and [ADR-0133](docs/adr/0133-discovered-limits.md).
_Avoid_: inferred requirement, suggested claim, invariant.

**Evidence** (of a decision outcome):
What establishes that a decision outcome of a reported owner is exercised, strongest first (#1276): **by example** (an executed verify row took it), **by proof only** (a proven forall claim's domain reaches it), **sampled only** (a sampled claim's run took it), **unverified only** (an `Unverified` row, one whose run threw, took it: the report counts it, and it meets no obligation, #1281) and **dead** (Z3 proves no legal input reaches it). Source coverage credits each outcome with the strongest kind and reports the **mix**, the count per kind, never a bare percentage. A failed row also takes an outcome and meets no obligation; the docs keep both kinds ([ADR-0076](docs/adr/0076-lead-each-module-with-what-its-build-establishes.md)). See [docs/coverage.md](docs/coverage.md#what-a-proof-covers).
_Avoid_: coverage percentage, proof coverage.

**Dead outcome**:
A decision outcome Z3 proves no legal input reaches under the [owner and entry-domain rule](docs/language-reference.md#outcome-owners-and-entry-domains). The verifier reports `TRULIC3022` and `trulic compile fix` removes the outcome where the result still analyzes. Both keep the [arms a proof needs](docs/language-reference.md#473-semantics--tooling-guarantees). An outcome the solver cannot decide stays owed.
_Avoid_: unreachable branch (unqualified), unused arm.

**Domain pattern** (also **template**):
A maintained, copyable `.trulic` module (e.g. Money) scaffolded into a project via `trulic init --pattern <name>` and owned by the adopter from the moment of copy. Safe because verification travels with the source: the copy carries its checks, verify rows, and proofs, discharged by the adopter's own build. Distinct from the **stdlib**, which contains only what users cannot author (extern modules). See ADR-0015.
_Avoid_: stdlib module, library, snippet.

**Subject** (of a verification block):
The declaration a verification block is attached to. Functions and transitions expose the **`it`** application described in [§6.1.2](docs/language-reference.md#612-the-it-subject-adr-0012). A function row applies its subject with its leading `(…)`; `it(…)` belongs inside an expectation or a **Law**. An alias verification exercises construction under [§6.1.4](docs/language-reference.md#614-alias-construction-verification).
_Avoid_: target, receiver, function under test.

**Witness**:
A passed verify row whose execution demonstrates an existential claim concretely — e.g. a row that executes a rejection kind proves that kind producible. Where a witness exists, a verification condition may be discharged from it (`Verified`, reason `witness`) without touching the solver; symbolic discharge is the fallback for claims lacking one.
_Avoid_: example, sample, evidence.

**Refused** vs **unverified**:
Distinct states. **Refused** means the toolchain reached a documented boundary and explicitly declined to discharge the claim (yellow signal in LSP). **Unverified** means the toolchain has no certified answer, including an unattempted claim, an unsupported execution form, or operational loss. An encoder discharge can refuse a form while the public result is Unverified; see [the language reference §6.9.2](docs/language-reference.md#692-discharge). Silent fallback between them is not allowed — see the "Refuse Rather Than Pretend" principle.

**Refusal boundary**:
The documented line where the encoder declines a claim instead of guessing at it. A refusal is a deliberate position, never an accident: an encoding the solver cannot decide reports **unverified**, which fails the build, so a stated decline is the safer of the two. Widening the boundary is therefore a design act with its own ADR, not a repair.
_Avoid_: unsupported, not implemented, limitation.

**Mutation analysis**:
The adversarial instrument that measures a declaration's **distinguishing power**: derive **variants** of its executable logic and observe whether the verification surface tells them apart. Detects under-constraint (verifications that fail to pin behavior), never wrong-constraint — an assertion transcribed from flawed output distinguishes variants perfectly. See [ADR-0019](docs/adr/0019-mutation-analysis-native-model.md).
_Avoid_: mutation testing, anti-tautology engine (verify rows are not tests; the claim is a lower bound, not a proof).

**Variant**:
A program derived from the source by one deliberate semantic edit at an executable code root — an operator swap, a rounding-mode flip, a rejection-kind substitution, a guard deletion, an argument transposition, a new order of two arms. Carries a new Logic Hash by construction. Generated only from executable logic, never from specification expressions (verify rows, `example` values, tag arguments).
_Avoid_: mutant (reserve Stryker vocabulary for export seams).

**Distinguished** / **indistinguishable** (variant):
A variant is **distinguished** when the toolchain separates it from the original — a valid oracle row fails, a defect surfaces, or semantic analysis rejects it (the last reported as its own kind). An **indistinguishable variant** is one no valid oracle row separates from the original: concrete evidence that a declaration's verification surface under-constrains its logic.
_Avoid_: killed, survived, surviving mutant.

**Oracle** (of a variant):
The verify rows entitled to judge a variant — those whose expression closure excludes the edited symbol. Entangled rows are disqualified per variant and counted; a subject whose rows are all disqualified has **no independent oracle**, itself a reported finding.
_Avoid_: test suite, killing tests.

**Core-IR evaluator**:
The canonical interpreter of Trulic: it runs pure Trulic over the lowered Core IR with the runtime's value semantics, and gives a verify row the evidence the emitted C# gives. Sampling after a proof refusal and the build's judgement of a constant landing (`TRULIC2173`) run on it too. A construct it does not run, host code, or a spent step or call-depth budget is a **refusal**: the caller runs compiled C# instead, and the refusal says nothing about the row. Mutation runs a variant of a pure scope on it once the scope's baseline rows give the emitted evidence on it. The editor's live mutation and live verification run the rows of a pure import closure on it too, so neither compiles anything. See [ADR-0049](docs/adr/0049-core-ir-evaluator.md).
_Avoid_: interpreter (unqualified), simulator, schema (the retired mutant schemata).

**Equivalent variant**:
A variant judged equivalent by proof or exhaustive comparison, excluded from distinguishing-power measurement. The evidence kind remains explicit. [ADR-0019](docs/adr/0019-mutation-analysis-native-model.md) defines shared-fault comparison, sampled evidence and refusal. A final refusal stays **indistinguishable** with its diagnostic code and cause. A new order of two arms or checks that no input is known to decide is not measured.
_Avoid_: equivalent mutant.

**Business decision**:
A question about the intended behavior of one or more rules or examples. It stays open until the author records an answer, a date and a reason. Settlement says what the business expects. Verification checks the implementation against the specification. See [Business decisions](docs/language-reference.md#226-business-decisions).

**Approval**:
A person's acceptance of one example, verification block or claim that belongs to a settled business decision. It lasts while the inputs, the expected result, the dependencies and the observed result stay the same. A change to the answer asks for a new review of the decision and leaves the approval alone. An approval gives no evidence about the rule and no authorization in the host. See [Approval of an example](docs/language-reference.md#approval-of-an-example).
_Avoid_: sign-off, review (which compares a rule or an example with the answer too).

**Logic Hash**:
The semantic identity of a named top-level declaration (function, shape, entity, union, …) — a content hash over its declaration in the Typed IR (spans, comments, doc comments, business decisions, `because` and rationale text stripped), folded across its transitive call-closure. Its `verify`, `forall` and `example` blocks enter only the specified hash, which mutation evidence keys. Two declarations with the same Logic Hash have identical executable logic. Computed per declaration (`LogicHasher.ComputeTargetHashes` keys every named declaration as `Module.Decl`), so the targeting key covers transition rows and rows of facts — which group under their owning shape / entity / union — not just function verifies. The proof cache and LSP affected-verify targeting use this hash ([§6.7](docs/language-reference.md#67-logic-hash)). Evidence measurements also track visibility and row dependencies.
_Avoid_: checksum, fingerprint (reserve "trace fingerprint" for the distinct runtime-execution hash).

**`fulfills`**:
A clause linking a supported verification block, function, or transition to external specification references (issue IDs, URLs). Its owner restrictions are defined in [§6.8](docs/language-reference.md#68-the-fulfills-keyword-requirement-traceability).
_Avoid_: traces, references, satisfies.

**Affected-verify targeting**:
The discipline of re-running only those verifies whose target declaration's transitive Logic Hash changed in the current edit (#276) — the target being the function, alias, shape, entity, or union the verify groups under. Underpins the LSP live-feedback latency budget — most edits leave most of the workspace's Logic Hashes untouched, so unaffected entries hit the proof-discharge cache. Distinct from the recorded call/outcome evidence that source coverage reads for the [outcome obligation](docs/language-reference.md#outcome-owners-and-entry-domains). See [ADR-0004](docs/adr/0004-live-verification-lsp-integration.md).
_Avoid_: incremental verification, dirty-set tracking.

### Events, read models, and governance

**Flow**:
One command and the facts its events cause across machines. Each keyed fact group uses `by` to select an entity by its full identity.
The domain determines the route. One host supplies the instances and commits their changes and outgoing events together.
A history demonstrates one run. See [ADR-0092](docs/adr/0092-one-transaction-for-keyed-facts.md).

**Read model**:
A fold over an event stream that produces a state or stops at the first rejection. It uses a shape's `transitions` block with a fact group headed by the event union's name, `EventUnion { Variant evt: _ => with { ... } }`, folded from an `init { ... }` record. Each variant is a fact and needs a handler (`TRULIC2029`). The `projection` declaration it replaces is retired (`TRULIC2160`; `trulic compile fix` merges it).
_Avoid_: reducer, projection, view.

**Typed tag**:
Governance metadata on a declaration, such as `@PII` or `@Secret`. A marker with `propagates` follows data dependencies. A marker with `redacts` hides sample values in the guide and in the hints, help and counterexamples of a build. A marker with `propagates blocks [Public]` prohibits a write of that data to a field, parameter or return with `@Public`. Names alone grant no protection. On a shape or an entity a redacting tag hides the value of each field. The text of a record, a case or a command hides each field with a redacting tag. On a function declaration a redacting tag protects the implementation in the guide. See [§9](docs/language-reference.md#9-typed-tags--governance-metadata).
_Avoid_: annotation, sensitivity label, classification.

### Architecture vocabulary

**Guarantee**:
A property Trulic holds to for a program and for the tooling around it — termination, determinism, validity by construction, closed rejection sets, honest verdicts, correct emission, documentation that matches. The canonical list is "What Trulic Guarantees" in [README.md](README.md). Review each change against this list. A violation is a bug.
On a generated module page, **Guarantees** lists the author's universal claims. Read the verdict beside each claim to see whether the build proved it, sampled it, or found a failure.
_Avoid_: promise, pledge, commitment (as the noun for this concept). The plain verb is fine — "§3.7.5 promises ascending key order" states what the spec says.

**Functional Core / Imperative Shell**:
The architectural pattern Trulic enforces — Trulic owns deterministic domain logic (core); host code owns I/O, persistence, orchestration, and input validation (shell).

**Boundary parser**:
A generated parser that reports errors at their input paths. `Parse` checks the full input. `ParseInput` checks supplied fields and returns an `Input<T>` for a later full parse. For a constrained alias, `Create` checks a base value and returns the first rejection or the alias. See [typed .NET calls](docs/language-reference.md#46-typed-net-calls).
_Avoid_: parser, validator (qualify as boundary parser).

**Living documentation**:
The pages that `trulic compile` writes to `docs/generated` and the XML comments on the generated C# come from the same model as the host code. The build replaces the folder as a unit. If the write fails, the build exits 1 and any previous pages are stale. Each page reports the claim results from the build that wrote it, even when that build failed. See [publication](docs/guide/getting-started/README.md#publication). `dotnet build` verifies nothing and writes only the XML comments, which state no claim.

**Language guide**:
The short topics about the language that `trulic guide` prints from the installed CLI, without a project or a network. Its text is [the language guide](docs/guide/language/README.md) ([ADR-0115](docs/adr/0115-the-language-guide-ships-in-the-cli.md)). The bare word *guide* means the living documentation of a system.
_Avoid_: tutorial, help (that is `--help`).

**Release record**:
The file that `trulic release` writes beside the package of a domain library. It binds the package to the living documentation of the same `.trulic` files, settings and `impl` code by their digests. The checks it names ran on a verification build, not on the DLL in the package (ADR-0112).
_Avoid_: attestation, signature (the record is not signed).

## Compiler and runtime

**Orderability**:
The recursive analysis decision that permits a type as a `Set` element, a `Map` key or a
`sort` or `groupBy` selector result. Shapes order fields lexicographically in declaration
order. Unions order variants in declaration order, then payloads recursively.
Generated `IComparable<T>` provides the runtime mechanism; analysis decides
eligibility for each concrete use. Source relational operators remain
scalar-only. See [ADR-0036](docs/adr/0036-orderable-values-for-maps-and-sort.md).
_Avoid_: comparability (when the language decision is meant), sortable type.

**Module analysis set**:
The per-run owner of full semantic analysis. It builds one analysis for each module of the run against the complete closure, and each analysis types its module once, so every pass over the set reads the same typing. It keys modules by object identity, so a foreign instance cannot borrow an analysis.

`SemanticAnalyzer` gives each pass the owned analysis for its module. `BuiltInConstructorAnalyzer` and `BoundNames`, which the undefined-reference pass reaches, build a narrower analysis with `BuildWithoutCallReturnTypes`.

**Typed IR**:
The immutable, typed tree of a module (`Trulic.Compiler.Hir`, `BoundModule`) that keeps each domain construct as written and records what each node resolves to, its type and its implicit conversions. One typing pass per module builds it. Analysis, documentation, the language server and the SMT encoder read it. See [ADR-0048](docs/adr/0048-typed-hir-lowered-core-ir-and-runtime-internal-quarantine.md).
_Avoid_: rewritten tree, typed table.

**Core IR**:
The typed IR lowered to explicit tests, bindings and state machines (`Trulic.Compiler.CoreIr`, `CoreModule`). It keeps no domain construct. Code generation writes every value of the emitted C# from it. See [ADR-0048](docs/adr/0048-typed-hir-lowered-core-ir-and-runtime-internal-quarantine.md).

**`TRULICnnnn`**:
A stable, append-only diagnostic code. Ranges: `1xxx` syntax, `2xxx` semantic, `3xxx` contract (verification obligations), `4xxx` config. Codes are never reused or renumbered — they are part of the user-facing contract via `trulic.json` and `.editorconfig`. See [docs/diagnostics.md](docs/diagnostics.md).

**Runtime ABI**:
The pinned public surface of `Trulic.Runtime` (`Option<T>`, `Result<T, E>`, `TrulicList<T>`, `TrulicMap<K, V>`, `ValidationError`, `DomainOutcome<T>`, `IDomainIntent`, `IDomainEvent`, `TrulicTagAttribute`). Plumbing that generated code and the verification runtime (`Trulic.Verification.Execution`) call lives under `Trulic.Runtime.Internal` and is not host API. Enforced via `PublicAPI.Shipped.txt` + analyzer; behavioural invariants beyond signatures are guarded by `RuntimeAbiTests`. Any change is a breaking change for every consumer.
_Avoid_: runtime API, public API (qualify as Runtime ABI).

**Verification runtime**:
The executor that runs every verification kind (`verify` (with or without `forall`), whole-module VCs) against the emitted domain code and reports results as `TRULIC3xxx` diagnostics. It coordinates verification in-process, discharges eligible ground linear, boolean, exact-`Decimal`, and bounded UF queries through a pure-C# internal SMT solver (verified against Z3 via SAT self-validation and `TRULIC_SMT_SOLVER=cross-check`), and runs fallback native Z3 checks in reusable child processes with an external watchdog. Singular and definite — there is one, and it is the only execution surface: no xUnit is emitted, and `dotnet build` never runs it (ADR-0016). It reaches users through four **verification surfaces**. See [ADR-0002](docs/adr/0002-unified-verification-runtime.md) and [ADR-0047](docs/adr/0047-internal-smt-solver-and-z3-cross-check.md).
_Avoid_: verification runner, test runner, spec runner.

**Verification surface**:
A place a verification result reaches a person. There are four: the LSP at edit time, `trulic check` for quick CLI feedback, `trulic compile` at gate time, and the test surface (Test Explorer, `dotnet test`, Rider) at development time. Only `trulic compile` runs every tier, so only it enforces. In the editor, the LSP runs rows-only live mutation in memory after idle edits and states that tier boundary on hover, while proof and equivalence mutation tiers remain build-only ([ADR-0046](docs/adr/0046-live-editor-mutation-evidence.md)). `trulic check` runs parse/semantic checks and concrete `verify` examples for affected edits or named rules, reports fresh results, reused results, unselected rules, and omitted checks, and leaves source, docs, and the mutation baseline untouched ([ADR-0118](docs/adr/0118-focused-cli-checks.md)). The test surface runs the `verify` tier and states the boundary rather than hiding it — a `verify … forall` claim appears there as an explicit skipped row. `dotnet build` is deliberately not a surface. See [ADR-0016](docs/adr/0016-verification-channels-not-dotnet-build.md) and [ADR-0025](docs/adr/0025-test-surface-on-microsoft-testing-platform.md).
_Avoid_: channel, integration, reporter.

**`trulic check`**:
The non-gate CLI feedback command ([ADR-0118](docs/adr/0118-focused-cli-checks.md)): checks parse and semantic errors (`--errors-only`) and runs concrete `verify` examples for the rules an edit affects or for named rules, types, or modules (`--callers`, `--example`, `--line`, `--all`, `--fresh`, `--explain`). Pure rules run on the **Core-IR evaluator** with compiled fallback for `extern` modules or refused rows. Uses a hash-keyed snapshot under `.trulic/check-cache/` (seeded by `trulic compile`, never read by it) to reuse unchanged results, print one dependency path per affected rule, and widen to all own examples when the affected set is uncertain. `--explain` lists reused and recomputed examples with each invalidation reason (changed Logic Hash, edited example, changed settings, new toolchain, missing result, forced fresh, or unknown reason) while keeping protected values and labels out. Never modifies source, `docs/generated`, or `mutation-baseline.json`, and never stands for `trulic compile`.

**`trulic compile`**:
The build (#922): the one CLI command that analyzes the whole system, executes every verification through the verification runtime, runs the mutation step, renders the docs into `docs/generated` and writes the [CI reports](docs/guide/getting-started/README.md#ci-reports) that `--report` requests. By default, `failed` and `unverified` stop the build. An optional refusal gives a warning. `verify.failOn` in `trulic.json` replaces that set (`[]` is the empty set; `sampled` may join it). Locked errors still stop the build, including [incomplete decisions](docs/language-reference.md#473-semantics--tooling-guarantees), an empty assertion domain and a confirmed defect in a forall claim ([§6.9.7](docs/language-reference.md#697-the-run-checks-z3s-answer)). A failed or unverified `verify` row prevents mutation analysis of its declaration and fails the build even with `[]` ([ADR-0067](docs/adr/0067-one-verification-standard.md)). The verdict names any states the build excluded. A failed claim still renders, with its badge, before the build exits 1 (#939). `trulic compile fix` applies the automatic fixes and the formatter. Replaces v0.1's `compile run` and the `compile check`, `verify`, `docs`, `emit`, `format` and `mutate` commands.

**Gate command**:
A CLI command a pipeline gates on, so its exit code must report what the run measured: `trulic compile` and `trulic compile fix --check`. A system that holds no `.trulic` file is the config error `TRULIC4014` for every command, because a renamed or emptied tree would otherwise read as a pass. `trulic compile fix` without `--check` is not a gate command — it rewrites the sources rather than giving a verdict. This repository's CI runs both in one required job, `trulic`: `trulic compile fix --check`, a cold `trulic compile --update-baseline`, then a check that `docs/generated` and each member's `mutation-baseline.json` match what that build wrote, so a stale mutation baseline fails as stale docs do; `release.yml` runs it before it drafts a release and attaches the rendered `index.html` as `trulic-docs-<tag>.html`.

`trulic compile` runs mutation analysis even when the system has no Mutation baseline. A build fails if it cannot run mutation analysis.
_Avoid_: check command, CI command.

**Measurement loss**:
What the mutation step of a build lost, as one value the build reads. Four shapes: `VariantsLost` (the harness dropped a variant before anything judged it), `NothingAssessed` (the assessed denominator is empty and a no-independent-oracle variant is part of why), `NothingDerived` (the catalog derived no variant, so the run measured its own reach) and `NoLoss`. A variant the type system rejected or the comparison established as equivalent leaves the denominator carrying evidence, so a denominator only they empty is `NoLoss`. The first two fail the build. See [ADR-0019](docs/adr/0019-mutation-analysis-native-model.md).
_Avoid_: lost tier, missed variant, skipped variant, lost measurement.

**Variant outcome cache**:
The executed rows of each mutation variant, stored in `.trulic/mutation-cache/` under the system root and keyed by the toolchain, the process globalization (ICU version and invariant mode), the mutated declaration's Logic Hash, the selected rows, and each row subject's logic with its spec blocks. A variant whose scope (the mutated module, its importers, what they import, and the modules of the externs that give its errors `Unexpected`) has extern host C# is not cached, because host state can make an outcome depend on the order of the rows. It replaces only the execution of the rows; the classification runs every time. Distinct from the proof cache, which stays out of variant runs. See [ADR-0037](docs/adr/0037-mutation-variants-share-one-load-and-a-cache.md).
_Avoid_: mutation cache (ambiguous with `mutation-baseline.json`).

**Mutation baseline**:
The optional `mutation-baseline.json` in a project's folder; in a workspace, each member has its own. It stores each declaration's Logic Hash, rows hash, exact verdict counts and typed evidence for each variant. It also names the edit catalog. A build measures declarations with changed hashes, omitted entries, a different catalog, or missing current evidence. A missing file names no declarations. `trulic compile --update-baseline` writes it. See [ADR-0019](docs/adr/0019-mutation-analysis-native-model.md).
Executable owner identities remain separate from declaration hash keys and recorded claim hosts; see [the generated evidence rule](docs/coverage.md#generated-evidence-blocks).
_Avoid_: mutation cache, ratchet file.

**Rows hash**:
A hash of the declaration's own specification blocks and those of each caller that can judge its variants. It includes the Logic Hash of each such caller and of the names the blocks reference. It also covers the specifications of types that supply named examples, including nested examples. A caller or a named example can change which inputs reach a declaration even when every row stays the same. The build also includes untaken outcomes that exclude variants. The editor matches the source inputs to that measurement.
_Avoid_: spec hash, test hash.

**Mutation equivalence evidence**:
A comparison of a variant with the original over the declared input domain. Z3 compares their modeled fault domains and successful observations. Deterministic sampling compares shared inputs and retains counts, loss, seed, boundary inputs and input digest. Samples can expose a difference. Agreement on samples alone leaves a survivor. See [ADR-0019](docs/adr/0019-mutation-analysis-native-model.md).
_Avoid_: human acceptance, forgiven survivor.

**Mutation results**:
The current build’s measurements and the projects or declarations it skipped. The build writes them to `.trulic/mutation-results.json` under the project's folder (gitignored), and a workspace compile also under the workspace folder with every member's results, for the language server: the hover's full-tier mutation counts, `TRULIC3017` diagnostics, and the quick fix that inserts the input of a validated row with a blank result ([ADR-0086](docs/adr/0086-editor-drafts-leave-the-result-to-the-author.md)). A skipped check replaces the previous measurement. A build entry counts only while the editor's hashes of its declaration match the measured ones, and outranks live editor mutation for identical hashes. When edits move past the build, the language server computes rows-only live mutation evidence in memory for hover without writing `.trulic/mutation-results.json` or `mutation-baseline.json` ([ADR-0046](docs/adr/0046-live-editor-mutation-evidence.md)).
_Avoid_: mutation cache (that is the variant outcome cache).

**Docs render**:
The documentation of the whole system, which every `trulic compile` writes into `docs/generated` under the root in the formats `docs.formats` names (Markdown by default; JSON and the single HTML page, `index.html`, on request). The JSON shape is pinned to `docs/spec/doc-artifact.schema.json` for stable downstream consumption.

**Evidence summary**:
The opening of each module page: what the current build establishes for the module. It gives the build verdict, then examples, `forall` claims, outcomes, mutations and trust entries, each by result and never combined into one score. An outcome that an example reached and failed stays apart from one that no example reached ([ADR-0076](docs/adr/0076-lead-each-module-with-what-its-build-establishes.md)).
_Avoid_: score, health.

**Trust report**:
What a module's claims rest on, which every docs render lists per module and the HTML page lists for the whole system (#1047). Five kinds: an **extern reached** with its extern justification, a `forall` claim **refused**, a claim only **sampled**, a verify block that observes a **contextual default** capability, and an **unresolved comparison** after mutation sampling. Coverage and mutation figures are not part of it; [Rendered evidence](docs/language-reference.md#612-mutation-analysis) places them. A module with none says "No trust entries".
_Avoid_: risk list, assumptions (a proof's assumptions, `TRULIC3018`, are a different thing).

**Project**:
One compilation unit ([ADR-0050](docs/adr/0050-projects-references-and-workspaces.md)): one `trulic.json` and every `.trulic` file under its folder except files in `bin/`, `obj/`, `.git/` and `node_modules/`, the files its `exclude` globs match, and the folders of other projects. A command acts on the project of the first `trulic.json` at or above the folder it runs in (the search stops at a folder that holds `.git`). A project compiles to one host unit, in .NET the assembly of the `.csproj` in its folder; `dotnet build` compiles the same modules for it as `trulic compile`, and its `<ProjectReference>` items must match `references` (`TRULIC4020`). By default (`"layout": "library"`, [ADR-0058](docs/adr/0058-standalone-domain-library-boundary.md)), a project is a **standalone domain library** that accepts only `.trulic` modules, required SDK build infrastructure, and declared `extern` implementation files (`TRULIC4024` rejects undeclared C# inputs, `TRULIC4025` rejects unrelated declarations in an `impl` file; both are locked errors). Setting `"layout": "in-host"` allows handwritten host C# beside `.trulic` files in the same assembly. A project with no source is `TRULIC4014`; an `exclude` glob that matches no file is `TRULIC4010`; a second `trulic.json` below a project is `TRULIC4013` unless an `exclude` glob matches it or a workspace lists both. `.gitignore` is not read.
_Avoid_: system (the projects one command acts on), solution.

**Reference**:
A project that another project names in its `references` (ADR-0050). A module imports only from its own project and the projects its project references directly (`TRULIC2195`), and only the declarations that project exports: every declaration that is not `private` and not a bare `extern` (`TRULIC2196`). A referenced project is a read-only input: the compile reads its modules to resolve names and reports, verifies, measures and documents none of them. A reference that does not analyze clean is one `TRULIC4018`.

**Workspace**:
A `trulic.json` that lists `projects` (ADR-0050). It owns no module (`TRULIC4019`), and each member inherits its settings. It is not the editor's open folder. A language server opened in its folder holds every member, and each file reports what `trulic compile` in its member's folder reports. `trulic compile` in its folder compiles every member and writes one `docs/generated/` under it; a module name is unique across its members and the projects they reference (`TRULIC2060`).

**System**:
The projects one command acts on: a project and its references.
_Avoid_: input directory.

**Emit namespace**:
The C# namespace a module's generated code lands in. Resolved per module as: `trulic.json` `namespace_prefix`, else the resolved module name unchanged. Always `{prefix}.{ModuleName}` — the module name is the immutable suffix, never replaced. A host-binding concern only: imports, `fulfills`, doc-artifact identity, and verification grouping keep using the Trulic module name. There is no file-level `namespace` clause — it was removed (ADR-0014). See [ADR-0006](docs/adr/0006-emit-namespace-prefix-not-replacement.md).
_Avoid_: output namespace, C# namespace (when the resolution rules matter), target namespace.

**Namespace prefix**:
The dotted identifier prepended to a module name to form its emit namespace — supplied only by `trulic.json`'s `namespace_prefix` (project-wide; ignored by extern modules, whose bundled `impl` C# pins their namespace). A deployment/host knob that never touches module identity (ADR-0014). Malformed json prefixes are `TRULIC4008`; emitted-type collisions across modules sharing an emit namespace are `TRULIC2045`.
_Avoid_: namespace override, namespace replacement (it never replaces).

**Incremental driver**:
The long-lived session API in `Trulic.Verification` (`IncrementalDriver`) that keeps a warm collectible `AssemblyLoadContext` and reuses the loaded assembly across edits that don't touch it. It accepts pre-parsed `SourceModule` edit deltas (wrapping `ParsedModule`) from the LSP workspace (which mark the warm state stale), and on the next execution runs the rows of a closure with no extern module on the **Core-IR evaluator**: every row once per edit, nothing compiled. A closure with an extern module, or a row the evaluator refuses, re-emits and recompiles the workspace in-memory (`CSharpCompilation.Create`) into a fresh ALC and runs only the requested manifest entries. It publishes each entry's `Tier` as metadata for downstream scheduling. Native SMT checks use the verification runtime's child-process pool. The substrate that makes the #276 P50 latency budget reachable without re-running the cold `VerifyRunner` pipeline on every keystroke. See [ADR-0004](docs/adr/0004-live-verification-lsp-integration.md).
_Avoid_: live verification engine, incremental compiler.

**Verification scheduler**:
The LSP-side policy seat in `Trulic.Lsp` that batches `EntryDescriptor` lists by `Tier`, runs instant-tier work synchronously, dispatches fast/background-tier work to a bounded worker pool, and cancels in-flight discharges whose target declaration's transitive Logic Hash changed on the next edit. The driver publishes tier as metadata; the scheduler is the only component that acts on it (per ADR-0003 §Tier classification).
_Avoid_: dispatcher, runner pool, verification orchestrator.

**Driver pool** (and **import closure**):
The LSP-side owner (`DriverPool` in `Trulic.Lsp`) of one incremental driver + verification scheduler per **import closure** — a connected component of the workspace's undirected import graph, keyed by module name. Because the driver compiles a module set together to satisfy cross-module imports, only mutually import-unreachable modules can be split; each component's driver still compiles a self-contained set and produces identical results. Each component has its own driver lock, so an edit in one closure never stalls behind a discharge running in a disjoint one. Components whose membership is unchanged keep their warm driver across edits; only those whose closure merged or split (an `import` added/removed) are rebuilt. See [ADR-0004](docs/adr/0004-live-verification-lsp-integration.md).
_Avoid_: driver fleet, shard manager, partition (for the closure itself).

**Live decoration**:
The state the language server sends to the editor for an individual assertion.
It distinguishes an unknown or pending result from a verified, failed, unverified or refused check.
Standard diagnostics report problems separately. See [ADR-0004](docs/adr/0004-live-verification-lsp-integration.md).
_Avoid_: live indicator, inline marker, verify status icon.

## Flagged ambiguities

**"Module"** — Trulic's `module` keyword (a logical domain unit declared in a `.trulic` file) is unrelated to .NET assemblies, DDD bounded contexts, or the `extern module` distinction. A module's **identity is its full dotted name** — optionally derived from folder structure (`module_names` in `trulic.json`, ADR-0014) — and nothing else. The *emit namespace* the generated C# lands in is a separate, config-only rendering concern (`trulic.json` `namespace_prefix`); it never participates in identity. When ambiguous, qualify: *Trulic module*, *extern module*, *.NET project*, *emit namespace*.

**"Verification"** — overloaded between (a) the *act* of asserting behavior, (b) the syntactic *verify block*, (c) the *verification obligation* (the rule), and (d) the *verification runtime* (the executor). Always pick the precise term.

**"Validation"** — overloaded between (a) the in-language `check` predicate (rejects on first failure), and (b) the host-side boundary parser (which may accumulate errors). The first lives inside the domain core; the second never does.

**"Instant"** — the Trulic type that names one point on the universal timeline. It maps to the host `System.DateTimeOffset` at offset zero. ADR-0022 decides that a host `System.DateTime` is refused for an `Instant` field unless its `Kind` is `Utc`. The capability **Moment** is a frozen instant, never a synonym for the type. Prefer *instant* for the concept when no type is meant.

**"LocalDateTime"** — the Trulic type that names a `Date` and a `Time` with no zone: a label, not a point on the timeline. It maps to the host `System.DateTime` with `Kind.Unspecified`. Say *host `System.DateTime`* for the host type; the bare .NET name is not a Trulic type (see **Foreign spelling**).

**"Foreign spelling"** — a name another language uses for a Trulic built-in, such as `Int32`, `long`, `Guid`, `string` or the bare .NET name of `LocalDateTime`. Each built-in has exactly one spelling ([ADR-0038](docs/adr/0038-one-spelling-per-built-in.md)), so a foreign spelling is never an alias: in a type position it is `TRULIC2159`, whose message names the Trulic type to write. `Integer` is the only whole number; a narrower range is a `check` clause, never a width.

**"Zone"** — the Trulic type that names zone rules. It is a scalar, not a union: nothing closes the zone set, so no `match` is written over a zone. Its rules come from an IANA release `Trulic.Runtime` embeds, never from the operating system, and the release version is recorded in the verification manifest. Prefer *zone* for the concept; say *offset* only for a fixed number of minutes from UTC.

**"DaylightSavingFault"** — the Trulic error union a conversion up to the timeline can reject with. Its two variants are **`SkippedByDaylightSaving`** for a label a spring-forward jump skipped and **`AmbiguousByDaylightSaving`** for one an autumn overlap repeated. Say *gap* and *overlap* for the situations and use the variant names for the kinds. The argument can rule out both kinds. See [ADR-0045](docs/adr/0045-temporal-rejection-kinds-follow-the-argument.md).

**"CalendarDuration"** — the Trulic type that names a span of years, months and days. Interpret a span against a calendar. A `Duration` gives an exact count of ticks. Say *span* for a calendar span and *window* for an exact one. **`CalendarShiftFault`** is the error union a shift can reject with. Its one variant is **`NoSuchDayInMonth`**. Say *a day the shifted month does not have*. The argument can rule out the kind. See [ADR-0045](docs/adr/0045-temporal-rejection-kinds-follow-the-argument.md).

See [the time model](docs/language-reference.md#31-primitives) for the supported conversions and [ADR-0029](docs/adr/0029-replace-the-time-model-with-instant-and-zone.md) for their rationale.

### Rational, quantization and storage

Rational is the exact fractional numeric value. Fractional arithmetic and all
`rounded` operations retain it. Integer-only arithmetic remains checked.
Quantization selects a point on a positive zero-origin grid; explicit exact
conversion checks a bounded representation. Domain checks state meaning and
remain separate from both. The full contract lives in
[the language reference §4.8](docs/language-reference.md#48-arithmetic-division-and-rounding)
and [ADR-0044](docs/adr/0044-exact-rational-arithmetic.md).

Numeric backend encoding resources and unsupported implicit checked-element
container landings follow [ADR-0044](docs/adr/0044-exact-rational-arithmetic.md#backend-encoding-resources).
The backend budget does not constrain Rational mathematics or runtime precision. Exact numeric host formats and unsupported approximate/opaque numeric types follow the same language-reference boundary contract; generic parameters cannot bypass it.
