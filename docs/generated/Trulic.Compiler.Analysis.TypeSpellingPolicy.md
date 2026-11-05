# Module: Trulic.Compiler.Analysis.TypeSpellingPolicy

## Rationale

> Each built-in has exactly one spelling (ADR-0038). A name another
> language uses for a built-in is not an alias: in a type position it is
> TRULIC2159, and the message names the Trulic type to write. The width
> spellings name Integer and a check clause, because Integer is the only
> whole number and a bound is the author's to state. DateTime names
> LocalDateTime, the zoneless label, or Instant, the point in time. A
> name outside this table is no foreign spelling and resolves, or not, as
> any other name. Compiled into Trulic.Compiler through the checked-in
> bootstrap snapshot (ADR-0018).

## Functions

### `pure ForeignSpellingAdvice(name: String): String`

The advice the pointing error gives for a foreign spelling of a
built-in. Empty for a name that is no known foreign spelling.

**Evidence:** 16 outcomes · 16 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 16

**Mutation:** no variants

**Verified behaviors:**

- **whole-number spellings** _[verified]_
  - `"Int64"` == "write `Integer`; bound it with a `check` clause"
  - `"Int32"` == "write `Integer`; bound it with a `check` clause"
  - `"Byte"` == "write `Integer`; bound it with a `check` clause"
  - `"int"` == "write `Integer`; bound it with a `check` clause"
  - `"long"` == "write `Integer`; bound it with a `check` clause"
  - `"short"` == "write `Integer`; bound it with a `check` clause"
  - `"uint"` == "write `Integer`; bound it with a `check` clause"
  - `"ulong"` == "write `Integer`; bound it with a `check` clause"
- **the other spellings** _[verified]_
  - `"DateTime"` == "it names no zone; write `LocalDateTime`, or `Instant` for a point in time"
  - `"Guid"` == "write `Uuid`"
  - `"string"` == "write `String`"
  - `"bool"` == "write `Boolean`"
  - `"decimal"` == "write `Decimal`"
  - `"double"` == "Trulic has no floating point (ADR-0007); write `Decimal`"
  - `"float"` == "Trulic has no floating point (ADR-0007); write `Decimal`"
- **names that are no foreign spelling** _[verified]_
  - `"Integer"` == ""
  - `"LocalDateTime"` == ""
  - `"Uuid"` == ""
  - `"Bytes"` == ""
  - `"Invoice"` == ""

### `pure FixedSpelling(name: String): String`

The spelling `trulic compile fix` writes in place of a foreign one.
Only DateTime has one: it was a Trulic name, and LocalDateTime means
what it meant. Int64, Int32 and Byte were Trulic names too, but the
bound a check clause states is the author's. The other spellings never
compiled, so no source needs them migrated.

**Evidence:** 2 outcomes · 2 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 2

**Mutation:** no variants

**Verified behaviors:**

- **the one rename** _[verified]_
  - `"DateTime"` == "LocalDateTime"
  - `"Int32"` == ""
  - `"Guid"` == ""
  - `"LocalDateTime"` == ""

## Module evidence

**Evidence:** 18 outcomes · 18 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 18

**Mutation:** no variants

## Trust

**Totals:** 18 outcomes · 18 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 18; mutation: no variants

No trust entries.

