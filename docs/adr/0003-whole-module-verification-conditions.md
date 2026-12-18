---
status: accepted
date: 2026-05-28
amended: 2026-12-18
---

# Whole-module verification conditions

> **Amendment 2026-12-18 (#1913).** A check can exclude every input that would take a fallback.
> The proof of a result still needs the patterns to cover the full domain. Removing the fallback can invalidate that proof.
> This assumes that claims and mutation equivalence read a decision independently of the conditions on the path.
> Keep [necessary fallbacks](../language-reference.md#473-semantics--tooling-guarantees) without credit for execution.
> A blanket exception for wildcards would hide real shadowing, including two columns that read the same value.
> A second check of first-match order costs a solver query only for a candidate that no admitted input selects.

> **Amendment 2026-12-18 (#1872).** A fee rule with `< 20` and `> 20` could pass at 19 and 21 and throw at 20.
> The same rule in a table exposed the gap. A witness disproves coverage even when infinitely many inputs have no result.
> Require coverage of [admitted inputs](../language-reference.md#473-semantics--tooling-guarantees) for either spelling.
> An analysis warning cannot enforce this rule because it can miss constraints and a project can suppress it.
> A compulsory wildcard on every decision would hide missing cases and add dead arms to complete decisions.
> Keep an inconclusive answer separate from a witness. Require a fallback when the verifier cannot establish coverage.
> This can require an extra arm for constraints the solver cannot express. TRULIC3027 locks both failures.
> Use the same first-match order for reachability and the same boundary edits for both spellings.

> **Correction (2026-12-06, #1565).** No module VC asserts a proven claim.
> `VerifyRunner` and `IncrementalDriver` each build an index of the run's
> proven forall claims. `ModuleVcGenerator` passes the supplied index as
> `ModuleVcDischargeContext.VerifiedProofs`. No discharge reads it. No
> discharge sets `ConsumedSymbols` or `ConsumedProofs`, so no cache key reads
> a consumed set. Read §Proofs as axioms, its admission rule under §Considered
> options, and the consumed sets with the cache invalidation they feed as
> proposed design. The 2026-10-21 amendment's **Axioms** sentence names the
> rule the index applies; no solver receives the axiom.
> [#1260](https://github.com/trulic/trulic/issues/1260) decides whether a
> callee's proven claims become axioms.

> **Amendment 2026-10-22 (#744).** The transition-graph claims this ADR leaves
> to `TransitionGraphAnalyzer` are now the `never` and `never ever` claims of
> [ADR-0039](0039-transitions-on-the-state-type-never-claims-and-a-block-owned-refusal.md).
> Both are errors when false (TRULIC2020, TRULIC2026).

> **Amendment 2026-10-21 (#922).** The `proof` and `conjecture` keywords are
> removed. A universal claim has one spelling, `verify "label" forall (…) [where
> …] { … }`, allowed only on a function's `verify` block. Z3 answers it first.
> Only when Z3 refuses does the sampler answer it, and the refusal still warns
> (`TRULIC3006`). Claim badges follow
> [the language reference §6.9](../language-reference.md#69-universal-claims-verify--forall). Below, read "`proof`" as the Z3 tier of a `verify …
> forall` claim and "`conjecture`" as the sampler tier that answers after a Z3
> refusal. The **Axioms** rule now reads: only a `proven` forall claim is
> asserted as a Z3 axiom. A `sampled(N)` claim is never an axiom, because no
> solver established it.

> **Correction (2026-07-17).** The "Symbolic inlining with a depth budget"
> section below is aspirational, not shipped. There is no depth-budget key in
> `trulic.json` (nor in the editor schema), the `CallDepthExceeded` reason is an
> unused enum member produced nowhere in `src/`, and there is no
> uninterpreted-function fallback — the encoder throws on a call it cannot
> inline. Treat the depth budget as deferred design, not current behaviour.

ADR-0002 committed `Trulic.Verification` to discharging four verification kinds
through one runtime under one four-state model — `verify`, `proof`,
`conjecture`, and **whole-module VCs**. This ADR locks the claim catalog,
encoder reuse contract, schema deltas, and diagnostic discipline for the
whole-module track (issue #201). It does not redecide the substrate already
fixed by ADR-0002 (the Roslyn host, the cache key, the recursion ban, Z3
packaging, the four-state model, severity defaults).

## Scope

This ADR covers what `Trulic.Verification` synthesizes about a *module* (as
opposed to a single function or shape an author annotated with `proof` /
`conjecture` / `verify`):

- The four claim families derived from the module's semantic model.
- The reuse contract with the `Trulic.AST → Z3` encoder substrate built for
  #200 (`src/Trulic.Verification/Smt/SmtEncoder.cs`).
- The structured counter-example payload that extends `VerificationResult`
  (runtime-only for v0.2 — the `doc-artifact.schema.json` mirror is
  deferred to #293's pre-1.0 schema freeze).
- The encoder-failure escape hatch (`TRULIC8xxx`).
- The boundary against structural analyzers and against #207's caching /
  CLI surface.

Implementation lives behind these claim-family boundaries; each family is a
separate tracer slice. The ADR does *not* prescribe internal encoder
factoring beyond the reuse contract.

## Decisions

### Claim catalog — four families, no fifth

`Trulic.Verification` synthesizes exactly these four module-level claim
families. Adding a fifth requires its own ADR.

| Family | Applies to | Quantifier | Granularity | UNSAT means | SAT means |
|---|---|---|---|---|---|
| Rejection completeness | `pure` / `contextual` fn with `rejects T` union | ∃ input | one VC per declared variant | dead variant (`failed`) | variant reachable (`verified`) |
| Invariant preservation | transition arrows, projection step/init | ∀ pre-state | one VC per (transformer × individual check) | invariant holds (`verified`) | violation witness (`failed`) |
| Check satisfiability | shapes / entities / refined types with `check` | ∃ value | one VC per type | uninhabited (`failed`) | inhabited witness (`verified`) |
| Match exhaustiveness (under guards) | guarded matches no unguarded arm closes, plus unclosed decisions over admitted inputs | ∀ input | one VC per match expression | covered (`verified`) | uncovered input witness (`failed`), naming the uncovered variant over a union |

**What a Verified match exhaustiveness promises over a union.** The domain
the VC is discharged against is the **effective** variant set — the list the
variant-domain owner answers with, which carries an `extern` result's injected
`Unexpected` and a transition rejection union's injected `InvalidState`
(#415), the same variants the emitted C# type has. So `Verified` says the arms
cover every constructor of that set and no more: a union the binder cannot pin
yields no VC rather than a weaker one, and a variant added to the union later
reddens the row instead of being silently covered. Reading the DECLARED variant
list instead would be the unsound direction — a short list asserts the subject
is not a variant the type has, which certifies an open match as covered and
suppresses the obligation.

The four families are wired through the unified runtime under the same
four-state outcomes (`Verified` / `Failed` / `Unverified` / `Refused`) as
`verify` / `proof` / `conjecture`. Severity defaults follow ADR-0002's
*module-VC* column (error / error / warning / warning). Decision coverage has the locked error above.

### Encoder substrate — reuse, do not fork

The encoder built for #200 (`SmtEncoder`, `SmtTypeMapping`,
`ProofRefusalPredicate`, and the typed numeric encoding and evidence rules
from [ADR-0044](0044-exact-rational-arithmetic.md)) is reused. Whole-module VCs are an additional *caller* of the encoder, not
a parallel encoder. The reuse contract:

- The encoder's surface is widened only when a claim family proves it
  needs a hook structural analyzers cannot serve (e.g. emitting a
  consumed-symbol set per VC for #207's cache). Family-private helpers
  live alongside the family, not inside `Smt/`.
- The refusal predicate is authoritative: any expression the encoder
  refuses for `proof` refuses identically for a module VC. There is no
  "module-VCs accept more" mode.
- The four-state outcome channel is the encoder's only output path.
  Module VCs do not introduce a fifth state, a numeric confidence score,
  or a "soft pass".

### Symbolic inlining with a depth budget

`pure` / `contextual` callees are symbolically inlined. The depth budget
is configurable in `trulic.json` (#194); exceeding it converts the
still-unexpanded calls to uninterpreted Z3 functions and marks the VC
`Unverified` with reason `CallDepthExceeded`. Refusal is scoped to the
enclosing VC, never to the whole family — one deep call does not silence
its siblings.

`extern` functions are uninterpreted Z3 functions with no hand-written
axioms. Z3's automatic functional consistency (same arguments → same
result) models the `extern`-as-pure contract; ADR-0001's discipline
guarantees the contract holds.

### Collection operations — tiered, with explicit refusal

Structural list / map operations are encoded: `length`, `isEmpty`,
`contains`, `first`, `last`, `append`, `prepend`, and the `TrulicMap`
analogues. Semantic operations whose body is a user-supplied lambda over a
sequence of unknown length (`fold`, `reduce`, `map`, `filter`) are
**refused**, not silently dropped. The refusal flows through the same
predicate as other unsupported operations; numeric arithmetic follows [ADR-0044](0044-exact-rational-arithmetic.md). Inline literal collections (a
sequence whose length is statically known at the call site) may still
discharge through structural unrolling; the bounded-unrolling path itself
is out of scope here and deferred.

### Module boundary — per-module verdict, transitive AST

A module is the unit at which results are *rendered*. The AST substrate
the encoder walks spans the import graph: cross-module `pure` /
`contextual` calls inline as if local, subject to the same depth budget.
Proposed: each VC publishes a **consumed-symbol set** (symbol reference +
content hash) and a **consumed-proof set** alongside its outcome, populated
on *every* discharged VC regardless of outcome, and #207 uses these as inputs
to the cache key. No discharge populates either set yet (see the 2026-12-06
correction).

### Proofs as axioms — verified only

Proposed design: no module VC asserts these axioms today (see the
2026-12-06 correction and [#1260](https://github.com/trulic/trulic/issues/1260)).

Only `Verified` `proof` blocks (from #200) are asserted as Z3 axioms in
module-VC solver contexts. `Unverified`, `Refused`, and `Failed` proofs
are ignored entirely — they contribute nothing to the assumption set.
This is what makes cascade invalidation correct: if a proof flips from
`Verified` to anything else, every module VC that listed it in
`ConsumedProofs` is re-discharged. The reverse — a `Failed` proof poisoning
its consumers — is structurally prevented by the "verified only" rule.

### Capabilities — fresh Z3 constants, no axioms

`Moment`, `Seed`, `CauseId`, and `Collation` arguments on `contextual` functions are bound
as fresh Z3 constants of the appropriate sort per VC. No monotonicity
axioms on `Moment.Now()`, no determinism axioms on `Seed.Next()`. No claim
can supply such an axiom: neither tier can quantify a capability (see
[When to use which](../usage-guide.md#when-to-use-which)), and no module VC
asserts a proven claim.

### Structural short-circuit on invariant preservation

A `Trulic.Compiler.Analysis` pre-pass classifies (transformer × check)
pairs. When the post-state's assigned fields are disjoint from the
check's referenced fields, the VC closes at tier 1 (guard matching)
without invoking Z3. The short-circuit is conservative: any function call
inside a check disables the short-circuit for that check. This is
load-bearing for #276's P50 latency target; it must ship in the first
implementation slice for invariant preservation, not as a follow-up
optimization.

### Counter-example payload — schema extensions

All module VC claim families use `VerificationResult`. The table gives
the population rules for the witness and reason fields and the proposed
rules for the dependency sets.

| Field | Type | Population rule |
|---|---|---|
| `Witness` | `WitnessModel?` (discriminated-union value tree over primitives, shapes, variants, bounded lists) | Set on SAT-failure (invariant violated, match input uncovered). Null on UNSAT-failure (dead variant, uninhabited type). |
| `Reason` | `VerificationFailureReason?` enum | Set on every non-`Verified` outcome, except an executed `verify` row, which reports through `Actual` / `Expected`. Values: `RejectionVariantDead`, `RejectionProducibilityUnknown`, `InvariantViolated`, `TypeUninhabited`, `MatchInputUncovered`, `ProofDisproven`, `TimeoutInDischarge`, `SolverIncomplete`, `RefusedOperator`, `CallDepthExceeded`, `EncoderError`, `OperationalResourceFailure`, `DefectFreedomUnproven`, `DischargeDeferred`, `ExternTaint`, `OutOfModuleCall`, `RecursiveEnvelope`, `EqualityInexpressible`, `TableCoverageGap`, `TableRowUnreachable`, `TableDomainOpen`, `TransitionArrowUnreachable` (#744: a guarded arrow no input takes, or an otherwise clause no input reaches), `ToolchainDisagreement` (#1049: the run contradicts Z3's answer to a forall claim). |
| `ConsumedSymbols`, `ConsumedProofs` | `IReadOnlyList<ConsumedRef>` | Proposed: populated on every discharged VC, regardless of outcome, as inputs to #207's cache key. No discharge sets them yet. |

`RefusedOperator` includes an ordering the proof tier cannot state. The
[member documentation](../../src/Trulic.Verification.Execution/ModuleVerification.cs)
owns the exact boundary between comparison refusal and operand refusal.

For v0.2, these fields stay runtime-only. The
`doc-artifact.schema.json` mirror is deferred to #293's pre-1.0 schema
freeze, which consumes the final shape after all four claim families
have stabilised. The schema changelog (`docs/spec/doc-artifact.CHANGELOG.md`)
records the deferral explicitly so consumers know not to expect a
`Witness` field on the doc artifact before #293 lands.

ADR-0002 committed to no formal JSON schema for `VerificationResult` in
v0.2. This ADR holds that line — the C# record is the source of truth;
the `doc-artifact` schema covers only the docs-emitter projection.

### Encoder failure mode — `TRULIC8xxx` namespace

Every VC discharge is wrapped at the top level. A caught exception maps
to `Unverified(EncoderError)` for the VC and emits a separate `TRULIC8001`
diagnostic. `TRULIC8xxx` is a new diagnostic namespace for
**tool-internal errors**: bugs in the encoder, the runner, the host. It
is disjoint from `TRULIC1xxx` (lexing), `TRULIC2xxx` (semantic),
`TRULIC3xxx` (verification outcomes). Build keeps working; the
diagnostic gives the user (and the team) visibility into the tool bug
without taking the user's module down.

`docs/diagnostics.md` is updated alongside this ADR to allocate the
`8xxx` row. The test-enforced `AllocatedRanges` registry in
`DiagnosticCodeContractTests` adds `8` in the implementation slice that
introduces the first `TRULIC8001` code, not here — adding `8` to the
test list with no code in `DiagnosticCodes.cs` would fail the snapshot
test.

Adding further codes under `TRULIC8xxx` does not require a new ADR; the
namespace is reserved by this one.

### Diagnostic attribution — most-specific AST node

Each VC's source location is the most-specific AST node it claims about,
not the module header. Specifically:

- Rejection completeness → the rejection variant declaration site.
- Invariant preservation → the transition arrow + the specific check
  clause (both spans on the diagnostic).
- Check satisfiability → the shape / entity / refined-type header.
- Match exhaustiveness → the match expression.

A diagnostic that points at "the module" because the AST node was lost is
a `TRULIC8001` bug, not an acceptable fallback.

### Tier classification — feeds #276 scheduling

Each VC carries a tier (`Instant` / `Fast` / `Background`) attached at
synthesis time:

| Family | Default tier | Promoted to `Background` when |
|---|---|---|
| Rejection completeness | Fast | guards use nonlinear arithmetic or sequence theory |
| Invariant preservation | Fast (structural short-circuit: Instant) | transformer or check uses nonlinear arithmetic or sequence theory |
| Check satisfiability | Instant (linear) / Fast (otherwise) | — |
| Match exhaustiveness | Instant (linear guards) / Fast (otherwise) | — |

The tier is part of the VC's published metadata. #276's scheduler reads
it; the runtime itself does not change behavior based on tier — this is
metadata for downstream consumers, not a runtime mode switch.

## Out of scope — already handled structurally

These claims are *not* synthesized here. Adding them would duplicate
structural analyzers that ship today:

- Variant-graph reachability of `forbidden` transitions —
  `TransitionGraphAnalyzer` (TRULIC2020 / TRULIC2021).
- Closed-rejection-set enforcement and syntactic dead variants —
  `ContractValidator`.
- Variant-coverage match exhaustiveness — `TransitionAnalyzer.CheckMatch`
  (TRULIC2077, a locked error). The existing guard-cover fragment defers
  coverage to the proof, including variant coverage; arm typing and
  reachability still run. See the language reference §4.7.6.
  `MatchArmSubsumption.ClosedByUnguardedArms` is the one definition of "what
  closes a match", and the VC is raised only for a match it does not close —
  so a structurally derived cover leaves no obligation for this tier. The verifier checks unclosed scalar decisions against the admitted inputs (§4.7.3).
- `Fulfills` strings — documentation / traceability, no logical claim.

## Out of scope — deferred to dedicated work

- Axiomatic algebra for `.fold` / `.map` and similar semantic collection
  operations.
- Bounded unrolling for inline literal collections.
- Custom axioms per stdlib extern (`Moment.Now()` monotonicity, etc.).
- Host-code verification.
- Proof-carrying code / runtime proof checks.

CLI surface, cache backing store, counter-example *apply* flow, and CI
gating live in **#207**. LSP CodeLens / inline-decoration / gutter / hover
rendering live in **#276**. Both consume this ADR's published results
through the unified runtime channel; this ADR does not edit them.

## Considered options

### Catalog-size branches

| Branch | Description | Why rejected / chosen |
|---|---|---|
| A | Two families (rejection completeness + invariant preservation) only; defer check satisfiability and match-under-guards | Match-under-guards is the natural complement to TRULIC2030 — punting it leaves an asymmetric story. Check satisfiability is the cheapest claim family (one VC per type) and the most user-visible (uninhabited types are quietly fatal). |
| B ✓ | Four families: rejection completeness, invariant preservation, check satisfiability, match-under-guards | Selected. Each family corresponds to a distinct way under-specification leaks past structural analyzers. |
| C | Five+ families: add forbidden-state unreachability under guards, generic-instantiation soundness, etc. | Rejected for this ADR — each candidate is a separate ADR-sized scope. The four-family commitment is the *floor* not the ceiling, and the ADR explicitly opens the door (with the "fifth requires its own ADR" rule). |

### Encoder factoring

Forking the encoder substrate for whole-module VCs (Branch A) was
rejected for guaranteeing drift between `proof` semantics and module-VC
semantics — the refusal predicate is the most expensive piece to keep
honest, and it must be identical across callers. Folding all VC
synthesis into `Smt/` (Branch C) was rejected for tying the encoder to
the module model in a way that #200's per-function callers do not need.
Branch B (encoder unchanged, family-private synthesis layers above it)
is the selected reuse contract.

### Counter-example payload location

A separate `WitnessLog` collection outside `VerificationResult` was
rejected because every consumer that reads a result needs to read its
witness — splitting them costs a join at every render site for no
benefit. A free-form `IDictionary<string, object?> Extras` was rejected
for foreclosing the #293 schema-pin without buying any expressive power
the structured `WitnessModel` doesn't already provide.

### Proofs-as-axioms admission rule

Proposed design, like §Proofs as axioms above. Admitting `Unverified`
proofs as conditional axioms ("if this discharges, your module VC holds")
was rejected for compounding two unverifieds into
a falsely-`Verified` module verdict. Admitting `Refused` proofs was
rejected for the same reason. The "verified only" rule is the simplest
admission rule that preserves the four-state model's honesty.

## Consequences

- `VerificationResult` gains three nullable fields. ADR-0002's
  no-schema-for-v0.2 stance holds; #293 picks the pin after all four
  families have shipped at least one slice and the witness shape has
  settled.
- `docs/spec/doc-artifact.schema.json` versions move in lockstep with
  the witness shape; its own changelog is the source of truth for the
  doc-artifact projection.
- `TRULIC8xxx` is reserved as a diagnostic namespace. The diagnostic
  range registry (`docs/diagnostics.md`) is updated in the same PR.
- `#207` (proof runner / cache / CLI) and `#276` (live LSP verification)
  unblock as soon as the first claim family ships through the unified
  runtime — they consume the published outcomes, not the specific
  family. Wiring through one family is the gating slice; subsequent
  families add VCs to the same channel.
- Structural short-circuit on invariant preservation is load-bearing for
  #276's P50. Skipping it in the first slice would invalidate the
  latency budget before #276 lands.
- Proposed: the `proof` → module-VC dependency edge (consumed-proof set)
  ties `#200` and `#201` into a cache-invalidation graph that #207 walks. The
  graph is acyclic by construction (proofs cannot consume module VCs). No
  discharge records the edge yet.

## Open questions deferred to implementation

- **Implementation slicing order.** Recommended: check satisfiability →
  match-under-guards → invariant preservation (with structural
  short-circuit) → rejection completeness. Each lands as a separate PR
  closing a sub-issue of #201. Decided at implementation; the dependency
  shape (each family is independent at the encoder level) makes the
  order a sequencing question, not a correctness one.
- **`WitnessModel` rendering at the diagnostic surface.** A
  human-readable rendering of the witness tree (for CLI diagnostics,
  hover tooltips). The structural shape is fixed here; the
  pretty-printer is decided in implementation.
- **Per-VC discharge bound.** Decided: module VCs share ADR-0002's
  bound rather than taking their own. One resource bound, owned by
  `Trulic.Verification.Smt.SolverBounds`, applies to every query in the
  discharge cluster, so no claim family can drift into a laxer or
  stricter budget than its siblings.
- **Consumed-symbol hashing algorithm.** xxHash64 (already used for
  trace fingerprinting) is the strong default. Decided at
  implementation; the field shape is what's locked here.
- **Structural short-circuit field-disjointness analyzer location.**
  Whether it lives in `Trulic.Compiler.Analysis` (reused by editor
  feedback) or `Trulic.Verification` (kept local to the VC synthesizer).
  Decided at implementation.

## Related

- **#200** — `proof` / `conjecture`; originates the encoder substrate and
  the four-state model. This ADR reuses both without modification.
- **#207** — proof runner; proposed consumer of this ADR's
  `ConsumedSymbols` / `ConsumedProofs` for cache-key invalidation.
- **[#1260](https://github.com/trulic/trulic/issues/1260)** — decides
  whether a callee's proven claims become axioms.
- **#264** — unified verification runtime (ADR-0002); the execution
  substrate for every family in this catalog.
- **#268** — typed Decimal/Rational SMT encoding and evidence admission (ADR-0044); reused
  unchanged.
- **#276** — live LSP verification; consumes per-VC tier metadata.
- **#293** — pre-1.0 freeze of `VerificationResult`; consumes the final
  witness shape after the four families have shipped.
- **#42** — execution-trace fingerprinting; affected-VC targeting
  consumes the same trace map.
- **#82** — native mutation testing; empirical complement to this ADR's
  deductive claims.
- **ADR-0001** — `extern module` discipline; underwrites the
  "uninterpreted Z3 functions, no hand-written axioms" treatment of
  extern in this ADR.
- **ADR-0002** — unified verification runtime; this ADR refines its
  "claim catalog decided on #201" deferred decision.
