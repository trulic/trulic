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

> **Amendment 2026-10-22 (#744).** The transition-graph claims this ADR leaves
> to `TransitionGraphAnalyzer` are now the `never` and `never ever` claims of
> [ADR-0039](0039-transitions-on-the-state-type-never-claims-and-a-block-owned-refusal.md).
> Both are errors when false (TRULIC2020, TRULIC2026).

> **Amendment 2026-10-21 (#922).** The `proof` and `conjecture` keywords are
> removed. A universal claim has one spelling, `verify "label" forall (…) [where
> …] { … }`. Z3 answers it first.
> Only when Z3 refuses does the sampler answer it, and the refusal still warns
> (`TRULIC3006`). Claim badges follow
> [the language reference §6.9](../language-reference.md#69-universal-claims-verify--forall). Below, read "`proof`" as the Z3 tier of a `verify …
> forall` claim and "`conjecture`" as the sampler tier that answers after a Z3
> refusal.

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
- The structured counterexample in `VerificationResult`.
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
  needs information the structural analyzers cannot supply. Helpers that
  serve only one family stay with that family.
- The refusal predicate is authoritative: any expression the encoder
  refuses for `proof` refuses identically for a module VC. There is no
  "module-VCs accept more" mode.
- The four-state outcome channel is the encoder's only output path.
  Module VCs do not introduce a fifth state, a numeric confidence score,
  or a "soft pass".

### Symbolic inlining

The encoder inlines supported calls. `trulic.json` has no inlining depth
setting. A universal claim that reaches an `extern` is `unverified`
(`TRULIC3013`). The solver has no implementation to inspect at that boundary.

### Collection operations

A collection operation needs an encoding that preserves its semantics.
[ADR-0028](0028-list-sequence-sort-and-its-refusal-boundary.md) explains
why the solver can reason about `take` and `drop` but refuses `Reverse`.
Numeric arithmetic follows [ADR-0044](0044-exact-rational-arithmetic.md).

### Module boundary — per-module verdict, transitive AST

Results belong to a module. The encoder reads the import graph to resolve
references across modules. Each module verification condition stands on
its own. The solver does not assume that a callee's universal claims hold,
even when those claims have separate proofs.

### Capabilities

A contextual function can read `Moment`, `CauseId` or `Collation`.
Neither proof nor sampling lets a claim quantify a capability.
See [When to use which](../usage-guide.md#when-to-use-which).

### Structural short-circuit on invariant preservation

A `Trulic.Compiler.Analysis` pre-pass classifies (transformer × check)
pairs. When the post-state's assigned fields are disjoint from the
check's referenced fields, the VC closes at tier 1 (guard matching)
without invoking Z3. The short-circuit is conservative: any function call
inside a check disables the short-circuit for that check. This keeps
unrelated edits cheap to verify in the editor.

### Counter-example payload — schema extensions

All module VC claim families use `VerificationResult`. The table gives
the field values for each outcome.

| Field | Type | Population rule |
|---|---|---|
| `Witness` | `WitnessModel?` (discriminated-union value tree over primitives, shapes, variants, bounded lists) | Set on SAT-failure (invariant violated, match input uncovered). Null on UNSAT-failure (dead variant, uninhabited type). |
| `Reason` | `VerificationFailureReason?` enum | Set on every non-`Verified` outcome, except an executed `verify` row, which reports through `Actual` / `Expected`. Values: `RejectionVariantDead`, `RejectionProducibilityUnknown`, `InvariantViolated`, `TypeUninhabited`, `MatchInputUncovered`, `ProofDisproven`, `TimeoutInDischarge`, `SolverIncomplete`, `RefusedOperator`, `CallDepthExceeded`, `EncoderError`, `OperationalResourceFailure`, `DefectFreedomUnproven`, `DischargeDeferred`, `ExternTaint`, `OutOfModuleCall`, `RecursiveEnvelope`, `EqualityInexpressible`, `TableCoverageGap`, `TableRowUnreachable`, `TableDomainOpen`, `TransitionArrowUnreachable` (#744: a guarded arrow no input takes, or an otherwise clause no input reaches), `ToolchainDisagreement` (#1049: the run contradicts Z3's answer to a forall claim). |
| `ConsumedSymbols`, `ConsumedProofs` | `IReadOnlyList<ConsumedRef>` | Discharge leaves both unset. Neither contributes to the cache key. |

`RefusedOperator` includes an ordering the proof tier cannot state. The
[member documentation](../../src/Trulic.Verification.Execution/ModuleVerification.cs)
owns the exact boundary between comparison refusal and operand refusal.

The [verification result schema](../spec/verification-result.schema.json)
describes the runtime result. The [documentation schema](../spec/doc-artifact.schema.json)
describes the fields that the guide exposes.

### Encoder failure mode — `TRULIC8xxx` namespace

An encoder exception gives the affected condition `Unverified(EncoderError)`
and reports `TRULIC8001`. Other conditions can still run. The
[diagnostic registry](../diagnostics.md) reserves the `8xxx` range so a
tool failure is distinct from a defect in the domain rule.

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
benefit. A free-form dictionary would lose the schema's type constraints
without adding information to the structured witness.

### Assumptions

A refused or unverified claim supplies no proof. Treating it as a conditional
axiom could give a verified verdict for a condition that depends on an
unverified assumption.

## Consequences

- The CLI and the language server use the same result format for each family.
- Module verification conditions share the solver bounds in ADR-0002. A
  separate budget for each family could give equivalent queries different
  verdicts.
## Related

- **#200** — `proof` / `conjecture`; originates the encoder substrate and
  the four-state model. This ADR reuses both without modification.
- **#264** — unified verification runtime (ADR-0002); the execution
  substrate for every family in this catalog.
- **#268** — typed Decimal/Rational SMT encoding and evidence admission (ADR-0044); reused
  unchanged.
- **#276** — live LSP verification; consumes per-VC tier metadata.
- **#42** — execution-trace fingerprinting; affected-VC targeting
  consumes the same trace map.
- **#82** — native mutation testing; empirical complement to this ADR's
  deductive claims.
- **ADR-0001** — the boundary between Trulic and host implementations.
- **ADR-0002** — unified verification runtime and its claim families.
