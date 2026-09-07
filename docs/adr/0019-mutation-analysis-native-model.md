---
status: accepted
date: 2026-08-05
---

# Mutation analysis measures distinguishing power natively

Issue #82 proposed native mutation testing: perturb the user's `.trulic` logic
and check that their `verify` blocks notice, so a reviewer can tell whether
AI-authored verifications actually defend the code. An eight-persona review and
grilling (2026-08-05) established that the technique is genuinely native to
Trulic — it is the missing third instrument beside the TCC obligation
(quantity) and TRULIC3005 trace distinctness (path coverage), measuring
semantic *sensitivity* — but that Stryker's model (binary oracle,
killed/survived vocabulary, percentage threshold) cannot be transplanted onto
the four-state verification model. This ADR records the native re-derivation.

## Decision

**Oracle: verify rows by default; proofs opt-in.** A variant run executes only
verify rows. Proofs, conjectures, and module VCs do not run per variant by
default; a flag re-discharges proofs per variant (vacuous-proof detection) at
full SMT cost, and any future conjecture participation pins the sampler seed to
the *original* program's hash — a variant-derived seed makes classification an
artifact of seed drift. The report always names the excluded tiers: a result
against a partial oracle is a different claim and must say so.

Pipeline consequence: the per-variant stage is emit → compile → load → execute
(`VerifyRunner` phases 3–6). The SMT phases and `TraceCoverageChecker` never
run per variant by default, and the proof cache is neither read nor written
during variant runs (`cacheRoot: null`) — every variant's Logic Hash is fresh,
so cached entries would be permanent garbage.

**Oracle closure: per-variant row filtering.** A row whose expression closure
(input construction or expected side) contains the edited symbol is
disqualified from that variant's oracle and counted; rows whose subject *is*
the edited declaration remain valid — they are the test, not entanglement.
Full disqualification classifies the variant "no independent oracle", a
reported finding in its own right: a subject whose every row is entangled with
its own logic is the mirroring tautology made visible.

**Surface: every executable code root.** Variant sites enumerate from
`CodeRootEnumerator` via `AstWalk.Children` — function bodies, check
predicates, transition arrows, projection handlers — never
`ExpressionRootEnumerator`'s specification roots. No hand-kept declaration
list (the issue sketch's list was wrong in both directions: `TagDecl` carries
no executable body, and transition arrows were missing); a derived convergence
gate asserts every reachable node kind is claimed by an edit operator or
allow-listed with a reason. Check predicates are deliberately *in* scope: the
canonical AI tautology is a `rejects` row mirroring a flawed `check`, and a row
whose input construction rejects under a variant counts as distinguished — the
variant changed observable behavior.

**Edits: a closed union, type-aware.** Edit operators form a closed union with
one seam function into the AST's string operators (normalizing the dual
`and`/`&&` spellings); applicability consults `Binding/ExpressionTypes` so
type-invalid edits are never generated. v1 catalog: relational, arithmetic,
and boolean operator swaps; rounding-mode flips on rounded division;
rejection-kind substitution within the declared closed set; decision-table
cell flips.

**Classification: native outcomes over `(state, reason)`, dogfooded.** The
fold from a variant run to an outcome consumes `(VerificationState, Reason)`
pairs — `Unverified` alone conflates a defect (distinguished) with solver
resource loss (no evidence). Outcomes: **distinguished** (by row failure; by
defect; by analysis — the last reported separately and excluded from the
distinguishing-power denominator, since it is evidence about the type system,
not the rows), **indistinguishable**, **no independent oracle**,
**unassessed** (encoder refusal, infrastructure loss). There is no Timeout
outcome: recursion is banned, so termination is by-construction; the defensive
wall-clock reports as infrastructure loss, never a designed state. The policy
lives in a `MutationPolicy.trulic` beside `VerificationPolicy.trulic`, with
full-mapping verify tables.

**Result: per-declaration diagnostic, not a score.** An indistinguishable
variant is a warning-band `TRULIC3xxx` contract diagnostic rendered as a
source-level diff, the rows that failed to notice it, and — where input search
over the pure subject finds a distinguishing input — the suggested verify row
that would distinguish it. The CI gate is "no new indistinguishable variants
on declarations whose Logic Hash changed against a baseline". A ratio may be
printed as context; it is never a gate.

**Equivalence: SMT pruning slot from day one.** Indistinguishable candidates
are lazily submitted to the encoder to prove variant ≡ original over the
declared input domain *including defect-freedom side-condition deltas* —
ℤ-equivalence alone is unsound under bounded runtime integers (ADR-0008/0009).
Proved-equivalent variants are excluded with a certificate; encoder refusal
leaves the variant **indistinguishable** with its equivalence marked
unassessed — never silently `Equivalent`, and never softened to the
unassessed outcome: most equivalence checks refuse (the fragment is narrow),
so reclassifying refusals would let every indistinguishable variant escape
the gate through the encoder's boundary. Constrained aliases make this
matter: tight `check` bounds manufacture equivalent variants precisely on
well-typed code.

