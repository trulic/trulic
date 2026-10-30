---
status: accepted
date: 2026-07-15
amended: 2026-10-27
---

> **Amendment 2026-10-27 (#751).** A failed alias check is not a defect. At a
> landing it is the alias's rejection: the function rejects with it when its
> `rejects` clause carries it, and the landing throws elsewhere. The closed
> defect list does not change. The Z3 tier encodes a `reject` statement and a
> landing that rejects as a rejection of the function. An input the function
> rejects leaves a value claim's domain, as an input an inlined callee's `check`
> rejects does (language reference §6.9.2): the claim is answered on the inputs
> the function returns on, and fails only on one of those. See [ADR-0041](0041-a-landing-is-a-call-that-can-reject.md).
>
> **Amendment 2026-10-27 (#751, landing gate).** The closed defect list does
> not change. The Z3 tier no longer refuses an inexact `Decimal` `+`, `-` or
> `*` before the solver runs: it reads the result as the host's rounding of
> the exact value, and refuses a claim whose counterexample depends on the
> rounded value. See [ADR-0042](0042-an-unproven-landing-does-not-build.md).

# Defects throw; `Verified` means defect-free

> **Amendment 2026-10-21 (#922).** The `proof` and `conjecture` keywords are
> removed. A universal claim has one spelling, `verify "label" forall (…) [where
> …] { … }`, allowed only on a function's `verify` block. Z3 answers it first.
> Only when Z3 refuses does the sampler answer it, and the refusal still warns
> (`TRULIC3006`). The claim carries one of four badges: `proven`, `sampled(N)`,
> `failed` or `refused`. Below, read "`proof`" as the Z3 tier of a `verify …
> forall` claim and "`conjecture`" as the sampler tier that answers after a Z3
> refusal. The defect-freedom rule binds both tiers of one claim. A Z3 refusal
> for an undischarged side-condition (`TRULIC3016`) sends the claim to the
> sampler, so a reachable defect becomes a `failed` counter-example and a claim
> that holds on every sample is `sampled(N)`, never `proven`. Where Z3 proves a
> claim, the sampler is not asked; the scale-limit cases below compare the two
> tiers' own answers.

Trulic had two contradictory recorded lines: ADR-0008 makes arithmetic overflow
"a loud runtime defect" that throws, while the division-by-zero direction (#355)
and spec §5.5's indexing language implied no exception may escape a generated
pure function — division and indexing would become domain rejections. This ADR
resolves the contradiction with one rule and one rider.

## Decision

**Defects are a closed, named category that throws.** A *defect* is a
programmer error surfaced by a partial operation: **arithmetic overflow,
division by zero, out-of-bounds indexing**. Defects throw at runtime, are never
domain outcomes, never appear in a `rejects` contract, and carry no
error-union representation (`DivisionError` is removed from the built-in
surface). The list is closed: no operation becomes a defect without a
superseding ADR.

**The verification tiers do not ignore defects.** A `Verified` quantified claim
(`proof`, and the module-VC envelopes) asserts the claim holds **and no defect
is reachable** over the quantified domain:

- The proof tier discharges *defect-freedom side-conditions* (overflow bounds,
  divisor ≠ 0, index within bounds) over ℤ, assuming the function's `check`
  preconditions (#499) and refined-alias constraints (#458). Where a
  side-condition cannot be discharged, the claim is **Refused** with a hint to
  bound the input (`where` clause or precondition) — never silently passed
  ("Refuse Rather Than Pretend").
- The conjecture sampler samples the **full runtime width** (removing the
  half-max clamps engineered so no sample could overflow), and a sampled input
  that triggers a defect renders the conjecture **Failed** with the defect
  named as the counter-example.

## Why not the alternatives

- **Everything rejects** (division, indexing, overflow as `Result`): requires
  per-expression numeric effect inference the analyzer does not have, makes
  every arithmetic expression reject-capable (exploding rejection-kind
  obligations), and outlaws arithmetic in total contexts such as projection
  handlers (#370).
- **Split by kind** (overflow throws, division rejects): the line is
  unprincipled — `x / 0` is not more "domain" than an overflowing `x * x` —
  and it still needs the effect-inference machinery for the rejecting half.

## Consequences

- #355 (division rejects with `DivisionError`) is **cancelled**, not deferred.
  Docs are corrected instead: the division matrix, §5.5's indexing language,
  and the philosophy all state the same rule.
- Authors of unbounded arithmetic claims must bound them to get `Verified`;
  the Refusal/Failed hints point at the missing bound. This is the trap made
  visible, not new friction.
- ADR-0008's runtime half stands unchanged; its verification half is extended
  by this ADR (`Verified` = total correctness + defect-freedom, not partial
  correctness over ℤ).
- CONTEXT.md defines **Defect**; "defect" and "rejection" are disjoint terms.

## Note (2026-09): both numeric classes, and a total sampler seam

This ADR was written with the integer width in view, and the two tiers read it
for `Integer` alone. Neither half of that was a decision, and #910's `Decimal`
contract settles what the missing half says. This note records the reading; the
decision above is unchanged.

- **The proof tier states a range for a `Real` term too.** `Decimal` and a
  declared alias whose base resolves to `Decimal` encode as Z3 `Real`, which is unbounded, while the runtime holds
  `±c × 10⁻ˢ` with `c < 2⁹⁶` and throws outside it (language reference §3.1.4).
  So every `Real` `+`, `-` and `*` result carries the same defect-freedom
  obligation an integer one carries, checked against that VALUE bound; a
  quantified `Decimal` input and a `Decimal` field projection are assumed inside
  it, the way ADR-0029 assumes a timeline input inside its host domain.
- **The bound is on the value, and the precision half stays open.** The `Real`
  sort carries no scale, so the PROOF tier does not model the 28-digit
  granularity where a `Decimal` rounds rather than throwing; the refusal
  predicate (§4.8.8) keeps `/` and `rounded` away from the solver and does not
  reach a `*` by a literal that adds scale. The sampler evaluates in the host
  decimal and draws the scale extreme, so it DOES reach it: on `a * 0.5` the
  proof reports Verified and the conjecture reports Failed at `10⁻²⁸`. §3.1.4
  states the limit and #910 owns closing it; `Verified` therefore promises
  freedom from the defects this ADR names and not exactness at the scale limit.
- **The sampler draws the full range of every numeric type, not only the
  integers.** "The conjecture sampler samples the full runtime width" was
  implemented for `Integer` and left clamped for `Decimal`, whose widest draw
  was a magnitude of 1024 against a range near `7.9 × 10²⁸`. A clamped generator
  makes the defect unwitnessable, which is the reason this ADR removed the
  integer clamps, so the `Decimal` generator now draws its extremes, a magnitude
  whose square leaves the range, and the scale extreme.
- **The sampler seam is total.** "A sampled input that triggers a defect renders
  the conjecture Failed" was implemented as a list of three exception types, and
  a `Decimal` overflow was not one of them, so it ended the whole run instead of
  failing one row (#979). The rule reads as a classification of every exception
  a sample raises while evaluating the CLAIM: one in the closed defect set is a
  counter-example, and every other one is a limit of the sampler, reported as
  `Unverified` carrying the raised type and message. A fault raised before any
  sample is drawn is `Unverified` whatever its type, because nothing of the
  program ran.
- **A claim's DOMAIN is not a defect site.** The `where` clause, a binding's
  refined-alias `check` clauses, and the `check` clauses on the type of a FIELD
  the claim projects say which inputs the claim is about, so the domain excludes
  every input the antecedent itself cannot be evaluated on. The third position
  is proof-tier only: a conjecture cannot bind a shape, so a sample never
  reaches a field projection and there is no twin to disagree with. The
  sampler leaves such a sample out and reports how many; the proof tier assumes
  each antecedent term stayed inside its type's range instead of proving it did.
  One rule, read by an executing tier and by a solving one.

  Those three positions are the whole of it. A function's own `check … rejects`
  clause is NOT one: its arithmetic is PROVED, because a precondition is
  evaluated on every call rather than stating which inputs a claim covers, and a
  check whose condition overflows throws before it can reject anything. Each
  check's obligations are discharged under the EARLIER checks only, so an
  unsatisfiable check cannot vacuously excuse the overflow the runtime throws
  on; `SmtEncoder.DefectRegion` carries that rule. The consequence is worth
  naming: the same predicate is assumed when it is spelled as a refined alias's
  `check` and proved when it is spelled as the function's own `check`.

  It is a rule about what a claim MEANS rather than about what the emitter
  lowers. A `where` clause reaches no generated code and an alias `check` does,
  and the domain is the same either way — so the emission asymmetry is not the
  reason, and cannot be used as one. Two limits ride with it, both stated in
  language reference §6.9.3 and pinned: a `where` clause with no satisfying
  input leaves the proof vacuously `Verified` where the sampler answers
  `Refused`, and an alias whose `check` overflows at some value declares a value
  no input can carry, which a `verify` row naming one meets at the alias
  boundary. The slot seam still declines inside an antecedent — it reports what
  the encoder cannot READ, which the position does not change.
- **The defect set has one home.** `Trulic.Verification.RuntimeDefects` maps a
  host exception to a kind and a kind to the name a verdict prints, in the
  execution core rather than in the solver tier, because the set is a property
  of the language. The conjecture sampler and the proof tier both take the name
  a verdict prints from it. A `verify` ROW does not: the emitted delegate
  catches first and reports `unverified` carrying the host message, so a defect
  a row reaches is named differently from one a conjecture reaches.

  That divergence, and the `Unverified` cause above — which this ADR did not
  name and ADR-0002's verdict table does not list — belong to #941, which owns
  one answer across the three surfaces.
