# Module: Examples.MutationStrengthened

## Rationale

> The strengthened half of the mutation-analysis worked pair
> (ADR-0019): the boundary row `(20) == 5` distinguishes the
> relational variant `>` -> `>=` that
> Examples.MutationUnderConstrained cannot separate — under the
> variant a 20 kg parcel takes the bulk rate, so the row fails and
> the oracle has done its job.

## Functions

### `pure ParcelFee(weightKg: Integer): Integer`

Flat shipping fee: parcels over 20 kg pay the bulk rate.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **Bulk and standard rates** _[verified]_
  - `30` == 12
  - `20` == 5
  - `10` == 5

## Trust

No trust entries.

