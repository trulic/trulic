# Module: Trulic.Verification.VerificationPolicy

_Numeric model: `exact-rational-v1` (language reference §4.8)._

## Rationale

> Single source of truth for how the four-state verification outcome model
> (ADR-0002) is folded, exported, and rendered by the toolchain: TRX and
> JUnit export outcomes, documentation badges, worst-outcome precedence,
> proof-engine outcome classification, diagnostic selection, proof-cache
> eligibility, and the CLI exit-code decision. The exporters, converters,
> and commands call the functions generated from this module instead of
> re-implementing the policy — the toolchain is its own first adopter.

## Unions

### `VerificationState`

The four-state outcome model locked by ADR-0002.

- **`Verified`**
- **`Failed`**
- **`Unverified`**
- **`Refused`**

### `DefectKind`

The closed defect category a partial operation reaches (ADR-0009). Every
tier that reports a defect names it from this set.

- **`ArithmeticOverflow`**
- **`DivisionByZero`**
- **`OutOfBoundsIndex`**
- **`NonRepresentableConversion`**

### `ClaimKind`

The claim kinds that produce verification result rows. A Forall claim is
a `verify … forall` block: Z3 proves it, or samples it when Z3 refuses.

- **`Verify`**
- **`Forall`**
- **`ModuleVc`**

### `CrossCheckFinding`

What the run's check of Z3's answer to a forall claim found (#1049).
Disputed: the run contradicts Z3, so the toolchain is wrong. EmptyDomain:
no input satisfies the claim's domain, so Z3's proof holds vacuously, and
the claim is the author's to fix.

- **`NoFinding`**
- **`Disputed`**
- **`EmptyDomain`**

### `DiagnosticSeverity`

Severity a policy-selected diagnostic is reported at.

- **`Info`**
- **`Warning`**
- **`Error`**

### `DiagnosticChoice`

Whether a claim outcome surfaces a diagnostic, and if so which code at
which severity. NoDiagnostic covers outcomes rendered through other
channels (results, decorations, module-VC ownership).

- **`NoDiagnostic`**
- **`Emit`(Code: String, Severity: DiagnosticSeverity)**

### `ProofEngineOutcome`

Proof-discharge engine outcomes. ExternTainted is a permanently
undischargeable proof — distinct from Refused, which is a documented
encoder boundary that later encoder versions may widen.

- **`Verified`**
- **`Failed`**
- **`Refused`**
- **`Unverified`**
- **`ExternTainted`**

### `RefusalKind`

Why the #268 refusal predicate blocked a proof. Operator (a non-exact
Decimal operation) and OutOfModule (a callee body the encoder cannot
see) are widenable "can't-yet" boundaries; ExternTaint is the permanent
"can't-ever" line.

- **`Operator`**
- **`OutOfModule`**
- **`ExternTaint`**

### `Producibility`

Symbolic producibility of a declared rejection variant (ADR-0010, tier 2):
SAT over the guard/path condition is Producible, UNSAT is Dead (a dead
contract member), and an undecided solver result is Unknown.

- **`Producible`**
- **`Dead`**
- **`Unknown`**

### `RejectionDischarge`

The discharge form for one rejection-completeness variant (ADR-0010),
witness-first then symbolic. Witnessed and SymbolicLive are Verified; the
two Dead forms are Failed ("No Dead Contract Members"); RefusedUnknown is
Refused. The form is retained so consumers can tell a witnessed VC from a
symbolic one, and a syntactically-dead variant from a UNSAT-dead one.

- **`Witnessed`**
- **`SymbolicLive`**
- **`DeadNoSite`**
- **`DeadUnsat`**
- **`RefusedUnknown`**

### `ClaimBadge`

The badge a claim's outcome renders as in the docs (#407, #922, #1392).

- **`Verified`**
- **`Proven`**
- **`Sampled`**
- **`Refused`**
- **`Unverified`**
- **`Failed`**

## Functions

### `pure RefusalOutcome(kind: RefusalKind): ProofEngineOutcome`

