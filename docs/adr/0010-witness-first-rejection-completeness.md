---
status: accepted
date: 2026-07-15
---

# Rejection-completeness discharges witness-first, then symbolically, never syntactically

The rejection-completeness VC marked a rejection variant `Verified` when its
construction syntax appeared anywhere in the body — even behind an unsatisfiable
guard (#459). The verdict claimed existential producibility while checking only
syntactic presence.

## Decision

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
direction (no construction site at all), which was always sound.

## Consequences

- Module-VC discharge now depends on verify-row outcomes: the incremental
  driver orders row execution before this VC and re-derives it when row
  outcomes change. A broken witness row degrades the VC (to symbolic, possibly
  `Refused`) — correct signal, but VC states track row health, not only logic
  changes.
- The `VerificationResult` schema (#293) carries the discharge reason
  (`witness` / `symbolic`) so consumers can tell the tiers apart.
- CONTEXT.md defines **Witness**.
