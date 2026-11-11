# Module: Examples.MutationStrengthened

_Numeric model: `exact-rational-v1` (language reference §4.8)._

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

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **Bulk and standard rates** _[verified]_
  - `30` == 12
  - `20` == 5
  - `10` == 5

## Module evidence

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2; mutation: 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

