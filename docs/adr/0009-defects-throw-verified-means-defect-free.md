---
status: accepted
date: 2026-07-15
---

# Defects throw; `Verified` means defect-free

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

- **The proof tier states a range for a `Real` term too.** `Decimal` and `Money`
  encode as Z3 `Real`, which is unbounded, while the runtime holds
  `±c × 10⁻ˢ` with `c < 2⁹⁶` and throws outside it (language reference §3.1.4).
  So every `Real` `+`, `-` and `*` result carries the same defect-freedom
  obligation an integer one carries, checked against that VALUE bound; a
  quantified `Decimal` input and a `Decimal` field projection are assumed inside
  it, the way ADR-0029 assumes a timeline input inside its host domain. The
  bound is on the value and not on the precision — the `Real` sort carries no
  scale — and the refusal predicate (§4.8.8) is what keeps a rounding-bearing
  operation away from the solver. Where the tier can state no range for a term,
  it declines the claim rather than checking it against the wrong one.
- **The sampler seam is total.** "A sampled input that triggers a defect renders
  the conjecture Failed" was implemented as a list of three exception types, and
  a `Decimal` overflow was not one of them, so it ended the whole run instead of
  failing one row (#979). The rule reads as a classification of every exception
  a sample raises: one in the closed defect set is a counter-example, and every
  other one is a limit of the sampler, reported as `Unverified` carrying the
  raised message. That second cause is one this ADR did not name and ADR-0002's
  verdict table does not list; #941 owns reconciling that vocabulary.
