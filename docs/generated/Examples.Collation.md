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

**Evidence in this build** · source `3992cbf102ea`

- **Build:** passed
- **Examples:** 3 passed ([SortNames](Examples.Collation.md#/declarations/function/536f72744e616d6573) 3)
- **Forall claims:** none
- **Outcomes:** no decision
- **Mutations:** [1 variant](Examples.Collation.md#/evidence) · 1 detected
- **Trust:** none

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