Engine outcome for a refused proof: extern taint is permanently
undischargeable and must not be masked as an ordinary refusal, so it
keeps its own outcome (surfaced downstream as Unverified/TRULIC3013);
every widenable refusal reports the documented encoder boundary.

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Refusal classification** _[verified]_
  - `RefusalKind.Operator` == ProofEngineOutcome.Refused
  - `RefusalKind.OutOfModule` == ProofEngineOutcome.Refused
  - `RefusalKind.ExternTaint` == ProofEngineOutcome.ExternTainted

### `pure DefectLabel(kind: DefectKind): String`

The name a verdict prints for a defect (ADR-0009). One phrase per kind, so
a reader of a row learns which partial operation the run reached, and every
tier that names a defect reads the same phrase: the sampler's failed row
and the Z3 tier's refusal both render from here.

**Evidence:** 4 outcomes · 4 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 4

**Mutation:** no variants

**Verified behaviors:**

- **the phrase per defect kind** _[verified]_
  - `DefectKind.ArithmeticOverflow` == "arithmetic overflow"
  - `DefectKind.DivisionByZero` == "division by zero"
  - `DefectKind.OutOfBoundsIndex` == "out-of-bounds indexing"
  - `DefectKind.NonRepresentableConversion` == "non-representable conversion"

### `pure TrxOutcome(state: VerificationState): String`

TRX per-test outcome attribute. Unverified counts as failed so CI never
reports an unproven claim as green; Refused maps to NotExecuted so TRX
consumers treat a documented refusal as skipped, not build-breaking. TRX
has no state for an unproven claim, so TestNodeOutcome keeps it separate
where the platform allows it.

**Evidence:** 4 outcomes · 4 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 4

**Mutation:** no variants

**Verified behaviors:**

- **TRX outcome per state** _[verified]_
  - `VerificationState.Verified` == "Passed"
  - `VerificationState.Failed` == "Failed"
  - `VerificationState.Unverified` == "Failed"
  - `VerificationState.Refused` == "NotExecuted"

### `pure JUnitOutcome(state: VerificationState): String`

JUnit testcase outcome. Same policy as TRX in JUnit's vocabulary:
pass carries no child element, failure covers Failed and Unverified,
skipped covers Refused.

**Evidence:** 4 outcomes · 4 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 4

**Mutation:** no variants

**Verified behaviors:**

- **JUnit outcome per state** _[verified]_
  - `VerificationState.Verified` == "passed"
  - `VerificationState.Failed` == "failure"
  - `VerificationState.Unverified` == "failure"
  - `VerificationState.Refused` == "skipped"

### `pure TestNodeOutcome(state: VerificationState): String`

Microsoft.Testing.Platform test node outcome (ADR-0025). Unverified maps
to Error, not Failed. The difference from TrxOutcome is deliberate: an
Unverified row is a defect or a timeout, not a broken assertion, and TRX
collapses the two only because it has no better state. MTP has one, so
the platform shows the distinction the four-state model already makes.
Error still fails the run.

**Evidence:** 4 outcomes · 4 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 4

**Mutation:** no variants

**Verified behaviors:**

- **Test node outcome per state** _[verified]_
  - `VerificationState.Verified` == "Passed"
  - `VerificationState.Failed` == "Failed"
  - `VerificationState.Unverified` == "Error"
  - `VerificationState.Refused` == "Skipped"

### `pure CountsAsFailure(state: VerificationState): Boolean`

Whether a state counts as a failure in export counters and summary
outcomes (TRX failed counter, JUnit failures attribute).

**Evidence:** 3 outcomes · 3 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 3

**Mutation:** no variants

**Verified behaviors:**

- **Failure counting per state** _[verified]_
  - `VerificationState.Verified` == false
  - `VerificationState.Failed` == true
  - `VerificationState.Unverified` == true
  - `VerificationState.Refused` == false

### `pure CountsAsSkipped(state: VerificationState): Boolean`

Whether a state counts as skipped in export counters (TRX notExecuted,
JUnit skipped).

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** no variants

**Verified behaviors:**

