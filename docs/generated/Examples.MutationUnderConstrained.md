# Module: Examples.MutationUnderConstrained

## Rationale

> The under-constrained half of the mutation-analysis worked pair
> (ADR-0019). Both verify rows pass — the corpus stays green — but
> neither pins the boundary at exactly 20 kg, so mutation analysis
> reports the relational variant `>` -> `>=` as indistinguishable:
> every oracle row computes the same fee under either operator.
> Examples.MutationStrengthened is the same declaration with the
> boundary pinned and that variant distinguished.

## Functions

### `pure ParcelFee(weightKg: Integer): Integer`

Flat shipping fee: parcels over 20 kg pay the bulk rate.

**Verified behaviors:**

- **Bulk and standard rates** _[verified]_
  - `30` == 12
  - `10` == 5

