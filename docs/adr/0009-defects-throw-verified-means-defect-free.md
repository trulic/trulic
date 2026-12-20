---
status: accepted
date: 2026-07-15
amended: 2026-12-20
---

# Defects throw; `Verified` means defect-free

## Amendment 2026-12-20 — List lookups

A missing element is an ordinary result of a lookup. [ADR-0078](0078-list-lookups-return-an-option.md)
requires an option for a list lookup. An update outside the list still throws a defect.

## Amendment 2026-12-18 — Reachability and filters

A law about positive amounts could claim a result for a negative amount that the rule always rejects (#1866).
An overflowing filter could hide the only counterexample (#1867).

Each assertion needs an input of its own. Requiring a common input would exclude valid laws about disjoint domains.
A sample can establish reachability only for the assertions it reaches.
An empty domain leaves the claim unverified. Missing evidence cannot establish emptiness.
An abstract solver model may describe values outside the runtime type. Only a representable input counts.
When the run cannot check that input, the report must say so.

The binding types determine admission. The author then uses a Boolean filter to select inputs.
Treating a failed computation as false would let the claim assume its own safety.
Only a returned false excludes an admitted input. A helper rejection leaves the filter without a value.
The verifier withholds a proof on that path. Short-circuit guards still protect operations the program skips.

A confirmed defect or a proved empty assertion must stop the build.
A configurable warning would let the same law pass with no correction.
This decision supersedes the earlier treatment of the written filter as a type restriction.
[§6.9](../language-reference.md#69-universal-claims-verify--forall) defines the diagnostics.

> **Amendment 2026-11-09 (#1261).** A defect Z3 can reach fails the claim when
> the run confirms it. When the defect-freedom check finds a model that violates
> an obligation, the model becomes a counterexample, and the run replays it, as
> it replays every Z3 counterexample since #1341. If the run meets the same
> defect at Z3's input, the claim is `failed` with that input, and the failure
> names the defect (`arithmetic overflow is reachable — counter-example: n =
> …`). If the run holds there, cannot build the input or loses resources, or if
> Z3 cannot decide the obligation, the claim keeps the old route: Z3 refuses
> with `TRULIC3016` and the sampler answers. A sampled failure on that route
> keeps Z3's refusal beside its own counterexample. Before #1341 no run checked
> a Z3 model against the program, so a model of a defect could name an input no
> run builds, and reporting it would have invented a failure. The run check
> makes the witness safe to report. This supersedes the "Refused with a hint"
> bullet below for a defect the run confirms. The mutation equivalence check
> still refuses on a defect both versions share.
>
> **Amendment 2026-10-27 (#751).** A failed alias check is not a defect. At a
> landing it is the alias's rejection: the function rejects with it when its
> `rejects` clause carries it, and the landing throws elsewhere. The closed
> defect list does not change. The Z3 tier encodes a `reject` statement and a
> landing that rejects as a rejection of the function. An input the function
> rejects leaves a value claim's domain, as an input an inlined callee's `check`
> rejects does (language reference §6.9.2): the claim is answered on the inputs
> the function returns on, and fails only on one of those. See [ADR-0041](0041-a-landing-is-a-call-that-can-reject.md).
>
> **Amendment 2026-10-21 (#922).** The `proof` and `conjecture` keywords are
> removed. A universal claim has one spelling, `verify "label" forall (…) [where
> …] { … }`, allowed only on a function's `verify` block. Z3 answers it first.
> Only when Z3 refuses does the sampler answer it, and the refusal still warns
> (`TRULIC3006`). The claim carries `proven`, `sampled(N)`,
> `failed`, `unverified` or `refused`; the language reference §6.9.3 defines
> the states. Below, read "`proof`" as the Z3 tier of a `verify …
> forall` claim and "`conjecture`" as the sampler tier that answers after a Z3
> refusal. The defect-freedom rule binds both tiers of one claim. A Z3 refusal
> for an undischarged side-condition (`TRULIC3016`) sends the claim to the
> sampler, so a reachable defect becomes a `failed` counter-example and a claim
> with samples that satisfy each assertion is `sampled(N)`, never `proven`. Where Z3 proves a
> claim, the sampler is not asked; the scale-limit cases below compare the two
> tiers' own answers.

Trulic had two contradictory recorded lines: ADR-0008 makes arithmetic overflow
"a loud runtime defect" that throws, while the division-by-zero direction (#355)
and spec §5.5's indexing language implied no exception may escape a generated
pure function — division and indexing would become domain rejections. This ADR
resolves the contradiction with one rule and one rider.

## Decision

**Defects are a closed, named category that throws.** A *defect* is a
programmer error surfaced by a partial operation. The current list is **checked
Integer overflow, division by zero, out-of-bounds list updates, and unrepresentable
explicit numeric conversion**, as amended by [ADR-0044](0044-exact-rational-arithmetic.md). Defects throw at runtime, are never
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
  ("Refuse Rather Than Pretend"). A defect whose Z3 model the run confirms
  fails the claim instead (amendment 2026-11-09).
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
- Authors of checked Integer arithmetic claims must establish their bounds to get `Verified`;
  the Refusal/Failed hints point at the missing bound. This is the trap made
  visible, not new friction.
- ADR-0008's runtime half stands unchanged; its verification half is extended
  by this ADR (`Verified` = total correctness + defect-freedom, not partial
  correctness over ℤ).
- CONTEXT.md defines **Defect**; "defect" and "rejection" are disjoint terms.

## Exact numeric arithmetic

[ADR-0044](0044-exact-rational-arithmetic.md) supersedes the Decimal host-rounding
and precision-refusal model. Fractional operations produce Rational. Decimal and
Integer bounds apply to their inputs and explicit exact conversions, not to every
Real term. Integer-only arithmetic still owes checked overflow freedom.

An unrepresentable explicit conversion is a defect. Allocation, cancellation and
solver exhaustion are operational loss, not mathematical overflow or domain rejection.
No aborted run grants successful evidence. The sampler preserves skips and loss;
an exact Rational witness must replay before it becomes a concrete failure.

Function checks owe definedness under earlier checks. A later false check cannot
excuse an earlier defect. Input refinements determine admission. The amendment above governs the filter.
Strict output landings require the alias proof described by ADR-0042.
The runtime defect vocabulary has one owner, RuntimeDefects; evidence consumers
must preserve its distinction from rejection and operational failure.