- **Skip counting per state** _[verified]_
  - `VerificationState.Verified` == false
  - `VerificationState.Failed` == false
  - `VerificationState.Unverified` == false
  - `VerificationState.Refused` == true

### `pure DocBadge(state: VerificationState): ClaimBadge`

The badge of a verify block's outcome in the docs (#407).

**Evidence:** 4 outcomes · 4 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 4

**Mutation:** 4 variants · 4 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Doc badge per state** _[verified]_
  - `VerificationState.Verified` == ClaimBadge.Verified
  - `VerificationState.Failed` == ClaimBadge.Failed
  - `VerificationState.Unverified` == ClaimBadge.Unverified
  - `VerificationState.Refused` == ClaimBadge.Refused

### `pure ForallDocBadge(state: VerificationState, sampled: Boolean): ClaimBadge`

The badge of a forall claim's outcome in the docs. A Verified claim is
Proven when Z3 proved it and Sampled when Z3 refused and the sampler
held; the doc model carries the case count beside Sampled.

**Evidence:** 3 outcomes · 3 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 3

**Mutation:** 2 variants · 2 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Forall badge per state** _[verified]_
  - `(VerificationState.Verified, false)` == ClaimBadge.Proven
  - `(VerificationState.Verified, true)` == ClaimBadge.Sampled
  - `(VerificationState.Failed, false)` == ClaimBadge.Failed
  - `(VerificationState.Failed, true)` == ClaimBadge.Failed
  - `(VerificationState.Unverified, false)` == ClaimBadge.Unverified
  - `(VerificationState.Unverified, true)` == ClaimBadge.Unverified
  - `(VerificationState.Refused, false)` == ClaimBadge.Refused
  - `(VerificationState.Refused, true)` == ClaimBadge.Refused

### `pure SeverityRank(state: VerificationState): Integer`

Badge precedence when folding several assertion outcomes into one
block-level status: failed > unverified > refused > verified.

**Evidence:** 4 outcomes · 4 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 4

**Mutation:** no variants

**Verified behaviors:**

- **Precedence ranks** _[verified]_
  - `VerificationState.Failed` == 3
  - `VerificationState.Unverified` == 2
  - `VerificationState.Refused` == 1
  - `VerificationState.Verified` == 0

### `pure WorstOf(a: VerificationState, b: VerificationState): VerificationState`

Fold two outcomes into the one that dominates the block badge.

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 2 variants · 0 by rows · 0 by defect · 0 by analysis · 0 by proof · 2 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Worst outcome wins** _[verified]_
  - `(a: VerificationState.Verified, b: VerificationState.Failed)` == VerificationState.Failed
  - `(a: VerificationState.Unverified, b: VerificationState.Refused)` == VerificationState.Unverified
  - `(a: VerificationState.Refused, b: VerificationState.Verified)` == VerificationState.Refused
  - `(a: VerificationState.Verified, b: VerificationState.Verified)` == VerificationState.Verified

### `pure ProofOutcomeState(outcome: ProofEngineOutcome): VerificationState`

Map a proof-discharge engine outcome onto the four-state model.
ExternTainted is exactly Unverified's documented meaning (ADR-0002):
the claim is not discharged and never will be by this route.

**Evidence:** 5 outcomes · 5 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 5

**Mutation:** 5 variants · 5 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Engine outcome classification** _[verified]_
  - `ProofEngineOutcome.Verified` == VerificationState.Verified
  - `ProofEngineOutcome.Failed` == VerificationState.Failed
  - `ProofEngineOutcome.Refused` == VerificationState.Refused
  - `ProofEngineOutcome.Unverified` == VerificationState.Unverified
  - `ProofEngineOutcome.ExternTainted` == VerificationState.Unverified

### `pure SampledForallState(sampled: VerificationState): VerificationState`

The state of a forall claim Z3 refused, from the sampler's state (#922).
The sampler can only add evidence: a held sample makes the claim
Verified (its badge reads sampled, not proven), and a counterexample
makes it Failed. A sampler that refuses or cannot finish leaves Z3's
refusal standing, so the claim stays Refused and still warns.

