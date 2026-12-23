# Module: Examples.MutationStrengthened

[Source file](../../examples/MutationStrengthened.trulic)

_Project: `examples`_

## Rationale

> The strengthened half of the mutation-analysis worked pair
> (ADR-0019): the boundary row `(20) == 5` distinguishes the
> relational variant `>` -> `>=` that
> Examples.MutationUnderConstrained cannot separate — under the
> variant a 20 kg parcel takes the bulk rate, so the row fails and
> the oracle has done its job.

## Scenarios

- Bulk and standard rates · `ParcelFee` · verified

**Evidence in this build** · source `354a68acfc24`

- **Build:** passed
- **Examples:** 3 passed ([ParcelFee](Examples.MutationStrengthened.md#/declarations/function/50617263656c466565) 3)
- **Forall claims:** none
- **Outcomes:** 2 of 2 with passing evidence (2 by examples: [ParcelFee](Examples.MutationStrengthened.md#/declarations/function/50617263656c466565) 2)
- **Mutations:** [1 variant](Examples.MutationStrengthened.md#/evidence) · 1 detected
- **Trust:** none

## Verification work

- `Examples.MutationStrengthened.ParcelFee` arguments · routine check · reached the input budget. Distinct inputs 48 of 48, checked 48, excluded 0, lost 0. Evaluator calls 48. Evaluator only. Sources Example 3, Boundary 25, Draw 27. Independent draws 4. Generator 3, seed 42.
- Exploration · questions 1, failures 0, unresolved 1.
- Inputs from the budget 48. Evaluator calls 48, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

## Functions

<a id="/declarations/function/50617263656c466565"></a>

### `pure ParcelFee`(weightKg: `Integer`): `Integer`

Flat shipping fee: parcels over 20 kg pay the bulk rate.

**Rule:** conditional

| when | result | shown by |
|---|---|---|
| weightKg is greater than 20 (`weightKg > 20`) | `12` | ["Bulk and standard rates", row 1](Examples.MutationStrengthened.md#/functions/ParcelFee/verify/1/row/1) |
| weightKg is at most 20 | `5` | ["Bulk and standard rates", row 2](Examples.MutationStrengthened.md#/functions/ParcelFee/verify/1/row/2), ["Bulk and standard rates", row 3](Examples.MutationStrengthened.md#/functions/ParcelFee/verify/1/row/3) |

**Verified behaviors:**

- **Bulk and standard rates** _[verified]_ — listed examples checked
  - <a id="/functions/ParcelFee/verify/1/row/1"></a>`30` == 12 _[verified]_ — returned `12`
  - <a id="/functions/ParcelFee/verify/1/row/2"></a>`20` == 5 _[verified]_ — returned `5`
  - <a id="/functions/ParcelFee/verify/1/row/3"></a>`10` == 5 _[verified]_ — returned `5`

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 1 variants · 1 by rows

- `> -> >=` (occurrence 1) caught by `Examples.MutationStrengthened.ParcelFee` ["Bulk and standard rates", row 2](Examples.MutationStrengthened.md#/functions/ParcelFee/verify/1/row/2)

<a id="/evidence"></a>

## Module evidence

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 1 variants · 1 by rows

## Trust

No trust entries.

