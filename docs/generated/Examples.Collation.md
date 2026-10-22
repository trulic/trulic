# Module: Examples.Collation

## Rationale

> A contextual rule names the linguistic order it needs. The host supplies
> the table for that order. A verify row names the order with a BCP 47
> collation identifier.

## Functions

### `contextual SortNames(names: List<String>): List<String>`

Sorts names through the order supplied for this invocation.

**Obligations:** Happy paths 1/1

**Uses capabilities:** `Collation`

**Verified behaviors:**

- **å follows z in Swedish** _[verified]_
  - `(["Åke", "Zed"], "sv-SE")` == ["Zed", "Åke"]
- **Swedish differs from ordinal** _[verified]_
  - `(["Zed", "aron"], "sv-SE")` == ["aron", "Zed"]
- **English differs from ordinal** _[verified]_
  - `(["Zed", "Åke"], "en")` == ["Åke", "Zed"]

## Trust

No trust entries.

