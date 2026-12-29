# Architecture & Tooling

> [Back to README](../README.md)

The Trulic CLI, .NET source generator and language server share a compiler.

## 1. Tooling Stack

The compiler runs a three-tier pipeline:

```
Source → Lossless CST (Syntax/Tree + Syntax/Views + ParsedModule) → Typed HIR (BoundModule) → Lowered Core IR (CoreModule)
```

1. **Frontend (Parsing)**: A hand-written recursive-descent parser with error recovery parses `.trulic` files directly into a lossless concrete syntax tree (`src/Trulic.Compiler/Syntax/Tree/`), reporting every independent syntax error with construct-aware messages and fix-it suggestions. Every token keeps its exact text and owns the comments, whitespace and blank lines around it, so the tree prints back the source byte for byte, also after a parse error. Expressions, statements and patterns are distinct node kinds, and so are doc comments and rationale blocks. `ParsedModule` wraps `SyntaxTree` directly, and `src/Trulic.Compiler/Syntax/Views/` exposes typed views over CST nodes. [ADR-0051](adr/0051-lossless-concrete-syntax-tree.md) records the decision.
2. **Middleend (Analysis & Verification)**:
   - **Structural Verification**: Validates type safety, contract completeness, and semantic correctness over the lossless CST views and Typed IR.
   - **Cyclomatic Complexity**: Strict McCabe over the Typed IR and syntax views (`CyclomaticComplexity.Of`). It measures paths; the outcome obligation (TRULIC3005), judged after the rows run, decides which rows a function needs.
   - **Contract Validation**: Ensures all declared rejection kinds are demonstrated and no undeclared rejections occur.
   - **Typed IR** (`src/Trulic.Compiler/Hir/`): An immutable, typed tree of each module (`BoundModule`) that keeps the domain constructs (`match` and its decision tables, `transitions`, `check`, `verify`) as written, with every name resolved and every implicit conversion and alias landing explicit. `HirBinder` builds it from `ParsedModule` with one typing pass per module. Living documentation, the language server, the SMT encoder, and semantic analysis passes read it. The logic hash writes each declaration from it too. Rules that judge written spelling read typed views of the lossless CST alongside that same typing: no pass rewrites an expression before it is typed, decorating `transitions on` blocks fold in `HirBinder` via `TransitionDecoration.Fold` without mutating the CST, and no pass writes a decision onto a syntax node. [The compiler guide](agents/compiler.md#compiler) states its contract.
   - **Core IR** (`src/Trulic.Compiler/CoreIr/`): The typed IR lowered to explicit control flow: each `match` and decision table becomes ordered tests and bindings over named scrutinees, each `transitions` block a state machine of operations that build the next state, each `with` a field-by-field copy, and each landing a check that states where its rejection goes. Every local of a body has an id unique in that body. Every value is typed, and the facts a writer of C# needs are explicit nodes: a member of a built-in type is a built-in operation, each alias layer a value leaves is a conversion, a narrowed option is read through the value it holds, a temporal call says what it can reject and who takes it, and a call says what the called function takes and answers. The SMT encoder walks each module as written and reads every typing fact, such as the function a receiver call names, the union case a written pattern names or what a `match` decides, from the typed IR bound over that module (`Trulic.Verification.Smt.EngineModules`). Code generation lowers every module it emits to it, and writes every value of a function, a check, an example and a `transitions` block from it: each conversion, landing, built-in operation, call, construction, update and decision, the statements of a body with the calls they propagate and the operands they run first to keep source order ([ADR-0072](adr/0072-operands-run-once-in-source-order.md)), the test, the bindings and the guard of every live `match` arm and decision-table row, each check of a type alias, a shape or an entity with the values its condition reads, and each operation and fact case a `transitions` block emits, with its arms' source tests, guards, checks and next states. The cases of a union or an error, the members of an enum, and the fields of a trait or a tag are paired with the core IR. The verification manifest writes each verify row from its core IR too, and a tag's attribute arguments are written from it, so code generation reads no typing table. [ADR-0048](adr/0048-typed-hir-lowered-core-ir-and-runtime-internal-quarantine.md) records the two tiers.
   - **Core-IR evaluator** (`src/Trulic.Compiler/CoreIr/Evaluation/`): Runs pure Trulic over the Core IR with the runtime's value semantics and gives each verify row the evidence the emitted C# gives, so the same verification executor and run context judge it. It is deterministic and single-threaded, has step and call-depth budgets, and refuses what it does not run (host code, `CoreUnresolved`, and unsupported constructs) instead of guessing. Mutation runs the variants of a pure scope on it after the scope's baseline rows match the emitted C#. `trulic check` runs pure affected or named `verify` examples on it with lazy per-module lowering and falls back to compiled execution for `extern` modules or refused rows ([ADR-0118](adr/0118-focused-cli-checks.md), [ADR-0120](adr/0120-cli-verification-session.md)). The editor's live mutation runs the baseline rows of a pure import closure on it (`EvaluatedMutationBaseline`), and live verification runs the rows of such a closure on it (`IncrementalDriver`). Sampling after a proof refusal runs on it, and so does the judgement of a constant landing (`CoreJudge`, `TRULIC2173`), over a program of the declared types alone; differential tests compare it with the emitted C# over the repository project, an adopter fixture, the executed documentation snippets, and fixtures of failing rows, transitions, examples and capabilities. [ADR-0049](adr/0049-core-ir-evaluator.md) records the decision.
3. **Backend (Code Generation)**: Uses string-based C# generation to emit two artifacts:

- **Domain Code**: Safe, idiomatic host-language implementation of the Trulic logic.
- **Verification manifest**: A per-module manifest of the `verify` blocks, with and without `forall` — metadata the unified verification runtime executes, not host test files. No xUnit `[Fact]`s are emitted.

**Key Architectural Approach**: Verification is not run by `dotnet build` (ADR-0016). The unified verification runtime (`Trulic.Verification`, ADR-0002) walks the emitted manifest and discharges every obligation under one four-state model (`verified` / `failed` / `unverified` / `refused`): it executes `verify` rows against the compiled domain code and dispatches `verify … forall` claims through the SMT encoder, sampling a claim the SMT tier refuses. It runs through the LSP as you edit, through `trulic check` for quick affected or named example feedback from the CLI ([ADR-0118](adr/0118-focused-cli-checks.md), [ADR-0120](adr/0120-cli-verification-session.md)), and through `trulic compile` in CI; the `Trulic.Testing` test surface (ADR-0025) runs only the `verify` rows, in `dotnet test`, Test Explorer and Rider. Contract-based obligations preserve Logic Completeness guarantees.

### 1.1 SMT Discharge & Z3 Cross-Check

The SMT encoder builds a managed IR (`Trulic.Verification.Smt.Ir`) with per-node `TermFeatures` bitflags rather than native Z3 ASTs in the parent process ([ADR-0047](adr/0047-internal-smt-solver-and-z3-cross-check.md)). `BoundedSolver` runs a two-stage discharge pipeline:

1. **Pure-C# internal SMT solver (`InternalSmtSolver` + `LinearSimplex`)**: handles eligible ground queries in-process (`QF_BOOL`, `QF_LIA`, `QF_LRA`, mixed `Int`/`Real`, `ITE`, exact `Decimal` `HeldExactly` checks, and bounded ground uninterpreted functions via Ackermannization) using unit substitution/pruning, a pure-linear fast path, and DPLL(T) over exact `BigRational` Dual Simplex.
2. **Z3 child-process worker pool**: handles every query outside the internal solver's fragment or budget — non-linear arithmetic, division/modulo/floor, sequences, `is_int`, quantifiers, tracked unsat cores, optimization, and opt-in proof artifacts ([ADR-0035](adr/0035-opt-in-z3-proof-artifacts.md)) — reusing warm native Z3 contexts under an external watchdog.

The internal solver is verified against Z3 rather than trusted in isolation:

- Every internal `SATISFIABLE` model is self-validated against the original top-level assertions and exact-`Decimal` constraints before returning; any failure falls back to Z3.
- `TRULIC_SMT_SOLVER=cross-check` runs Z3 alongside every query the internal solver answers and throws immediately on any `SATISFIABLE`/`UNSATISFIABLE` disagreement (`TRULIC_SMT_SOLVER=z3` forces Z3-only execution).
- `InternalSmtSolverTests` runs differential Z3 cross-checks on every PR and local test run, and CI runs both `Verification Tests` and `Trulic dogfood gate` with `TRULIC_SMT_SOLVER=cross-check` on every `main` push and manual dispatch.

## 2. Consumption Paths & Codegen Parity

The same `.trulic` source reaches a host project through two independent paths, and they must produce **identical** C# for the same input and consumer configuration:

1. **Build-time source generator** (`Trulic.SourceGenerator.TrulicGenerator`, an `IIncrementalGenerator`) — emits C# into the host compilation, with live IDE integration (errors, generated-type navigation).
2. **CLI / verification path** (`trulic compile`, via `Trulic.Verification`) — runs the full pipeline in-process.

Both call one orchestration — `CodeGenPipeline.EmitProject` — which emits the domain types and the verification manifest for every module in a canonical sequence, independent of file-discovery order, with module-qualified hint names so same-named types in different modules never collide. Diagnostics are produced by the same parse → analyse front-end and surfaced under the same `TRULICxxxx` codes and source positions on both paths.

**If the two paths ever produce different output for the same consumer, it is a bug — please file it.** `CodegenPathParityTests` (in `Trulic.Compiler.Tests.E2E`) pins the invariant: it drives the real generator through a `CSharpGeneratorDriver` and the CLI emit path through `CodeGenPipeline`, over a shared corpus, asserting byte-identical sources and identical diagnostics. The CLI path compiles the emitted code in memory to run the verifications, so what it verifies is what the generator gives the host.

## 3. Interoperability

Trulic creates a "Functional Core" within an "Imperative Shell".

## 4. Typed .NET calls

The host constructs domain values and calls the module's public functions.
An adapter can handle an invalid input separately from a rule's declared
rejections. See [the host example](language-reference.md#46-typed-net-calls)
and [ADR-0017](adr/0017-spec-honesty-cuts-and-rejections.md#typed-net-calls).

`Trulic.HostTesting` compares the host with the rules in a C# test ([ADR-0116](adr/0116-check-a-host-in-its-own-tests.md)). It depends only on `Trulic.Runtime`.

## 5. Serialization & Persistence

Generated JSON converters apply the boundary rules in [§3.9.6](language-reference.md#396-working-with-generic-types).
`Trulic.Runtime` owns the shared number and time converters.

## 6. Runtime ABI

`Trulic.Runtime` ships the hand-written types that generated code and host code both depend on. Examples: `Option<T>`, `Result<T, E>`, `TrulicList<T>`, `TrulicMap<TKey, TValue>`, `ValidationError`, `DomainOutcome<T>`, the `IDomainIntent` / `IDomainEvent` markers, and `TrulicTagAttribute`. This list gives examples only. The two pinned files below are the complete surface. Because every consumer's C# binds against these types, an accidental change to their public surface is a breaking change for the whole ecosystem.

The top-level `Trulic.Runtime` namespace holds only host-facing domain types. The helpers generated code calls (`TrulicString`, `TrulicJson`, `TrulicParseSupport`, `Landing`, `EntryVerify`, and their peers), the marker interfaces and attributes it implements, and the verification plumbing the manifest binds against (`Trulic.Runtime.Internal.Verification`) live under `Trulic.Runtime.Internal`, hidden from editors with `[EditorBrowsable(EditorBrowsableState.Never)]`. They are public only because generated code in another assembly and the verification runtime (`Trulic.Verification.Execution`) call them; a domain host does not. `RuntimeAbiTests` pins which types the top-level namespace exports.

The public surface is pinned with [`Microsoft.CodeAnalysis.PublicApiAnalyzers`](https://github.com/dotnet/roslyn-analyzers/blob/main/src/PublicApiAnalyzers/PublicApiAnalyzers.Help.md). Two checked-in files declare the API:

- **`PublicAPI.Shipped.txt`** — the surface released in a shipped version.
- **`PublicAPI.Unshipped.txt`** — surface added since the last release.

Any public member missing from both files fails the build; any listed member that no longer exists fails the build. The result is that every change to the runtime surface shows up as a reviewable diff on these files, separate from the code diff.

**Workflow:**

- *Adding API* — build once; the analyzer reports the new member. Add the suggested line to `PublicAPI.Unshipped.txt` (the IDE "Add to public API" fix, or `dotnet format analyzers src/Trulic.Runtime/Trulic.Runtime.csproj --diagnostics RS0016` from the CLI, does this automatically).
- *Shipping a release* — move every line from `PublicAPI.Unshipped.txt` into `PublicAPI.Shipped.txt`.
- *A deliberate breaking change* — edit `PublicAPI.Shipped.txt` directly. The diff is the record that an ABI break happened, and reviewers should treat it as such.

Behavioral invariants that a signature baseline cannot express — for example, that the value types stay structs whose `default` is the empty / `None` case — are guarded by `RuntimeAbiTests` in `Trulic.Compiler.Tests`.

## 7. Tier Boundaries & Stdlib API Surface

Trulic code lives in three tiers with distinct stability and import rules. Keeping the boundary explicit stops examples from silently becoming a de-facto standard library, and stops the standard library from accreting domain-specific types.

| Tier | What it is | Where | Importable from user code | Stability |
|---|---|---|---|---|
| **Compiler intrinsics** | Primitives that need parser/typechecker support — `Integer`, `String`, `Decimal`, `Bytes`, `Option`, `Result`, `List`, `Map`, `Uuid`, `Boolean`, `Date`, `Time`, `Instant`, `LocalDateTime`, `Duration`, `CalendarDuration`. | In the compiler; cannot be written in user syntax. | Always available; no `import`. | Hard-coded; changes go through the language reference and a compiler version bump. |
| **Stdlib modules** | Extern modules shipped with the compiler under `Standard.*` — `Security`, `Encoding`. The stdlib contains only what an adopter cannot author: host-implemented, purity-gated primitives (ADR-0015). | `stdlib/`. | Yes, via `import Standard.…`. | Public-surface snapshot discipline (below). |
| **Pattern templates** | Copy-ready pure-Trulic domain modules — `money.trulic` first. Copied into the adopter's domain and owned from that moment; the verification travels with the source. | `patterns/`. | Not imported — copied. | None once copied; the template itself compiles and verifies in CI. |
| **Examples** | Teaching artifacts under `Examples.*`. | `examples/`. | **No** — a non-`Examples.*` module importing `Examples.*` is rejected (`TRULIC2051`). | None; examples track best practice and may change freely. |

`Zone` is an intrinsic: it needs typechecker support, and its rules come
from a release `Trulic.Runtime` embeds rather than from the host
([ADR-0029](adr/0029-replace-the-time-model-with-instant-and-zone.md)). The
release is vendored with `src/Trulic.Runtime/Tzdb/pack-tzdb.py`, and the
emitted verification manifest names the version. `DayOfWeek`,
`DaylightSavingFault` and `CalendarShiftFault` are intrinsics for the same
reason: each is a closed union with no declaration to import, and the last two
are the channels a conversion up to the timeline and a calendar shift can
reject with. Constructor narrowing follows [ADR-0045](adr/0045-temporal-rejection-kinds-follow-the-argument.md).
`CalendarDuration` is an intrinsic scalar beside `Zone`: its arithmetic is
the calendar's, which no adopter should re-derive, and the emitter needs its
host mapping.

**Where does X go?**

1. Does X need parser or typechecker support to exist? → **intrinsic**.
2. Does X pass the four-part stdlib admission test (language reference §3.4: cross-domain invariant, error-prone, not a liability, not a mutable dataset)? → **stdlib**.
3. Otherwise — a pattern adopters should learn from but write themselves? → **example**.

The examples boundary is enforced at compile time by `ExamplesImportAnalyzer`. It keys on the importing module's declared namespace, never on the source file's path, so it holds for in-memory, generated, and unsaved sources alike. Unlike other semantic diagnostics it is overridable via `trulic.json`: the boundary is structural, not a soundness floor, so an adopter who deliberately vendors an example as their own code may downgrade it.

### 7.1 Stdlib source API surface

Stdlib modules are the source-level analogue of the Runtime ABI: user code `import`s their types and functions, so an accidental rename or signature change is a breaking change. The public surface of each `stdlib/*.trulic` module — exported types, function signatures, union and error variants, shape and trait fields — is pinned to a checked-in snapshot at `stdlib/<Module>.public.txt`, rendered and compared by `StdlibPublicApiTests`.

Any change to a module's surface fails the build with a diff against its snapshot; an intentional change is accepted by re-running with `UPDATE_GOLDENS=1`, making the API change a deliberate, reviewable edit separate from the source diff. A new stdlib module ships with no snapshot, which fails the test until its baseline is committed — the surface cannot ship unlocked. Behaviour (check/verify/proof blocks, bodies) is deliberately excluded; only the surface is contract.

## 8. Source Compatibility

Pre-1.0, Trulic offers **no cross-version compatibility guarantees** for `.trulic` source. A package authored against one version cannot be assumed to parse, semantically resolve, or hash identically under another. Producers and consumers of shared `.trulic` source must pin the same Trulic toolchain version.

The optional `trulic_lang` string in `trulic.json` records the toolchain version used to author the source. It is informational.

