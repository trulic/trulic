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

**Evidence in this build** · source `2275c00c7502`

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

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/50617263656c466565/questions/0DF0DC190BF2D25097AE17D7400AFF98E47C1E287E10F7D03D98AA22CF28CF38"></a>**Should ParcelFee return a value when weightKg is -1?**
  `ParcelFee(-1)` returned `5`. Based on ["Bulk and standard rates", row 1](Examples.MutationStrengthened.md#/functions/ParcelFee/verify/1/row/1).
- <a id="/declarations/function/50617263656c466565/questions/6FD594EC3C44F49A77E8DAEBE3E209369BDF97C02F625E72E3C305E56153246A"></a>**What should ParcelFee do when weightKg is 0?**
  `ParcelFee(0)` returned `5`. Based on ["Bulk and standard rates", row 1](Examples.MutationStrengthened.md#/functions/ParcelFee/verify/1/row/1).
- <a id="/declarations/function/50617263656c466565/questions/0257B5BBDC2570F0FCB696D13707F3D87DC78B193CDD95AF62F04AB585A0EB72"></a>**What should ParcelFee do when weightKg is 1?**
  `ParcelFee(1)` returned `5`. Based on ["Bulk and standard rates", row 1](Examples.MutationStrengthened.md#/functions/ParcelFee/verify/1/row/1).
- <a id="/declarations/function/50617263656c466565/questions/A558769CAE3E8DE0B2503FE34D5EF5E7EE7F87C54FCD9F56471B677D34603C83"></a>**What should ParcelFee do when weightKg is 21?**
  `ParcelFee(21)` returned `12`. Based on ["Bulk and standard rates", row 1](Examples.MutationStrengthened.md#/functions/ParcelFee/verify/1/row/1).
- <a id="/declarations/function/50617263656c466565/questions/E4FEE81CB0A218FB611BD2F83FA9A93624AC06CCAB853ED2C629009B8C46D8A3"></a>**What should ParcelFee do when weightKg is 19?**
  `ParcelFee(19)` returned `5`. Based on ["Bulk and standard rates", row 1](Examples.MutationStrengthened.md#/functions/ParcelFee/verify/1/row/1).

**Discovered limits**

Trulic found these limits in the current code. The author does not require them.

- Every result is at most 12.
- Every result is at least 5.

_Proven for every input that the rule accepts, and checked by running 200 inputs. This does not show that any input reaches 12 or 5._

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** 1 change · 1 caught by examples

- `> -> >=` (occurrence 1) caught by `Examples.MutationStrengthened.ParcelFee` ["Bulk and standard rates", row 2](Examples.MutationStrengthened.md#/functions/ParcelFee/verify/1/row/2)

## Verification work

- `Examples.MutationStrengthened.ParcelFee` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 3, Boundary 15, Draw 1. Independent draws 1. Generator 5, seed withheld.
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

