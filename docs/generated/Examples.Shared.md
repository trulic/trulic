# Module: Examples.Shared

[Source file](../../examples/Shared.trulic)

_Project: `examples`_

**Used by (imports):** [Examples.AdvancedPatterns](Examples.AdvancedPatterns.md), [Examples.Core](Examples.Core.md), [Examples.EventsAndProjections](Examples.EventsAndProjections.md), [Examples.FunctionImports](Examples.FunctionImports.md), [Examples.Governance](Examples.Governance.md)

## Rationale

> Shared aliases used across examples to demonstrate module imports
> and avoid repeating core primitives in every file.

## Scenarios

- below minimum is clamped up · `Clamp` · verified
- above maximum is clamped down · `Clamp` · verified
- value in range is unchanged · `Clamp` · verified
- equal bounds give that bound · `Clamp` · verified
- crossed bounds are rejected · `Clamp` · verified
- money admits zero and refuses debt · `Money` · verified
- positive · `Quantity` · verified
- not empty · `Sku` · verified
- an address needs its separator · `Email` · verified
- a zip code has five characters · `ZipCode` · verified
- both bounds belong to the range · `Rate` · verified

**Evidence in this build** · source `4536ee6582d7`

- **Build:** passed
- **Examples:** 19 passed ([Clamp](Examples.Shared.md#/declarations/function/436c616d70) 5, [Money](Examples.Shared.md#/declarations/alias/4d6f6e6579) 2, [Quantity](Examples.Shared.md#/declarations/alias/5175616e74697479) 2, [Sku](Examples.Shared.md#/declarations/alias/536b75) 2, [Email](Examples.Shared.md#/declarations/alias/456d61696c) 2, [ZipCode](Examples.Shared.md#/declarations/alias/5a6970436f6465) 2, [Rate](Examples.Shared.md#/declarations/alias/52617465) 4)
- **Claims about all inputs:** none
- **Outcomes:** 20 of 20 with passing evidence (20 by examples: [Money](Examples.Shared.md#/declarations/alias/4d6f6e6579) 2, [Quantity](Examples.Shared.md#/declarations/alias/5175616e74697479) 2, [Sku](Examples.Shared.md#/declarations/alias/536b75) 2, [Email](Examples.Shared.md#/declarations/alias/456d61696c) 2, [ZipCode](Examples.Shared.md#/declarations/alias/5a6970436f6465) 2, [Rate](Examples.Shared.md#/declarations/alias/52617465) 4, [Clamp](Examples.Shared.md#/declarations/function/436c616d70) 6)
- **Would we notice a change?** [22 changes](Examples.Shared.md#/evidence) · 20 detected · 2 equivalent
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/436c616d70"></a>

### `pure Clamp`(value: `Integer`, min: `Integer`, max: `Integer`): `Integer`

**Rejects:** [ClampError](Examples.Shared.md#/declarations/error/436c616d704572726f72)

**Preconditions:**

- `min <= max` rejects `ClampError.BoundsCrossed`

**Rule:**

<details><summary>Source</summary>

```trulic
{
    if (value < min) {
        return min
    }
    if (value > max) {
        return max
    }
    return value
}
```

</details>

**Used by:** [Examples.FunctionImports](Examples.FunctionImports.md)

**Called by Trulic functions:** [Examples.FunctionImports.BoundedValue](Examples.FunctionImports.md#/declarations/function/426f756e64656456616c7565), [Examples.FunctionImports.BoundedValueQualified](Examples.FunctionImports.md#/declarations/function/426f756e64656456616c75655175616c6966696564)

**Verified behaviors:**

- **below minimum is clamped up** _[verified]_ — listed examples checked
  - <a id="/functions/Clamp/verify/1/row/1"></a>`(value: 0, min: 10, max: 100)` == 10 _[verified]_ — returned a value
- **above maximum is clamped down** _[verified]_ — listed examples checked
  - <a id="/functions/Clamp/verify/2/row/1"></a>`(value: 200, min: 0, max: 100)` == 100 _[verified]_ — returned a value
- **value in range is unchanged** _[verified]_ — listed examples checked
  - <a id="/functions/Clamp/verify/3/row/1"></a>`(value: 50, min: 0, max: 100)` == 50 _[verified]_ — returned a value
- **equal bounds give that bound** _[verified]_ — listed examples checked
  - <a id="/functions/Clamp/verify/4/row/1"></a>`(value: 0, min: 0, max: 0)` == 0 _[verified]_ — returned a value
- **crossed bounds are rejected** _[verified]_ — listed examples checked
  - <a id="/functions/Clamp/verify/5/row/1"></a>`(value: 1, min: 1, max: 0)` rejects ClampError.BoundsCrossed _[verified]_ — rejected

**Generated questions**

Ask the policy owner for the expected result. Each replay shows what the current rule does.

- <a id="/declarations/function/436c616d70/questions/8FA701F8751E3B32C60E2159A40E359D17B47D6F6B96E8B2588C44B9BB0E7B33"></a>**What should Clamp do when min is 100?**
  `Clamp(0, 100, 100)` returned `100`. Based on ["below minimum is clamped up", row 1](Examples.Shared.md#/functions/Clamp/verify/1/row/1).
- <a id="/declarations/function/436c616d70/questions/A71ED53D4785BE2392494E64A924882DABF48A2663AEA4F7E38B8AD496DA6B8E"></a>**Should Clamp return a value when min is -1?**
  `Clamp(0, -1, 100)` returned `0`. Based on ["below minimum is clamped up", row 1](Examples.Shared.md#/functions/Clamp/verify/1/row/1).
- <a id="/declarations/function/436c616d70/questions/413F1F4C3B70A7C3414BF4E4E6A3A0D0C7748AB378ACB10F88EED7FA007E73C6"></a>**What should Clamp do when min is 0?**
  `Clamp(0, 0, 100)` returned `0`. Based on ["below minimum is clamped up", row 1](Examples.Shared.md#/functions/Clamp/verify/1/row/1).
- <a id="/declarations/function/436c616d70/questions/438741CCD0225CDA40F5B6DA3A5CFCFE5F247AB7C5A88C23F63DB6AC323864E4"></a>**What should Clamp do when min is 1?**
  `Clamp(0, 1, 100)` returned `1`. Based on ["below minimum is clamped up", row 1](Examples.Shared.md#/functions/Clamp/verify/1/row/1).
- <a id="/declarations/function/436c616d70/questions/2779D6B71D5E797FA7E172001599877E3FF5CED6C2C102EAC7C170FBA1BBCDEF"></a>**What should Clamp do when min is 101?**
  `Clamp(0, 101, 100)` rejected with `ClampError.BoundsCrossed`. Based on ["below minimum is clamped up", row 1](Examples.Shared.md#/functions/Clamp/verify/1/row/1).
- <a id="/declarations/function/436c616d70/questions/9D4E8B6F68184AB50619E8F311CF3F62450CB29A4F1120CA255BEE56E9200E05"></a>**What should Clamp do when min is 99?**
  `Clamp(0, 99, 100)` returned `99`. Based on ["below minimum is clamped up", row 1](Examples.Shared.md#/functions/Clamp/verify/1/row/1).

**Evidence:** 6 outcomes · 6 by rows · CC 4

**Mutation:** 8 changes · 6 caught by examples · 2 proved equivalent

- `(value: Integer, min: Integer) -> (min: Integer, value: Integer)` (occurrence 1) caught by `Examples.FunctionImports.BoundedValue` ["above range is clamped down", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/2/row/1), `Examples.FunctionImports.BoundedValueQualified` ["qualified call above range", row 1](Examples.FunctionImports.md#/functions/BoundedValueQualified/verify/2/row/1), `Examples.Shared.Clamp` ["above maximum is clamped down", row 1](Examples.Shared.md#/functions/Clamp/verify/2/row/1)
- `(min: Integer, max: Integer) -> (max: Integer, min: Integer)` (occurrence 1) caught by `Examples.FunctionImports.BoundedValue` ["above range is clamped down", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/2/row/1), `Examples.FunctionImports.BoundedValue` ["below range is clamped up", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/1/row/1), `Examples.FunctionImports.BoundedValue` ["value in range is unchanged", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/3/row/1), `Examples.FunctionImports.BoundedValueQualified` ["qualified call above range", row 1](Examples.FunctionImports.md#/functions/BoundedValueQualified/verify/2/row/1), `Examples.FunctionImports.BoundedValueQualified` ["qualified call below range", row 1](Examples.FunctionImports.md#/functions/BoundedValueQualified/verify/1/row/1), `Examples.Shared.Clamp` ["above maximum is clamped down", row 1](Examples.Shared.md#/functions/Clamp/verify/2/row/1), `Examples.Shared.Clamp` ["below minimum is clamped up", row 1](Examples.Shared.md#/functions/Clamp/verify/1/row/1), `Examples.Shared.Clamp` ["value in range is unchanged", row 1](Examples.Shared.md#/functions/Clamp/verify/3/row/1)
- `min <= max -> true` (occurrence 1) caught by `Examples.FunctionImports.BoundedValue` ["crossed bounds are rejected", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/5/row/1), `Examples.FunctionImports.BoundedValueQualified` ["qualified call below range", row 3](Examples.FunctionImports.md#/functions/BoundedValueQualified/verify/1/row/3), `Examples.Shared.Clamp` ["crossed bounds are rejected", row 1](Examples.Shared.md#/functions/Clamp/verify/5/row/1)
- `<= -> <` (occurrence 1) caught by `Examples.FunctionImports.BoundedValue` ["equal bounds give that bound", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/4/row/1), `Examples.FunctionImports.BoundedValueQualified` ["qualified call below range", row 2](Examples.FunctionImports.md#/functions/BoundedValueQualified/verify/1/row/2), `Examples.Shared.Clamp` ["equal bounds give that bound", row 1](Examples.Shared.md#/functions/Clamp/verify/4/row/1)
- `if (value < min) { … } -> (removed)` (occurrence 1) caught by `Examples.FunctionImports.BoundedValue` ["below range is clamped up", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/1/row/1), `Examples.FunctionImports.BoundedValueQualified` ["qualified call below range", row 1](Examples.FunctionImports.md#/functions/BoundedValueQualified/verify/1/row/1), `Examples.Shared.Clamp` ["below minimum is clamped up", row 1](Examples.Shared.md#/functions/Clamp/verify/1/row/1)
- `if (value > max) { … } -> (removed)` (occurrence 1) caught by `Examples.FunctionImports.BoundedValue` ["above range is clamped down", row 1](Examples.FunctionImports.md#/functions/BoundedValue/verify/2/row/1), `Examples.FunctionImports.BoundedValueQualified` ["qualified call above range", row 1](Examples.FunctionImports.md#/functions/BoundedValueQualified/verify/2/row/1), `Examples.Shared.Clamp` ["above maximum is clamped down", row 1](Examples.Shared.md#/functions/Clamp/verify/2/row/1)

## Types

<a id="/declarations/alias/4d6f6e6579"></a>

### `Money`

**Used by:** [Examples.AdvancedPatterns](Examples.AdvancedPatterns.md), [Examples.Core](Examples.Core.md), [Examples.EventsAndProjections](Examples.EventsAndProjections.md)

**Base type:** `Rational`

**Constraints:**

- `value >= 0.0` rejects `InvalidMoney("Money cannot be negative")`

**Verified construction:**

- **money admits zero and refuses debt** _[verified]_ — listed examples checked
  - <a id="/types/Money/verify/1/row/1"></a>`-0.01` rejects InvalidMoney — inferred: `InvalidMoney: ValidationError` _[verified]_ — execution unknown
  - `0.0` == 0.0 _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 changes · 1 caught by examples · 1 rejected by the compiler

- `value >= 0.0 -> true` (occurrence 1) caught by `check:Examples.Shared.Money` ["money admits zero and refuses debt", row 1](Examples.Shared.md#/types/Money/verify/1/row/1)

<a id="/declarations/alias/5175616e74697479"></a>

### `Quantity`

**Used by:** [Examples.Core](Examples.Core.md), [Examples.EventsAndProjections](Examples.EventsAndProjections.md)

**Base type:** `Integer`

**Constraints:**

- `value > 0` rejects `InvalidQuantity("Quantity must be positive")`

**Verified construction:**

- **positive** _[verified]_ — listed examples checked
  - `0` rejects InvalidQuantity — inferred: `InvalidQuantity: ValidationError` _[verified]_ — execution unknown
  - `1` == 1 _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 changes · 2 rejected by the compiler

<a id="/declarations/alias/536b75"></a>

### `Sku`

**Used by:** [Examples.Core](Examples.Core.md)

**Base type:** `String`

**Constraints:**

- `value.Length > 0` rejects `InvalidSku("SKU cannot be empty")`

**Verified construction:**

- **not empty** _[verified]_ — listed examples checked
  - <a id="/types/Sku/verify/1/row/1"></a>`""` rejects InvalidSku — inferred: `InvalidSku: ValidationError` _[verified]_ — execution unknown
  - `"A"` == "A" _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 changes · 2 caught by examples

- `value.Length > 0 -> true` (occurrence 1) caught by `check:Examples.Shared.Sku` ["not empty", row 1](Examples.Shared.md#/types/Sku/verify/1/row/1)
- `> -> >=` (occurrence 1) caught by `check:Examples.Shared.Sku` ["not empty", row 1](Examples.Shared.md#/types/Sku/verify/1/row/1)

<a id="/declarations/alias/456d61696c"></a>

### `Email`

**Used by:** [Examples.AdvancedPatterns](Examples.AdvancedPatterns.md), [Examples.Core](Examples.Core.md), [Examples.Governance](Examples.Governance.md)

**Base type:** `String`

**Constraints:**

- `value.contains("@")` rejects `InvalidEmail("Invalid email format")`

**Verified construction:**

- **an address needs its separator** _[verified]_ — listed examples checked
  - <a id="/types/Email/verify/1/row/1"></a>`"local"` rejects InvalidEmail — inferred: `InvalidEmail: ValidationError` _[verified]_ — execution unknown
  - `"a@b"` == "a@b" _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 1 change · 1 caught by examples

- `value.contains("@") -> true` (occurrence 1) caught by `check:Examples.Shared.Email` ["an address needs its separator", row 1](Examples.Shared.md#/types/Email/verify/1/row/1)

<a id="/declarations/alias/5a6970436f6465"></a>

### `ZipCode`

**Used by:** [Examples.Core](Examples.Core.md)

**Base type:** `String`

**Constraints:**

- `value.Length == 5` rejects `InvalidZipCode("ZipCode must be 5 characters")`

**Verified construction:**

- **a zip code has five characters** _[verified]_ — listed examples checked
  - <a id="/types/ZipCode/verify/1/row/1"></a>`"1234"` rejects InvalidZipCode — inferred: `InvalidZipCode: ValidationError` _[verified]_ — execution unknown
  - `"12345"` == "12345" _[verified]_ — execution unknown

**Evidence:**

- checks: 2 outcomes · 2 by rows · CC 2; mutation: 2 changes · 1 caught by examples · 1 rejected by the compiler

- `value.Length == 5 -> true` (occurrence 1) caught by `check:Examples.Shared.ZipCode` ["a zip code has five characters", row 1](Examples.Shared.md#/types/ZipCode/verify/1/row/1)

<a id="/declarations/alias/52617465"></a>

### `Rate`

**Used by:** [Examples.Core](Examples.Core.md), [Examples.EventsAndProjections](Examples.EventsAndProjections.md)

**Base type:** `Decimal`

**Constraints:**

- `value >= 0.0 && value <= 1.0` rejects `InvalidRate("Rate must be between 0.0 and 1.0")`

**Verified construction:**

- **both bounds belong to the range** _[verified]_ — listed examples checked
  - <a id="/types/Rate/verify/1/row/1"></a>`-0.1` rejects InvalidRate — inferred: `InvalidRate: ValidationError` _[verified]_ — execution unknown
  - `0.0` == 0.0 _[verified]_ — execution unknown
  - `1.0` == 1.0 _[verified]_ — execution unknown
  - `1.1` rejects InvalidRate — inferred: `InvalidRate: ValidationError` _[verified]_ — execution unknown

**Evidence:**

- checks: 4 outcomes · 4 by rows · CC 3; mutation: 5 changes · 1 caught by examples · 2 caused runtime errors · 2 rejected by the compiler

- `value >= 0.0 && value <= 1.0 -> value <= 1.0` (occurrence 1) caught by `check:Examples.Shared.Rate` ["both bounds belong to the range", row 1](Examples.Shared.md#/types/Rate/verify/1/row/1)

## Errors

<a id="/declarations/error/436c616d704572726f72"></a>

### `ClampError`

**Used by:** [Examples.FunctionImports](Examples.FunctionImports.md)

- **`BoundsCrossed`**

## Verification work

- `Examples.Shared.Clamp` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 5, Trace 1, Boundary 12, Draw 1. Independent draws 1. Generator 4, seed 42.
- Exploration · questions 1, failures 0, unresolved 1.
- Inputs from the budget 17. Evaluator calls 17, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 20 outcomes · 20 by rows · CC 17

**Mutation:** 22 changes · 12 caught by examples · 2 caused runtime errors · 6 rejected by the compiler · 2 proved equivalent

## Trust

No trust entries.

