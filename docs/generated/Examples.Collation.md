# Module: Examples.Collation

[Source file](../../examples/Collation.trulic)

_Project: `examples`_

## Rationale

> A contextual rule names the linguistic order it needs. The host supplies
> the table for that order. A verify row names the order with a BCP 47
> collation identifier.

## Scenarios

- å follows z in Swedish · `SortNames` · verified
- Swedish differs from ordinal · `SortNames` · verified
- English differs from ordinal · `SortNames` · verified

**Evidence in this build** · source `01db70536fcf`

- **Build:** passed
- **Examples:** 3 passed ([SortNames](Examples.Collation.md#/declarations/function/536f72744e616d6573) 3)
- **Forall claims:** none
- **Outcomes:** no decision
- **Mutations:** [1 variant](Examples.Collation.md#/evidence) · 1 detected
- **Trust:** none

## Verification work

- `Examples.Collation.SortNames` arguments · routine check · reached the input budget. Distinct inputs 18 of 18, checked 18, excluded 0, lost 0. Evaluator calls 18. Evaluator only. Sources Boundary 7, Draw 18. Independent draws 1. Generator 4, seed 42.
- Exploration · questions 1, failures 0, unresolved 1.
- Inputs from the budget 18. Evaluator calls 18, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

## Functions

<a id="/declarations/function/536f72744e616d6573"></a>

### `contextual SortNames`(names: `List<String>`): `List<String>`

Sorts names through the order supplied for this invocation.

**Uses capabilities:** `Collation`

**Rule:** `names.sort(name => name, Collation)`

**Verified behaviors:**

- **å follows z in Swedish** _[verified]_ — listed examples checked
  - `(["Åke", "Zed"], Collation: "sv-SE")` == ["Zed", "Åke"] _[verified]_ — returned a value
- **Swedish differs from ordinal** _[verified]_ — listed examples checked
  - <a id="/functions/SortNames/verify/2/row/1"></a>`(["Zed", "aron"], Collation: "sv-SE")` == ["aron", "Zed"] _[verified]_ — returned a value
- **English differs from ordinal** _[verified]_ — listed examples checked
  - <a id="/functions/SortNames/verify/3/row/1"></a>`(["Zed", "Åke"], Collation: "en")` == ["Åke", "Zed"] _[verified]_ — returned a value

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

- `names.sort(name => name, Collation) -> names.sort(name => name)` (occurrence 1) caught by `Examples.Collation.SortNames` ["English differs from ordinal", row 1](Examples.Collation.md#/functions/SortNames/verify/3/row/1), `Examples.Collation.SortNames` ["Swedish differs from ordinal", row 1](Examples.Collation.md#/functions/SortNames/verify/2/row/1)

<a id="/evidence"></a>

## Module evidence

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

## Trust

No trust entries.

