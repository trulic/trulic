# Module: Examples.Collation

_Project: `examples`_

## Rationale

> A contextual rule names the linguistic order it needs. The host supplies
> the table for that order. A verify row names the order with a BCP 47
> collation identifier.

**Claims:** verified

## Functions

<a id="/declarations/function/536f72744e616d6573"></a>

### `contextual SortNames`(names: `List<String>`): `List<String>`

Sorts names through the order supplied for this invocation.

**Uses capabilities:** `Collation`

**Rule:** `names.sort(name => name, Collation)`

**Verified behaviors:**

- **å follows z in Swedish** _[verified]_ — listed examples checked
  - `(["Åke", "Zed"], "sv-SE")` == ["Zed", "Åke"] _[verified]_ — returned a value
- **Swedish differs from ordinal** _[verified]_ — listed examples checked
  - `(["Zed", "aron"], "sv-SE")` == ["aron", "Zed"] _[verified]_ — returned a value
- **English differs from ordinal** _[verified]_ — listed examples checked
  - `(["Zed", "Åke"], "en")` == ["Åke", "Zed"] _[verified]_ — returned a value

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

## Module evidence

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

## Trust

No trust entries.

