---
status: accepted (per-variant pipeline and the schemata consequence superseded in part by ADR-0037, and the execution of pure-scope variants by ADR-0049; editor-only mutation projection superseded in part by ADR-0046; the offered row's result superseded by ADR-0086)
date: 2026-08-05
amended: 2026-12-20
---

# Mutation analysis measures distinguishing power natively

> **Amendment 2026-12-20 (#1880).** A survivor's offered row stated the
> result that the code gives, so an author who accepted it copied the code
> into the specification. The message and the **Add verify row** quick fix
> now offer the row's input with a blank result, such as `(20) == ___`
> ([ADR-0086](0086-editor-drafts-leave-the-result-to-the-author.md)). The
> validated row stays as evidence, and the input is offered only when that
> row passes the original and fails the variant. Read "offers the row" below
> as "offers the row's input".

> **Amendment 2026-12-18 (#1883, #1849).** A shipping fee changed at
> exactly 20 characters. A thousand samples missed that length when a
> helper read it in another module. More samples only move the blind spot.
> This supersedes the sampled credit of 2026-11-04. Only a proof or a
> complete comparison can remove an equivalent variant. Keep the samples
> to find differences and explain unresolved comparisons. Discard old
> baseline and editor verdicts because they can hide survivors.
>
> A complete comparison can cover an infinite set of names when all
> operations respect a renaming that fixes the literals. Include every
> literal from both programs and enough distinct fresh names for all
> parameters. Each assignment then has a representative with the same
> equality relations. Check every combination with the finite union
> cases. An unsupported operation in any callee, an incomplete run or a
> product over the limit gives no credit. This restriction can leave
> equivalent variants for an author to investigate.
>
> A solver budget could also change a row failure into an apparent
> rejection by analysis. This supersedes the lost proof rule of
> 2026-10-21 and point 6 of [ADR-0042](0042-an-unproven-landing-does-not-build.md).
> A failed obligation distinguishes a variant. A refusal or a timeout
> leaves other evidence, including independent rows, available to judge it.
> The original source still needs a proof for every landing.

> **Amendment 2026-12-17 (#1816).** A caller can route an unchanged example
> around a boundary. This let a build reuse a verdict after the example
> stopped distinguishing the variant. The [rows hash](../../CONTEXT.md#compiler-and-runtime)
> now includes the transitive Logic Hash of each caller whose rows can judge
> the declaration. A named example can also move an input. Its value lies
> outside the Logic Hash, so include the specifications of the types that
> supply examples, even through another example. These choices can cause
> extra measurements after edits to other paths or examples on the same
> type. They avoid a new sweep of unrelated declarations.
>
> Only a failure of an example against the exact variant establishes that
> the example caught it. A suggested input or an executed branch cannot
> establish this. Keep example identities in the local measurement and
> disclose references to current verified examples in the documentation.
> The shared baseline need not store row names or authorize a citation.
>
> A type and a function can share a name. The type name alone cannot
> identify an executable owner. An edit to an unused initial state has
> no such owner. Keep its verdict in the module total with an empty
> owner list so the function cannot inherit it.

> **Amendment 2026-12-01 (#1463, [ADR-0046](0046-live-editor-mutation-evidence.md)).**
> This supersedes the two editor-only sentences below ("no new editor feature is
> required" and "The editor reads the last build's source-pinned result" as the
> sole source of hover evidence). When source edits move a declaration past the
> last build, the language server runs rows-only live mutation in memory after
> an idle delay, reading `.trulic/mutation-cache/` (amended by #1649: a pure import closure runs its baseline on the Core-IR evaluator, [ADR-0049](0049-core-ir-evaluator.md)).
> Build evidence from `.trulic/mutation-results.json` still outranks live
> evidence when hashes match, and only `trulic compile` runs proof and
> equivalence tiers, publishes `TRULIC3017`, offers the **Add verify row** quick
> fix, or writes `.trulic/mutation-results.json` and `mutation-baseline.json`.

> **Amendment 2026-11-19 (#1445).** A build measures mutations even without a
> baseline file. This supersedes the off-by-default behavior introduced in
> #922. An absent baseline names no declarations, so each build measures them
> until `--update-baseline` records the baseline. A build fails if it cannot
> run mutation analysis.

> **Amendment 2026-11-04 (#1285).** Equivalence compares the declared runtime
> input domain. Z3 compares modeled fault domains and compares returned values
> and rejection payloads where neither version faults. Ordinary `forall` claims
> still require defect-freedom. A refusal or `unknown` goes to deterministic
> sampling, except when either version reaches an extern. Sampling reuses one
> assignment for both versions, including concrete body literals, numeric
> boundaries, String names and an unseen name, supported record fields and a
> seeded random fill. `MutationPolicy.EquivalenceSampling` owns its constants.
> Lost or unsupported evaluations never establish equivalence. Sampling retains
> typed counts, exclusions, loss, seed and
> prover provenance. TRULIC3017 offers a sampled counterexample row only after
> that row passes the original and fails the variant. Schema 0.5 stores exact counts and typed variant verdicts,
> including the actual sample counts, seed, boundary inputs, parameter domains
> and a digest of the complete assignment schedule. Unchanged declarations
> reuse only complete current-producer measurements, as required by
> [ADR-0044](0044-exact-rational-arithmetic.md). Builds replay survivor diagnostics.
> Schema 0.3 and its human-acceptance keys are retired (#1280/#1285).
> A refused or disproved survivor remains TRULIC3017 on every build.
> The typed doc model renders owner and module figures without percentages, where
> [Rendered evidence](../language-reference.md#612-mutation-analysis) places them;
> zero variants says "no variants". Pages show counts; JSON retains each variant.
> Only a validated row is source text. Witnesses and observed outcomes are
> display text and make no claim that their type names resolve in the row owner.
> The evidence block replaces the old Obligations line. Transition cells name
> the rows and claims that reached their source arrow. The existing editor hover
> shows the same mutation vocabulary; no new editor feature is required.
> Executable owners and recorded claim hosts are separate identities; their joins
> follow [the generated evidence rule](../coverage.md#generated-evidence-blocks).
> `SampledEquivalenceTests` pins the mechanism and historical migration set.

> **Amendment 2026-10-21 (#922).** The `proof` and `conjecture` keywords are
> removed. A universal claim has one spelling, `verify "label" forall (…) [where
> …] { … }`, allowed only on a function's `verify` block. Z3 answers it first.
> Only when Z3 refuses does the sampler answer it, and the refusal still warns
> (`TRULIC3006`). Claim badges follow
> [the language reference §6.9](../language-reference.md#69-universal-claims-verify--forall). Below, read "`proof`" as the Z3 tier of a `verify …
> forall` claim and "`conjecture`" as the sampler tier that answers after a Z3
> refusal. Universal blocks — proven and sampled — judge mutation variants. A failed claim
> distinguishes the variant. A sampled baseline is judged by the sampler under
> the pinned seed.

Issue #82 proposed native mutation testing: perturb the user's `.trulic` logic
and check that their `verify` blocks notice, so a reviewer can tell whether
AI-authored verifications actually defend the code. An eight-persona review and
grilling (2026-08-05) established that the technique is genuinely native to
Trulic — it is the missing third instrument beside the trace-count
obligation (quantity, since replaced by the outcome obligation, #302) and
TRULIC3005 trace distinctness (path coverage, now: every outcome taken), measuring
semantic *sensitivity* — but that Stryker's model (binary oracle,
killed/survived vocabulary, percentage threshold) cannot be transplanted onto
the four-state verification model. This ADR records the native re-derivation.

> **Amendment 2026-10-21 (#922).** Mutation analysis is a step of
> `trulic compile`, not a command of its own: `compile mutate`, its flags, its
> exit codes and the JSON run artifact are removed. The build ratchets against
> one `mutation-baseline.json` at the root when present ([ADR-0050](0050-projects-references-and-workspaces.md):
> each project's folder holds its own, and a workspace compile ratchets each member against its own). [ADR-0044](0044-exact-rational-arithmetic.md)
> requires current-producer evidence before unchanged declarations can reuse verdicts.
> Missing, expired or incomplete live evidence triggers measurement. A survivor fails the build under the
> [minimum evidence rule](0067-one-verification-standard.md). Re-discharging the mutated declaration's proofs and the equivalence
> check always run. `VariantsLost` and `NothingAssessed` fail the build.
> `trulic compile --update-baseline` can record a survivor, which still fails the build. A failed or unverified
> verify row fails the build and prevents measurement of its declaration alone
> (#922 Q48, [ADR-0067](0067-one-verification-standard.md)). The **Command**, **Exit codes** and **Docs
> artifact** sections below record the original decision; this block is the
> current one.

> **Rows and incremental evidence (#922, superseded schema).** The rows hash
> covers the specification blocks that can judge a declaration. A new row
> re-measures what it judges, even if executable logic stays unchanged.
> The current schema and diagnostic replay rule are the #1280/#1285 amendment
> above. The editor reads the last build's source-pinned result and offers a
> distinguishing row as a quick fix after the row passes the original and fails
> the variant.

> **Amendment 2026-10-30 (#755).** The catalog gains five edits.
> `ArgumentTransposition` swaps two adjacent arguments of a call whose callee
> declares the two parameters with one type. `ParameterTransposition` makes a
> body read two adjacent parameters of one declared type in each other's place,
> so rows that are symmetric in two inputs show. `RoundingDigitStep` steps
> `to N` to `to N-1` (never below 0) and `to N+1`, and a literal `by` increment
> to a tenth and ten times itself. `VariantValueStep` steps a variant written
> as a value outside a table cell, a match arm result, an arrow target and a
> rejection. `GuardDeletion` removes an `if` without `else` and drops a match
> arm's `when` guard. A variant step, in every position, takes the next
> declared variant whose payload has the same shape. Numeric candidates follow
> [ADR-0044](0044-exact-rational-arithmetic.md): quantization retains Rational
> across precision zero, and bounded representation conversions stay explicit.
> The baseline (current schema 0.4)
> names the catalog version that measured it. Another catalog mutates every
> declaration. Only `--update-baseline` writes the file, so a plain build
> measures again until the new catalog is recorded. A
> transposition declines when the body binds either name again, and when it
> reads the pair symmetrically, up to the order of the operands of `==`, `!=`,
> and of `+` and `*` over numbers whose operands call nothing, and the two
> arguments at the call call nothing either (the first rejection of two calls
> depends on their order): that swap is the original, and the
> shared-fault rule above can establish equality despite a common overflow.
> The catalog still omits these syntactic no-ops.

> **Amendment 2026-11-24 (#1484).** `ArgumentTransposition` also transposes the
> receiver and divisor of integer `.mod` and `.rem` (`a.mod(b) -> b.mod(a)`,
> `a.rem(b) -> b.rem(a)`). When the original receiver is unguarded, `TRULIC2053`
> classifies the transposed mutant as `DistinguishedByAnalysis`; when both
> operands are provably nonzero, the mutant measures the specification rows.

> **Amendment 2026-11-11 (#1051).** The catalog removes one operand from each
> Boolean connective in a `check`. A check with no connective becomes `true`.
> The edit applies only to check conditions, because a body connective is an
> implementation choice rather than a contract clause. Checked aliases retain
> their base and parent domains during equivalence. A disproved alias edit
> supplies only a candidate input. The interpreter confirms that the predicates
> differ there, then compares the complete subjects by result or rejection
> identity before it proposes a constructor row with the original outcome. The
> only generated source is that row; the edit quotes the author's own code.

> **Amendment 2026-11-13 (#1374).** Four edits join the catalog.
> `ConditionNegation` is a new member (#1371): it negates the condition of an
> `if` with an `else`, statement or expression, when the condition holds no
> comparison, connective or negation. Skipping those never hides a survivor:
> an edit inside the condition changes its value only on some inputs, and
> whenever the negation survives, both branches agree on every row, so that
> inner edit survives too. A row on which the two branches give different
> results distinguishes the negation; a branch that no row takes is a finding
> of the outcome obligation. The negation of a transition arrow's guard
> (`ArrowGuardEdit`) predates #1374 and stays unconditional. A Boolean literal
> is an enumerable value, so a written `true` or `false` flips wherever a
> written variant steps (#1039): one rule, and the operator name says where
> the edit landed. That is `TableCellFlip` in a table cell,
> `MatchArmResultStep` in a match arm result, and `VariantValueStep` in a
> `return`, a `let`, an argument or a field. A Boolean literal that is an
> operand, an `if` condition, a `when` guard or a whole `check` condition is
> left to that operator's, condition's, guard's or check's own edit. `NegationRemoval` widens to an arithmetic
> negation (#1372): `-x` becomes `x`, and a negative numeric literal is not
> edited. `ArithmeticSwap` widens to `*` to `+` where `*` to `/` would change
> the type, as for an `Integer` product (#1373). A `Decimal` product keeps
> only its swap to `/`, which analysis refuses (TRULIC2053) unless the divisor
> is proven non-zero, so no row is asked for. The three widened edits keep
> their names because each is the same edit at a new position. A root that
> writes a field as `self.Field` derives the edits of the bare spelling.
> Catalog 8 re-measures every declaration once.

> **Source identity (#1280).** Logic, specified and rows hashes follow binder
> identities in the declaration's source scope. Field labels, literal text and
> same-named declarations outside that scope add no dependency. Proof keys,
> incremental descriptors, mutation oracle closure and editor scheduling use
> that owner.

## Decision

**Oracle: verify rows by default; proofs opt-in.** A variant run executes only
verify rows. Proofs, conjectures, and module VCs do not run per variant by
default; a flag re-discharges proofs per variant (vacuous-proof detection) at
full SMT cost, and any future conjecture participation pins the sampler seed to
the *original* program's hash — a variant-derived seed makes classification an
artifact of seed drift. The report always names the excluded tiers: a result
against a partial oracle is a different claim and must say so.

Pipeline consequence: the per-variant stage is emit → compile → load → execute
(`VerifyRunner` phases 3–6). The SMT phases and the outcome obligation
(TRULIC3005) never run per variant by default, and the proof cache is neither read nor written
during variant runs (`cacheRoot: null`) — every variant's Logic Hash is fresh,
so cached entries would be permanent garbage. ADR-0037 adds one load for
every variant that splices into a schema, and a separate variant outcome
cache; the proof cache stays out of variant runs.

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
`and`/`&&` spellings); applicability consults the typing pass (`Hir/HirTyping`, [ADR-0048](0048-typed-hir-lowered-core-ir-and-runtime-internal-quarantine.md)) so
type-invalid edits are never generated. v1 catalog: relational, arithmetic,
and boolean operator swaps; negation removal; rounding-mode flips on rounded
division; rejection-kind substitution within the declared closed set;
decision-table cell flips; and typed intrinsic replacements through compatible
member substitution, receiver replacement, result reversal (a flattened list), reversal of the parts a `join` concatenates, or `==` in place of `equalsIgnoringCase`; and
collated-sort capability elision from `sort(key, Collation)` to `sort(key)`.
A match-arm result step joins that list at the other construct which writes one
result per branch. An arm whose result is a variant steps to the next declared
variant whose payload has the same shape (zero-payload only before the
amendment of 2026-10-30). It answers #755 gap 3, narrowed to a variant
result so the variant count stays linear. The amendment of 2026-10-30 adds the
rest of #755.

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
declared runtime input domain, with equal modeled fault domains and equal
observations where neither version faults. Ordinary claims retain ADR-0009
safety. Refused or unknown queries can use exhaustive comparison or a search
for differences. Extern-tainted functions keep the row oracle. The sampler never turns an
unsupported evaluation or a lost input into agreement. A distinguishing sample
offers the original outcome as a row only after that row passes the original
and fails the variant. The row renderer searches the owner's legal type
spellings and semantic validation rejects a spelling that resolves elsewhere.
Witness and observed-outcome text is display only. The preserved
migration set and duplicate-rank control are in `SampledEquivalenceTests`.
A final refusal remains indistinguishable with its cause.
Check-edit and checked-alias equivalence follow [ADR-0044](0044-exact-rational-arithmetic.md).

**Command: `compile mutate`.** A separate command in the `compile X` family —
mutation answers a different question (specification strength, not code
correctness) on a different runtime profile, and `compile verify`'s flags
(`--fail-on`, `--logger`, `--coverage`) have no coherent meaning across N
variant runs. It refuses on a non-green baseline via a smart-constructor entry
point (green = zero failed/unverified verify rows; `Refused` rows are
permitted, excluded from every oracle, and the effective-oracle size is
reported — honesty applies to the denominator too).

**What the run lost is one fact, computed once.** `MutateMeasurementLoss`
folds the run's counts into a `MutationLoss` — `NoLoss`, `VariantsLost`,
`NothingAssessed`, `NothingDerived` — and every output reads that value: the
console line, the run artifact's `Loss` field, the `--write-baseline` decision
and the exit code. No consumer re-derives it, so none of them can answer
differently. `VariantsLost` is the harness dropping a variant, so nothing judged
it. `NothingAssessed` is an empty ASSESSED denominator holding at least one
`NoIndependentOracle` variant: entanglement emptied the rows entitled to judge,
and reading the assessed denominator rather than the derived count is what stops
one variant leaving by another door from hiding it. The remaining two outcomes
the "in denominator" table above excludes leave the denominator *with* evidence
— the type system rejected the variant, or a proof or exhaustive comparison established equivalence
— so a denominator only they empty is `NoLoss`, and the denominator column stays
a ratio and never a gate. `NothingDerived` is the catalog's reach, which is
#755's question.

**Exit codes.** The refused baseline exits 2, gate findings exit 3, and a
selected gate over a run that reports `VariantsLost` or `NothingAssessed` with
no finding exits 4. `NothingDerived` exits 0, and an informational run exits 0
whatever it lost: a gate is what turns a loss into a verdict, and
`MutateExitCode` is the only place it enters. `--write-baseline` is not a gate
and takes no gate condition — it declines on ANY loss, because the ratchet's
stored side records what a measurement accounted for, and the invocation that
creates a baseline is exactly the one that selects no gate. It also records
EVERY declaration the hasher covers, which is sound because every run covers
the whole system (#922 removed `--target`): a scoped run would file
whole-tree hashes off one declaration's measurement, absolving the rest until
their logic next changes — the ratchet's own silent green.

**Layout.** Variant generation is a pure, deterministic AST-to-AST transform
and lives in `Trulic.Compiler` (netstandard2.0) beside the binder walks it
consumes, pinned by structural goldens. Orchestration and execution live in
`Trulic.Verification` behind an `IMutationRunner` seam (per the concurrency
test-seam rule) over the shared `VerificationPipeline` stage, promoted to take
analyzed modules in and return a run fragment; a third hand-rolled
orchestration of emit/compile/load/execute is exactly the drift that class
exists to prevent. Baseline branch tables and control prerequisites select the
entries that reach each variant. Guard, condition and check leaves require
the short-circuit operands that let evaluation reach them. Positions outside
recorded spans or prerequisites select extra execution conservatively. The
[owner and entry-domain rule](../language-reference.md#outcome-owners-and-entry-domains)
defines outcome reachability. The CLI renders; it decides nothing.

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
- #337 (Stryker.NET over the toolchain's own C# tests) is a separate local
  measurement with no gate and no baseline; **Mutation baseline** names this
  feature's `mutation-baseline.json`.
- Implementation is gated on a measured per-variant pipeline cost over
  `examples/`: naive per-variant recompile must fit a nightly-CI budget before
  schemata-style amortization (compile-once, switch-at-runtime) is considered —
  that optimization threads through `ExpressionEmitter`, the repo's
  highest-defect-density surface, and is not bought lightly. ADR-0037
  supersedes this point: the schema splices emitted C# text and leaves the
  emitter as it is.
- The variant-run loop is lifecycle-heavy (N compiles, N collectible-ALC
  load/unloads, cancellation mid-run); the `IMutationRunner` seam exists so a
  gated fake can pin cancel/dispose/no-stall deterministically before any
  Roslyn is in the loop.
