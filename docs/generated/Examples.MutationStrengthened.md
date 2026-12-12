# Module: Examples.MutationStrengthened

_Project: `examples`_

## Rationale

> The strengthened half of the mutation-analysis worked pair
> (ADR-0019): the boundary row `(20) == 5` distinguishes the
> relational variant `>` -> `>=` that
> Examples.MutationUnderConstrained cannot separate — under the
> variant a 20 kg parcel takes the bulk rate, so the row fails and
> the oracle has done its job.

**Claims:** verified

## Functions

<a id="/declarations/function/50617263656c466565"></a>

### `pure ParcelFee`(weightKg: `Integer`): `Integer`

Flat shipping fee: parcels over 20 kg pay the bulk rate.

**Rule:** `if (weightKg > 20) { 12 } else { 5 }`

**Verified behaviors:**

- **Bulk and standard rates** _[verified]_ — listed examples checked
  - `30` == 12
  - `20` == 5
  - `10` == 5

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 1 variants · 1 by rows

## Module evidence

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 1 variants · 1 by rows

## Trust

No trust entries.