**Command: `compile mutate`.** A separate command in the `compile X` family —
mutation answers a different question (specification strength, not code
correctness) on a different runtime profile, and `compile verify`'s flags
(`--fail-on`, `--logger`, `--coverage`) have no coherent meaning across N
variant runs. It refuses on a non-green baseline via a smart-constructor entry
point (green = zero failed/unverified verify rows; `Refused` rows are
permitted, excluded from every oracle, and the effective-oracle size is
reported — honesty applies to the denominator too).

**Exit codes, and the two shapes that report a loss.** The refused baseline
exits 2, gate findings exit 3, and a selected gate that assessed nothing with no
finding exits 4. Two shapes report that loss. `Unassessed` is the first: the
harness dropped the run, so the gate cannot see what the variant would have
shown, and zero findings over it is silence rather than evidence. An empty
denominator holding at least one `NoIndependentOracle` variant is the second:
entanglement emptied the rows entitled to judge, so the run assessed nothing and
a green gate over it would be the mirroring tautology passing itself. The
predicate reads the ASSESSED denominator rather than the derived variant count,
so one variant leaving by another door cannot hide the emptiness. The remaining
two outcomes the "in denominator" table above excludes leave the denominator
*with* evidence — the type system rejected the variant, or the SMT tier
certified it equivalent — so a denominator only they empty is not a loss, and
the denominator column stays a ratio and never a gate. A run that derives no
variant measures the catalog's reach, which is #755's question, not a loss. A
run that assessed nothing writes no `--write-baseline` file: the ratchet's
stored side records what a measurement accounted for.

**Layout.** Variant generation is a pure, deterministic AST-to-AST transform
and lives in `Trulic.Compiler` (netstandard2.0) beside the binder walks it
consumes, pinned by structural goldens. Orchestration and execution live in
`Trulic.Verification` behind an `IMutationRunner` seam (per the concurrency
test-seam rule) over the shared `VerificationPipeline` stage, promoted to take
analyzed modules in and return a run fragment; a third hand-rolled
orchestration of emit/compile/load/execute is exactly the drift that class
exists to prevent. Baseline branch tables pre-classify unreached sites (a
documented over-approximation; the short-circuit blind spot is conservatively
treated as covered) and select the covering entries per variant. The CLI
renders; it decides nothing.

**Docs artifact: out.** Variant results are properties of a tool run, not of
the source; they do not enter living documentation or
`doc-artifact.schema.json`. A schema-pinned JSON run artifact ships with the
command instead.

## Why not the alternatives

- **Stryker semantics wholesale**: a binary kill/survive oracle cannot
  represent defects (`Unverified`), refusal, or analysis rejection without
  misclassifying exactly the honesty-critical cases; "killed by the type
  system" and "killed by the spec" answer different questions.
- **Full oracle per variant**: the proof cache misses 100% by construction, so
  every variant pays full Z3 discharge per proof — a cost cliff with no
  incremental escape.
- **Percentage threshold as the gate**: passes zero-power declarations inside
  a good aggregate, fails builds on aggregate noise, and invites Goodharting
  by agents told to raise the number — the shape of gate the obligation model
  was designed to reject.
- **`--mutate` flag on `compile verify`**: entangles two exit-code contracts
  and an incoherent flag matrix in one command.
- **Excluding check predicates**: blinds the instrument precisely where the
  stated threat (weak `rejects` rows over flawed checks) concentrates.

## Consequences

- CONTEXT.md gains **mutation analysis**, **variant**,
  **distinguished/indistinguishable**, **oracle (of a variant)**, and
  **equivalent variant**; Stryker vocabulary is confined to export seams.
- #82's "mathematical proof that tests defend the code" framing is retired.
  The honest claim: a machine-checked, empirical lower bound on specification
  strength — under-constraint detection, never wrong-constraint. A
  characterization row transcribed from flawed output still scores perfectly;
  only `fulfills` traceability and human review catch that.
- #337 (Stryker.NET over the toolchain's own C# tests) is unaffected;
  "mutation baseline" without qualification refers to #337, not this feature.
- Implementation is gated on a measured per-variant pipeline cost over
  `examples/`: naive per-variant recompile must fit a nightly-CI budget before
  schemata-style amortization (compile-once, switch-at-runtime) is considered —
  that optimization threads through `ExpressionEmitter`, the repo's
  highest-defect-density surface, and is not bought lightly.
- The variant-run loop is lifecycle-heavy (N compiles, N collectible-ALC
  load/unloads, cancellation mid-run); the `IMutationRunner` seam exists so a
  gated fake can pin cancel/dispose/no-stall deterministically before any
  Roslyn is in the loop.
