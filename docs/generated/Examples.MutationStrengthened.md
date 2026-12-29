# Module: Examples.MutationStrengthened

[Source file](../../examples/MutationStrengthened.trulic)

_Project: `examples`_

## Rationale

> A parcel costs $5 up to and including 20 kg.
> Only parcels over 20 kg cost $12.
> The examples at 10 and 30 kg check both rates.
> Both still pass if the bulk rate starts at 20 kg.
> The example at exactly 20 kg confirms that the
> standard rate still applies at the limit.

## Scenarios

- Bulk and standard rates · `ParcelFee` · verified

**Evidence in this build** · source `4a67082dbcd0`

- **Build:** passed
- **Examples:** 3 passed ([ParcelFee](Examples.MutationStrengthened.md#/declarations/function/50617263656c466565) 3)
- **Claims about all inputs:** none
- **Outcomes:** 2 of 2 with passing evidence (2 by examples: [ParcelFee](Examples.MutationStrengthened.md#/declarations/function/50617263656c466565) 2)
- **Would we notice a change?** [1 change](Examples.MutationStrengthened.md#/evidence) · 1 detected
- **Assumptions and limits:** none listed in the trust report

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

**Mutation:** 1 change · 1 caught by examples

- `> -> >=` (occurrence 1) caught by `Examples.MutationStrengthened.ParcelFee` ["Bulk and standard rates", row 2](Examples.MutationStrengthened.md#/functions/ParcelFee/verify/1/row/2)

## Verification work

- `Examples.MutationStrengthened.ParcelFee` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 3, Boundary 15, Draw 1. Independent draws 1. Generator 4, seed 42.
- Exploration · questions 1, failures 0, unresolved 1.
- Inputs from the budget 17. Evaluator calls 17, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 1 change · 1 caught by examples

## Trust

No trust entries.

