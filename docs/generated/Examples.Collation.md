# Module: Examples.Collation

_Numeric model: `exact-rational-v1` (language reference §4.8)._

## Rationale

> A contextual rule names the linguistic order it needs. The host supplies
> the table for that order. A verify row names the order with a BCP 47
> collation identifier.

## Functions

### `contextual SortNames(names: List<String>): List<String>`

Sorts names through the order supplied for this invocation.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Uses capabilities:** `Collation`

**Verified behaviors:**

- **å follows z in Swedish** _[verified]_
  - `(["Åke", "Zed"], "sv-SE")` == ["Zed", "Åke"]
- **Swedish differs from ordinal** _[verified]_
  - `(["Zed", "aron"], "sv-SE")` == ["aron", "Zed"]
- **English differs from ordinal** _[verified]_
  - `(["Zed", "Åke"], "en")` == ["Åke", "Zed"]

## Module evidence

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1; mutation: 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

