# Module: Commerce.Shipping

[Source file](../../examples/Shipping.trulic)

_Project: `examples`_

## Rationale

> An order ships for a flat fee and ships free from a threshold on the
> amount due after its discount. A cancelled order does not ship.

## Scenarios

- the fee follows the amount due · `ShippingFee` · verified

**Evidence in this build** · source `3812ced1e10c`

- **Build:** passed
- **Examples:** 4 passed ([ShippingFee](Commerce.Shipping.md#/declarations/function/5368697070696e67466565) 4)
- **Claims about all inputs:** none
- **Outcomes:** 3 of 3 with passing evidence (3 by examples: [ShippingFee](Commerce.Shipping.md#/declarations/function/5368697070696e67466565) 3)
- **Would we notice a change?** [4 changes](Commerce.Shipping.md#/evidence) · 4 detected
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/5368697070696e67466565"></a>

### `pure ShippingFee`(parcel: [Parcel](Commerce.Shipping.md#/declarations/shape/50617263656c), discount: `Decimal`): `Decimal`

The fee to ship a parcel: a cancelled parcel does not ship, and an amount due at or above the threshold ships free.

**Rejects:** `ShippingError.NotShippable`

**Calculations**

- `due` = `parcel.Total * (1.0 - discount)`
- `shipsFree` = `due >= FreeShippingFrom`

**Rule:** decision table

| `parcel.Status` | `shipsFree` | result | shown by |
|---|---|---|---|
| `Cancelled(_)` | `_` | `reject ShippingError.NotShippable` | ["the fee follows the amount due", row 4](Commerce.Shipping.md#/functions/ShippingFee/verify/1/row/4) |
| `_` | `true` | `0.00` | ["the fee follows the amount due", row 2](Commerce.Shipping.md#/functions/ShippingFee/verify/1/row/2), ["the fee follows the amount due", row 3](Commerce.Shipping.md#/functions/ShippingFee/verify/1/row/3) |
| `_` | `false` | `4.90` | ["the fee follows the amount due", row 1](Commerce.Shipping.md#/functions/ShippingFee/verify/1/row/1) |

**Reads constants:** [Commerce.Shipping.FreeShippingFrom](Commerce.Shipping.md#/declarations/const/467265655368697070696e6746726f6d) = `100`

**Verified behaviors:**

- **the fee follows the amount due** _[verified]_ — listed examples checked
  - <a id="/functions/ShippingFee/verify/1/row/1"></a>`(Parcel { Status: ShipmentStatus.Open, Total: 110.00 }, 0.10)` == 4.90 _[verified]_ — returned a value
  - <a id="/functions/ShippingFee/verify/1/row/2"></a>`(Parcel { Status: ShipmentStatus.Open, Total: 100.00 }, 0.00)` == 0.00 _[verified]_ — returned a value
  - <a id="/functions/ShippingFee/verify/1/row/3"></a>`(Parcel { Status: ShipmentStatus.Open, Total: 120.00 }, 0.10)` == 0.00 _[verified]_ — returned a value
  - <a id="/functions/ShippingFee/verify/1/row/4"></a>`(Parcel { Status: ShipmentStatus.Cancelled("late"), Total: 120.00 }, 0.00)` rejects ShippingError.NotShippable _[verified]_ — rejected

**Discovered limits**

Trulic found these limits in the current code. The author does not require them.

- Every result is at most 4.90.
- Every result is at least 0.00.

_Proven for every input that the rule accepts, and checked by running 1 input. This does not show that any input reaches 4.90 or 0.00._

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 4 changes · 3 caught by examples · 1 rejected by the compiler

- `- -> +` (occurrence 1) caught by `Commerce.Shipping.ShippingFee` ["the fee follows the amount due", row 1](Commerce.Shipping.md#/functions/ShippingFee/verify/1/row/1)
- `>= -> >` (occurrence 1) caught by `Commerce.Shipping.ShippingFee` ["the fee follows the amount due", row 2](Commerce.Shipping.md#/functions/ShippingFee/verify/1/row/2)
- `(Cancelled(_), _); (_, true) -> (_, true); (Cancelled(_), _)` (occurrence 1) caught by `Commerce.Shipping.ShippingFee` ["the fee follows the amount due", row 4](Commerce.Shipping.md#/functions/ShippingFee/verify/1/row/4)

## Constants

<a id="/declarations/const/467265655368697070696e6746726f6d"></a>

### `FreeShippingFrom`

The amount due from which shipping is free.

**Type:** `Decimal`

**Value:** `100`

**Defined as:** `100.00`

## Unions

<a id="/declarations/union/536869706d656e74537461747573"></a>

### `ShipmentStatus`

- **`Open`**
- **`Cancelled`(Reason: `String`)**

## Errors

<a id="/declarations/error/5368697070696e674572726f72"></a>

### `ShippingError`

- **`NotShippable`**

## Shapes

<a id="/declarations/shape/50617263656c"></a>

### `Parcel`

| Field | Type |
|-------|------|
| `Status` | [ShipmentStatus](Commerce.Shipping.md#/declarations/union/536869706d656e74537461747573) |
| `Total` | `Decimal` |

## Verification work

- `Commerce.Shipping.ShippingFee` arguments · routine check · reached the input budget. Distinct inputs 18 of 18, checked 18, excluded 0, lost 0. Evaluator calls 18. Evaluator only. Sources Example 4, Boundary 13, Draw 1. Independent draws 1. Generator 5, seed withheld.
- Exploration · questions 1, failures 0, unresolved 1.
- Inputs from the budget 18. Evaluator calls 18, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 3 outcomes · 3 by rows · CC 3

**Mutation:** 4 changes · 3 caught by examples · 1 rejected by the compiler

## Trust

No trust entries.

