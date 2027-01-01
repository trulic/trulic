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

**Evidence in this build** · source `9d0c53cd7780`

- **Build:** passed
- **Examples:** 3 passed ([SortNames](Examples.Collation.md#/declarations/function/536f72744e616d6573) 3)
- **Claims about all inputs:** none
- **Outcomes:** no branch outcomes to cover
- **Would we notice a change?** [1 change](Examples.Collation.md#/evidence) · 1 detected
- **Assumptions and limits:** none listed in the trust report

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

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 caught by examples

- `names.sort(name => name, Collation) -> names.sort(name => name)` (occurrence 1) caught by `Examples.Collation.SortNames` ["English differs from ordinal", row 1](Examples.Collation.md#/functions/SortNames/verify/3/row/1), `Examples.Collation.SortNames` ["Swedish differs from ordinal", row 1](Examples.Collation.md#/functions/SortNames/verify/2/row/1)

## Verification work

- `Examples.Collation.SortNames` arguments · routine check · reached the input budget. Distinct inputs 18 of 18, checked 18, excluded 0, lost 0. Evaluator calls 18. Evaluator only. Sources Boundary 7, Draw 18. Independent draws 1. Generator 5, seed withheld.
- Exploration · questions 1, failures 0, unresolved 1.
- Inputs from the budget 18. Evaluator calls 18, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 caught by examples

## Trust

No trust entries.