**Evidence:** 4 outcomes · 4 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 4

**Mutation:** 4 variants · 4 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Sampler outcome after a Z3 refusal** _[verified]_
  - `VerificationState.Verified` == VerificationState.Verified
  - `VerificationState.Failed` == VerificationState.Failed
  - `VerificationState.Refused` == VerificationState.Refused
  - `VerificationState.Unverified` == VerificationState.Refused

### `pure StateAfterResourceLoss(state: VerificationState, resourceLoss: Boolean): VerificationState`

Resource loss leaves no completed verification outcome.

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Reported state** _[verified]_
  - `(VerificationState.Verified, false)` == VerificationState.Verified
  - `(VerificationState.Failed, false)` == VerificationState.Failed
  - `(VerificationState.Refused, false)` == VerificationState.Refused
  - `(VerificationState.Unverified, false)` == VerificationState.Unverified
  - `(VerificationState.Verified, true)` == VerificationState.Unverified
  - `(VerificationState.Failed, true)` == VerificationState.Unverified
  - `(VerificationState.Refused, true)` == VerificationState.Unverified
  - `(VerificationState.Unverified, true)` == VerificationState.Unverified

### `pure IsCacheable(state: VerificationState): Boolean`

Whether a claim outcome may enter the proof cache. Unverified is
excluded: it can be transient (a Z3 timeout under load), and freezing
it under the logic-hash key would stop an idle machine ever retrying
until the logic changes (#392).

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** no variants

**Verified behaviors:**

- **Cache eligibility per state** _[verified]_
  - `VerificationState.Verified` == true
  - `VerificationState.Failed` == true
  - `VerificationState.Refused` == true
  - `VerificationState.Unverified` == false

### `pure DiagnosticFor(kind: ClaimKind, state: VerificationState, externTaint: Boolean, transient: Boolean, defectReachable: Boolean, assumptionEvidence: Boolean, sampled: Boolean, crossCheck: CrossCheckFinding): DiagnosticChoice`

Which diagnostic a claim outcome surfaces (TRULIC3006/3007/3008/3010/3013/3015/3016/3018/3024/3025).
`sampled` marks a forall claim Z3 refused, which the sampler then ran. A
refusal still warns when the sampler held: TRULIC3006, or TRULIC3016 when
Z3 refused because defect-freedom could not be established (ADR-0009). A
claim both tiers refused is TRULIC3008. A Verified claim Z3 proved with
assumption evidence emits an informational diagnostic. Other Verified
outcomes and module-VC rows surface nothing here; Failed forall claims
render through the result-failure path. `transient` splits an Unverified
caused by a Z3 resource/time abort (retriable — reported at warning as
TRULIC3015) from a genuinely undischarged claim (error, TRULIC3007).
Extern taint dominates both. `crossCheck` is what the run's check of Z3's
answer found (#1049). A dispute is the toolchain alarm TRULIC3024, which
dominates every other choice. An empty domain on a proven claim is
TRULIC3025, which dominates the assumption-evidence note: the claim holds
vacuously.

**Evidence:** 15 outcomes · 15 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 15

**Mutation:** 16 variants · 16 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Diagnostic selection** _[verified]_
  - `(ClaimKind.Forall, VerificationState.Verified, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.NoDiagnostic
  - `(ClaimKind.Forall, VerificationState.Unverified, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.Disputed)` == DiagnosticChoice.Emit { Code: "TRULIC3024", Severity: DiagnosticSeverity.Error }
  - `(ClaimKind.Forall, VerificationState.Failed, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.Disputed)` == DiagnosticChoice.Emit { Code: "TRULIC3024", Severity: DiagnosticSeverity.Error }
  - `(ClaimKind.Forall, VerificationState.Verified, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: true, sampled: false, crossCheck: CrossCheckFinding.EmptyDomain)` == DiagnosticChoice.Emit { Code: "TRULIC3025", Severity: DiagnosticSeverity.Error }
  - `(ClaimKind.Forall, VerificationState.Verified, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: true, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3018", Severity: DiagnosticSeverity.Info }
  - `(ClaimKind.Forall, VerificationState.Verified, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: true, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3006", Severity: DiagnosticSeverity.Warning }
  - `(ClaimKind.Forall, VerificationState.Verified, externTaint: false, transient: false, defectReachable: true, assumptionEvidence: false, sampled: true, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3016", Severity: DiagnosticSeverity.Warning }
  - `(ClaimKind.ModuleVc, VerificationState.Failed, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.NoDiagnostic
  - `(ClaimKind.Forall, VerificationState.Refused, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3006", Severity: DiagnosticSeverity.Warning }
  - `(ClaimKind.Forall, VerificationState.Refused, externTaint: false, transient: false, defectReachable: true, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3016", Severity: DiagnosticSeverity.Warning }
  - `(ClaimKind.Forall, VerificationState.Refused, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: true, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3008", Severity: DiagnosticSeverity.Warning }
  - `(ClaimKind.Forall, VerificationState.Unverified, externTaint: true, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3013", Severity: DiagnosticSeverity.Error }
  - `(ClaimKind.Forall, VerificationState.Unverified, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3007", Severity: DiagnosticSeverity.Error }
  - `(ClaimKind.Forall, VerificationState.Unverified, externTaint: false, transient: true, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3015", Severity: DiagnosticSeverity.Warning }
  - `(ClaimKind.Forall, VerificationState.Failed, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.NoDiagnostic
  - `(ClaimKind.Forall, VerificationState.Failed, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: true, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.NoDiagnostic
  - `(ClaimKind.Verify, VerificationState.Failed, externTaint: false, transient: false, defectReachable: false, assumptionEvidence: false, sampled: false, crossCheck: CrossCheckFinding.NoFinding)` == DiagnosticChoice.Emit { Code: "TRULIC3010", Severity: DiagnosticSeverity.Error }

### `pure RejectionVerdict(hasWitness: Boolean, hasSite: Boolean, prod: Producibility): RejectionDischarge`

Classify a rejection-completeness variant. A passing verify row that
executes the kind is a concrete witness (no solver). Otherwise: a missing
construction site is dead by the always-sound syntactic pre-pass; a present
site is discharged symbolically — SAT is live, UNSAT is a dead contract
member, unknown is refused with the reason recorded.

**Evidence:** 5 outcomes · 5 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 5

**Mutation:** 6 variants · 6 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Rejection discharge tiers** _[verified]_
  - `(hasWitness: true, hasSite: true, prod: Producibility.Producible)` == RejectionDischarge.Witnessed
  - `(hasWitness: true, hasSite: false, prod: Producibility.Dead)` == RejectionDischarge.Witnessed
  - `(hasWitness: false, hasSite: false, prod: Producibility.Dead)` == RejectionDischarge.DeadNoSite
  - `(hasWitness: false, hasSite: true, prod: Producibility.Producible)` == RejectionDischarge.SymbolicLive
  - `(hasWitness: false, hasSite: true, prod: Producibility.Dead)` == RejectionDischarge.DeadUnsat
  - `(hasWitness: false, hasSite: true, prod: Producibility.Unknown)` == RejectionDischarge.RefusedUnknown

### `pure RejectionState(discharge: RejectionDischarge): VerificationState`

The four-state verification outcome for a rejection discharge form.

**Evidence:** 5 outcomes · 5 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 5

**Mutation:** 5 variants · 5 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Rejection discharge state** _[verified]_
  - `RejectionDischarge.Witnessed` == VerificationState.Verified
  - `RejectionDischarge.SymbolicLive` == VerificationState.Verified
  - `RejectionDischarge.DeadNoSite` == VerificationState.Failed
  - `RejectionDischarge.DeadUnsat` == VerificationState.Failed
  - `RejectionDischarge.RefusedUnknown` == VerificationState.Refused

### `pure FailingCount(failed: Integer, unverified: Integer, refused: Integer, sampled: Integer, failOnFailed: Boolean, failOnUnverified: Boolean, failOnRefused: Boolean, failOnSampled: Boolean): Integer`

How many result rows flip the build, given the states `verify.failOn`
treats as failing. Refused defaults to warning-level and only counts
when explicitly opted in. A sampled claim holds on every case drawn,
so it counts only when `"sampled"` is opted in too.

**Evidence:** 8 outcomes · 8 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 5

**Mutation:** 9 variants · 9 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Fail-on selection** _[verified]_
  - `(failed: 2, unverified: 1, refused: 3, sampled: 4, failOnFailed: true, failOnUnverified: true, failOnRefused: false, failOnSampled: false)` == 3
  - `(failed: 2, unverified: 1, refused: 3, sampled: 4, failOnFailed: true, failOnUnverified: true, failOnRefused: true, failOnSampled: false)` == 6
  - `(failed: 2, unverified: 1, refused: 3, sampled: 4, failOnFailed: true, failOnUnverified: true, failOnRefused: true, failOnSampled: true)` == 10
  - `(failed: 2, unverified: 1, refused: 3, sampled: 4, failOnFailed: false, failOnUnverified: false, failOnRefused: false, failOnSampled: false)` == 0
  - `(failed: 0, unverified: 0, refused: 5, sampled: 0, failOnFailed: true, failOnUnverified: true, failOnRefused: false, failOnSampled: false)` == 0
  - `(failed: 0, unverified: 0, refused: 0, sampled: 2, failOnFailed: false, failOnUnverified: false, failOnRefused: false, failOnSampled: true)` == 2
  - `(failed: 2, unverified: 1, refused: 0, sampled: 0, failOnFailed: true, failOnUnverified: false, failOnRefused: false, failOnSampled: false)` == 2
  - `(failed: 2, unverified: 1, refused: 0, sampled: 0, failOnFailed: false, failOnUnverified: true, failOnRefused: false, failOnSampled: false)` == 1

### `pure VerifyExitCode(failed: Integer, unverified: Integer, refused: Integer, sampled: Integer, failOnFailed: Boolean, failOnUnverified: Boolean, failOnRefused: Boolean, failOnSampled: Boolean): Integer`

The `trulic compile` process exit code: non-zero iff any state counted
by the `verify.failOn` policy occurred.

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 13 variants · 13 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Exit code decision** _[verified]_
  - `(failed: 0, unverified: 0, refused: 0, sampled: 0, failOnFailed: true, failOnUnverified: true, failOnRefused: false, failOnSampled: false)` == 0
  - `(failed: 1, unverified: 0, refused: 0, sampled: 0, failOnFailed: true, failOnUnverified: true, failOnRefused: false, failOnSampled: false)` == 1
  - `(failed: 0, unverified: 0, refused: 4, sampled: 0, failOnFailed: true, failOnUnverified: true, failOnRefused: false, failOnSampled: false)` == 0
  - `(failed: 0, unverified: 0, refused: 4, sampled: 0, failOnFailed: true, failOnUnverified: true, failOnRefused: true, failOnSampled: false)` == 1
  - `(failed: 0, unverified: 0, refused: 0, sampled: 3, failOnFailed: true, failOnUnverified: true, failOnRefused: false, failOnSampled: false)` == 0
  - `(failed: 0, unverified: 0, refused: 0, sampled: 3, failOnFailed: true, failOnUnverified: true, failOnRefused: false, failOnSampled: true)` == 1
  - `(failed: 0, unverified: 1, refused: 0, sampled: 0, failOnFailed: true, failOnUnverified: false, failOnRefused: false, failOnSampled: false)` == 0
  - `(failed: 0, unverified: 1, refused: 0, sampled: 0, failOnFailed: false, failOnUnverified: true, failOnRefused: false, failOnSampled: false)` == 1

## Module evidence

**Evidence:** 84 outcomes · 84 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 81

**Mutation:** 69 variants · 67 by rows · 0 by defect · 0 by analysis · 0 by proof · 2 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 84 outcomes · 84 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 81; mutation: 69 variants · 67 by rows · 0 by defect · 0 by analysis · 0 by proof · 2 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

