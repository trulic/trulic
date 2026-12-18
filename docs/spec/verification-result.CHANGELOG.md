# Verification-Result Schema Changelog

Changes to the `VerificationResult` shape produced by the unified verification
runtime (`Trulic.Verification`, ADR-0002) and locked in
`docs/spec/verification-result.schema.json`. Property names and enum values
mirror the C# record verbatim, matching the runtime's `System.Text.Json`
serialization. External consumers — the equivalence harness, the TRX / JUnit
exporters, editor / CI integrations that read `trulic compile` output, and
#207's proof-apply round-trip — can rely on the contract for a given version;
anything not listed in the schema or this changelog is not part of the stable
contract.

The schema is **hand-maintained** (the established `doc-artifact` /
`parse-result` model — the record has no generator). `VerificationResultSchemaTests`
is the CI drift gate: it reflects over the record and its enums and asserts an
exact bijection with the schema's properties, `required` set, and enum members,
then validates real serialized instances against the schema. A record change
that is not reflected here fails that test.

When the shape changes:

1. Bump `schemaVersion` in `docs/spec/verification-result.schema.json`.
2. Update the schema to describe the new shape.
3. Add an entry below describing what changed and why.
4. Update `VerificationResultSchemaTests` if a new field / enum member is added.

## 0.16 — Confirmed defects and empty assertion domains

`Defect` records the kind of defect the run confirms in a `forall` claim.
A defect in the filter carries its line and column. The claim keeps its own location.
For a mix of samples and solver inputs, `CrossCheck.Cases` is null. `Detail` lists the counts and the assertions the run replays.
An empty assertion domain now gives `Unverified` with `CrossCheck.Kind = EmptyDomain`.

## 0.15 — Structured Help, ClaimKind, SolverRefusal, and ThrownValidation

Replaces string-encoded IPC across verification boundaries with structured optional fields on `VerificationResult`:

- **`Help` (new, nullable string).** Carries remedies and guidance separately from `Message` instead of concatenating `Message + "\n" + Help`.
- **`ClaimKind` (new, nullable `claimKind`).** Carries explicit `Verify`, `Forall`, or `ModuleVc` identity so consumers do not rely on `EntryName.StartsWith("forall_")`.
- **`SolverRefusal` (new, nullable string).** Carries the reason Z3 refused a `verify … forall` claim before sampling ran so consumers do not parse `Message` substrings.
- **`ThrownValidation` (new, nullable `thrownValidation`).** Carries typed owner, rejection kind, check label, and error message from `AliasValidationException`, `RecordValidationException`, and sampled landing failures, retiring `VerifyRunner.ThrownLanding` regex scraping.
- **Complete value equality.** `VerificationResult.Equals` and `GetHashCode` now include all fields (`BranchPath`, `Trace`, `Calls`, `Subject`, and the four new fields).

## 0.14 — Operational resource loss

`OperationalResourceFailure` identifies execution stopped by allocation, cancellation
or time resources. The row stays Unverified and cannot distinguish a mutation.
One `Verified` row carries it too: a proven forall claim whose outcome query
stopped after the proof and its cross-check finished. That claim credits no
outcome and is not cached.
`OutcomeReachability` marks module outcome-analysis losses separately from concrete verify rows.
Rational arithmetic has no mathematical bit cap. Operational loss provides no
proof, domain rejection or arithmetic counterexample.

## 0.13 — Cross-check of Z3's answer

