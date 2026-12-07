---
status: accepted
date: 2026-07-15
amended: 2026-10-27
---

> **Amendment 2026-10-27 (#751).** A `rejects` clause can name several channels
> (`rejects MathError | WireId.OutOfRange`). Rejection completeness runs for
> each channel that names a whole declared error, and a passing row that names
> a member of any channel is a witness for it. A member one channel names alone
> follows the [contract evidence rule](../language-reference.md#661-contract-verification-obligations).
> See [ADR-0041](0041-a-landing-is-a-call-that-can-reject.md).

# Rejection-completeness discharges witness-first, then symbolically, never syntactically

The rejection-completeness VC marked a rejection variant `Verified` when its
construction syntax appeared anywhere in the body — even behind an unsatisfiable
guard (#459). The verdict claimed existential producibility while checking only
syntactic presence.

## Decision

An alias check at the host entry can be the sole producer of a declared kind.
The alias owes the verification row for that check. Function claims take valid
Trulic inputs, so they omit that kind unless the function also produces it in
Trulic. See [§6.6.1](../language-reference.md#661-contract-verification-obligations).

Rejection-completeness is discharged in tiers, and a syntactic match is never a
`Verified`:

1. **Witness-first.** A passed verify row that executes the rejection kind is a
   concrete existence proof; the VC is `Verified` with reason `witness`, no
   solver involved. The contract-rejection obligations already require such
   rows, so this is the common case and costs nothing.
2. **Symbolic fallback.** For kinds without a passing witness row, the path
   condition to the reject site is SAT-checked (assuming preconditions per
   #499 and alias constraints per #458). SAT → `Verified (symbolic)`.
3. **UNSAT → `Failed`.** An unproducible rejection kind is a dead contract
   member — the design philosophy's "No Dead Contract Members" guarantee,
   previously documented but unenforced, is enforced here.
4. **Unknown → `Refused`** with the reason recorded.

The syntactic scan survives only as the fast pre-pass for the `Failed`
direction (no construction site at all). A rejected error value contributes
every member its bound type can hold, including through an alias. The type
does not prove that each member is producible. Without an executed witness,
these sites retain unknown evidence until the encoder can track the member.
An explicit SAT site still proves producibility; unknown value evidence
does not mask that proof. Without such a proof or witness, the result is `Refused`.
`RejectionValueCompletenessTests` checks this boundary.

## Consequences

- Module-VC discharge now depends on verify-row outcomes: the incremental
  driver orders row execution before this VC and re-derives it when row
  outcomes change. A broken witness row degrades the VC (to symbolic, possibly
  `Refused`) — correct signal, but VC states track row health, not only logic
  changes.
- The `VerificationResult` schema (#293) carries the discharge reason
  (`witness` / `symbolic`) so consumers can tell the tiers apart.
- CONTEXT.md defines **Witness**.