`CrossCheck` records what the sampler's interpreter said about Z3's answer
to a forall claim (#1049). It is null for a result Z3 did not answer: a
row, or a claim the sampler answered after Z3 refused.

- `Kind` is `Confirmed` (the run agrees with Z3), `Disputed` (the run
  contradicts Z3), `NotRun` (the run could not answer, for example a
  binding the sampler cannot draw), or `EmptyDomain` (no input satisfies a
  proven claim's domain, so it holds vacuously; error `TRULIC3025`).
- `Detail` says what the run did: the replayed counterexample, the sample
  count, or why it could not run.
- `Cases` is the number of runs that agreed with Z3: 1 for a confirmed
  counterexample or a domain input Z3 supplied, the sampled cases for a
  proven claim. It is null when nothing ran, the run disagreed, or the domain
  is empty.

`VerificationFailureReason` gains `ToolchainDisagreement`. A failed claim
whose counterexample holds when run is `Unverified` with this reason, and a
proven claim that a sample falsifies is `Failed` with it. Both report the
locked error `TRULIC3024`.


## 0.12 — Independent check calls and owner namespaces

`CallRecord.CheckClause` names the zero-based independently invoked checked-type
clause. It is null for a sequential function call. Independent calls never enter
a function body and do not credit earlier clauses. Owner keys follow
[Outcome owners and entry domains](../language-reference.md#outcome-owners-and-entry-domains).
Alias row targets and check call/branch-table keys use the checked-type namespace;
function keys retain their function namespace. Runtime values remain rendered text.
`BoundaryParserCoercionTests.RecordParser_ChecksKeepAvailabilityAccumulationAndDraft`
and `TrulicCoverageTests.SameNamedCheckedDeclarationAndFunction_KeepSeparateOwners`
check the route and namespace boundaries.

## 0.11 — Check-owner subjects

Alias rows mark their conversion as the subject after their input evaluates.
Check owners use call records to attribute evaluated leaves. The record shape
and enum vocabulary stay the same. `TrulicCoverageTests.AliasOwnRows_RecordEveryClause_InOneSubject`
and `TrulicCoverageTests.CheckOwners_RecordEveryLeaf_ThroughSubjectRows` recheck the boundary.

## 0.10 — 2026-11 (current)

`CallRecord.RejectionType` records the full CLR name of the exact rejected kind.
The recorder unwraps `IRejectionUnion` and retains only the string. Private
rejection obligations use this identity with the subject span and callee name.

## 0.9 — 2026-10

The body-entry record (#1281). Source coverage credits a line by what a row
ran, so each row now records the calls its run made.

- **`Calls` (new, nullable).** One `callRecord` per call of an instrumented
  function (one that declares verify blocks) the entry's run made, in call
  order: the function, its rendered arguments, how many `check` clauses it
  evaluated, whether the body began, the last body line it began, how it left
  and the rendered result. Null when the run called none or never executed.
  Excluded from record equality, like `Trace`.
- **`callRecord.PathFrom`, `callRecord.PathTo`.** The span of the row's
  `BranchPath` that the call recorded, callees' steps included, as indexes
  [`PathFrom`, `PathTo`). A row that calls a function twice credits a line
  only by a call that ran it on its own outcomes, so coverage reads each
  call's span, not the whole row's path.
- **`callRecord.Capabilities`, `callCapability` (new).** A contextual
  function's capabilities, in declaration order, each with the value the
  call ran with, rendered (`Name`, `Value`); empty for any other function.
  With `Arguments` they are all the call's inputs.
- **`callExit` (new enum).** `Returned`, `Rejected`, `Threw`. A record whose
  `Exit` is null names a call no exit recorded: the run ended with it still
  open. Its `Result` is null too, and it reached no clause and no line.

## 0.8 — 2026-10

The landing gate (#751). One claim family for a value that lands at a
constrained alias.

- **`ModuleVcClaim.AliasLanding` (new).** One row per landing the gate
  reads: a value that lands at an alias with a `check`, read by Z3 from the
  function's facts, other than a constant the build judges. For a landing
  whose checks the function does not all declare as rejections, `Verified`
  when every such check holds on every path that reaches the landing,
  `Failed` with the counterexample in its `Message` when Z3 finds a value
  that fails one, and `Refused` or `Unverified` when the proof needs a fact
  Z3 does not read; every such row that is not `Verified` is the build error
  TRULIC3020 at the landing. A landing whose rejections the clause carries
  owes no proof: its row is `Verified`, or `Failed` with `Reason`
  `TypeUninhabited` when the code reaches it and no value it takes there
  passes the checks, which is the build error TRULIC2173.

## 0.7 — 2026-10

Guarded arrows (#744). Two claim families and one reason for a transition's
`when` chain, whose arrows are read top down, first match wins.

- **`ModuleVcClaim.TransitionArrowReachability` (new).** One row per arrow of a
  guarded chain: some input takes it. A fully shadowed arrow is `Failed`.
- **`ModuleVcClaim.TransitionFallthrough` (new).** One row per chain that
  `otherwise rejects` closes. `Verified` when some input falls through, and the
  row carries that input as its `Witness` and in its `Message`
  (`… e.g. reason = Transient, attempts = 2`). An `otherwise` no input reaches
  is `Failed`.
- **`VerificationFailureReason.TransitionArrowUnreachable` (new).** The reason
  on both `Failed` outcomes.
- **`Witness` on a `Verified` row.** A fallthrough row is the first `Verified`
  row that carries a witness; every other `Verified` row still has none.
- A chain the encoder refuses is `Refused` with the refusal's own reason, and
  the build reports TRULIC3006 on the transition: its arrows are uncertified.

## 0.6 — 2026-10

Adds `SampledCases`, because one claim kind now has two ways to be `Verified`
(#922). The `proof` and `conjecture` blocks are gone. A universal claim is a
`verify "label" forall (...)` block: Z3 tries it first, and the sampler tries
it only when Z3 refuses.

- **`SampledCases` (new, nullable integer).** The number of cases the sampler
  ran. It is null when the sampler did not run. A `Verified` row with a count
  is sampled, not proven: a consumer that treats `Verified` as proven must read
  this field, and the compiler never uses such a row as an axiom. A `Refused`
  row with a count is a claim that the sampler could not answer either; its
  `Reason` is still Z3's.
- **`Reason` on a sampled `Verified` row.** `Reason` was null on every
  `Verified` row. A sampled `Verified` row now keeps the reason Z3 refused, so a
  consumer can tell why the claim was sampled. Every other `Verified` row still
  has a null `Reason`.
- **Entry names.** A universal claim's `EntryName` is `forall_{Function}_{label}`.
  The `proof_` and `conjecture_` prefixes are gone.
- **Descriptions.** Text that named `proof` and `conjecture` rows now names
  `verify … forall` claims. No enum member changed.

## 0.5 — 2026-09

Adds `OutOfModuleCall` to `VerificationFailureReason`, and narrows two reasons
already in the vocabulary so a consumer that ranks demand by reason reads a
truthful count (#897).

- **`OutOfModuleCall` (new).** A `proof` refused because it reaches a call
  whose body the module cannot see — an imported pure helper this tier does
  not inline (#66). It used to arrive with NO reason at all, because the
  refusal-predicate path built its result without one; the schema has always
  said a reason is set on every non-`Verified` result. The member is new
  because no existing one names an unreadable body: `RefusedOperator` is an
  operator the tier cannot state, and `ExternTaint` is permanent.
- **`RefusedOperator` (widened).** It now also carries a refusal the encoder
  raises outside an equality — a projection the tier cannot model (a civil
  component of a date, ADR-0029), `DateTime` arithmetic, a slot whose written
  term names another timeline, a member whose receiver does not encode as a
  sequence. Each of those reported `EqualityInexpressible` before, although no
  `==` was involved.
- **`EqualityInexpressible` (narrowed).** It is now the equality family and
  nothing else: every refusal it carries is raised while an `==` is expanded.
  That is what makes a count of it a count of demand for a datatype or
  sequence encoding.

A `proof` refused by the refusal predicate also carries a reason now:
`RefusedOperator` for a non-exact `Decimal` operation, `OutOfModuleCall` for an
unreadable body, `ExternTaint` for a reached `extern`.

A `conjecture` the sampler did not verify carries one too, and a refused
sampling reports which of the sampler's four declines it was rather than one
answer for all four: an `extern` target reports `ExternTaint`, a body-less
target `OutOfModuleCall`, and a binding no generator covers or a run where no
sample reached the assertions reports `DischargeDeferred`. `DischargeDeferred`
therefore now appears on `Refused` rows as well as `Unverified` ones; `State`
carries that difference, and the reason says only that nothing was discharged.

No diagnostic code and no severity moves: only `ExternTaint`,
`TimeoutInDischarge` and `DefectFreedomUnproven` steer a diagnostic, and none of
them changes hands.

`OutOfModuleCall` is INSERTED between `ExternTaint` and `RecursiveEnvelope`
rather than appended, so the ordinal of five members shifts. Nothing in the
repository depends on an ordinal: the schema states string-valued enums, the
exporters render by name, and no integer is persisted or round-tripped. A
consumer that binds to the C# enum by VALUE rather than by name is the one this
would break, and the contract has always been the name.

## 0.4 — 2026-09

Adds optional `ProofEvidence` to a verification result. Each entry names one
proof obligation, whether its assumptions are contradictory, and which encoded
source assumptions occur in or are absent from the returned unsat core. The
report distinguishes an unavailable solve from evidence that was not requested
(#899).

## 0.3 — 2026-07

### 2026-09 — Encoder errors use Trulic type names (#954)

Arithmetic and Boolean operand errors name the Trulic base type. They do not
expose an SMT sort such as `Int`, `Bool`, or `(Seq ListElement)`. The result
shape, state, and `EncoderError` reason do not change.

### 2026-09 — An unstatable ordering carries `RefusedOperator` (#908)

The proof tier refuses an ordering over a sort it cannot order. No property and
no enum member changes, so `schemaVersion` does not move. What moves is which
member such a row carries, and a consumer that routes on the reason reads it.

- **`verificationFailureReason`** answers `RefusedOperator`, not
  `EqualityInexpressible`, where the tier declines the COMPARISON `<`, `<=`, `>`
  or `>=`: over a sort it cannot order (a `String`, a `DateTime`, a shape, an
  entity, a list or a map), over a pair with no common sort, and over two
  timeline names that disagree. Those are the three exits of the ordering path.
  The claim reaches no equality position, and the `EqualityInexpressible`
  definition above is written for one, so the ordering case was never inside it.
  `RefusedOperator` is the widenable "can't-yet" this is: the tier is narrow,
  and the claim may hold.

  **A refused OPERAND is a different answer, and a consumer routing on the
  reason has to expect it.** The encoder encodes both operands before it reads
  the operator, so an operand it cannot state — a string literal naming no
  whole number is the common one — refuses first and keeps
  `EqualityInexpressible`. `>=` and `==` report such a row identically, which is
  the test of whose fault it is.

  The rule keys on what the OPERATOR asked for, so it does not run the other
  way. `EqualityInexpressible` still answers for a decline that is neither an
  ordering nor an `==` — `DateTime` arithmetic is the one a consumer meets
  first. Narrowing that member to the equality position alone is a separate
  change and this entry does not make it.

### 2026-07 — Entity identity projection in the SMT tier (#367)

The proof tier now expands `==` to the §3.7.5 declared equality of the operand
type: a shape compares field-wise, an entity by its identity projection
(`eq(a, b) ⇔ id(a) = id(b)`) over uninterpreted projections of its identity
fields. Additive to the record shape — no property added or removed — but the
`Reason` vocabulary gains a member, which is part of the frozen contract.

- **`verificationFailureReason`** gains `EqualityInexpressible`: the obligation
  reaches an equality position whose declared equality the encoder cannot
  expand — a collection, envelope, union, trait, or bare type parameter; a type
  the module cannot see (including one hidden behind a selective import); a
  name two visible declarations claim with differing structure; or an expansion
  past the encoder's comparison budget. The outcome is `Refused` rather than a
  discharge against an opaque sort whose `=` is not the declared equality.

## 0.2 — 2026-07

### 2026-07 — Decision-table coverage & reachability VCs (#394)

Adds the whole-module verification-condition families for `table` expressions
(ADR-0003). Additive to the record shape — no property added or removed — but
the `Claim` and `Reason` enum vocabularies gain members, which are part of the
frozen contract, so the version bumps.

- **`moduleVcClaim`** gains `DecisionTableCoverage` (the table's row predicates
  cover the input domain) and `DecisionTableReachability` (no row is fully
  shadowed under first-match), discharged over numeric / Money / String-literal
  / Boolean columns. Boolean reachability always; Boolean-only coverage only on
  alias-check / transition roots where the syntactic exhaustiveness tier doesn't
  run. A column of an unencodable sort makes the table Refuse.
- **`verificationFailureReason`** gains `TableCoverageGap` (a bounded hole in
  the input domain — `Failed` with a `Witness`), `TableRowUnreachable` (a row
  fully shadowed under first-match — `Failed`), and `TableDomainOpen` (the
  uncovered region is an unbounded tail, so totality needs a wildcard row —
  `Refused`, deferring to the TRULIC2014 warning).

## 0.1 — 2026-07

### 2026-07 — Initial pinned VerificationResult contract (#293)

First locked version. Freezes the shape that shipped as a C# record only
through v0.2 (ADR-0002 deferred the schema during the churn window). Covers the
full record:

- **Four-state model** — `State` is one of `Verified`, `Failed`, `Unverified`,
  `Refused` (locked from #200's grilling). Severity rendering (exit codes,
  warning vs error) happens at diagnostic emission, not in the record.
- **Location + identity** — `EntryName`, `SourceFile`, `Line`, `Column`,
  `TargetFunction` (all always present).
- **Failure detail** — `Message`, `Actual`, `Expected` (rendered for `Failed`
  rows), and `Reason` (`verificationFailureReason`), set on every non-`Verified`
  outcome. The reason vocabulary includes ADR-0009's `DefectFreedomUnproven`
  (overflow-freedom not established over the domain → `Refused`) and ADR-0010's
  `RejectionProducibilityUnknown` (guard satisfiability undecided → `Refused`).
- **Module-VC metadata (ADR-0003)** — `Claim` (`moduleVcClaim`, `None` on
  verify / proof / conjecture rows), `Tier` (`vcTier`), `Witness`
  (`witnessModel` — the SAT-failure counter-example tree), and `ConsumedSymbols`
  / `ConsumedProofs` (`consumedRef` multi-sets, #207 cache-key inputs).
- **Trace data** — `TraceHashes` (#42 distinct-trace fingerprints), `BranchPath`
  (source-coverage branch steps), and `Trace` (#344 value-level execution trace;
  diagnostic-only, excluded from record equality).

Serialization contract: PascalCase property names (no naming policy) and
string-valued enums. Enum spellings are the C# member names verbatim; the four non-`None`
`moduleVcClaim` members intentionally match the doc-artifact schema's
`moduleVcClaim` (there rendered camelCase for the documentation surface).

**Deferred — provenance fields (#207).** The record does not yet carry the
`@from-proof(run-id, encoder-version, solver-result)` provenance triple the
proof-apply counter-example workflow needs. Those are not invented here: they
will be added, with a `schemaVersion` bump and a changelog entry, when #207's
proof-apply round-trip stabilizes. `ConsumedSymbols` / `ConsumedProofs` are the
only #207 cache inputs present today.
