# Module: Trulic.Compiler.Analysis.CapabilityPolicy

## Rationale

> The contextual-capability vocabulary: which names a `using [...]` clause
> may declare, and what Trulic type each one's slot holds. The set is
> CLOSED, so a spelling outside it answers with the empty name — a decline
> the seam reads as "no capability" rather than as a slot named after
> whatever was written — `using [Seed]` reaches the unknown-capability
> diagnostic like any other typo (ADR-0017). A verify row labels its
> capability inputs freely, so a spelling is matched case-insensitively and
> every consumer reads the DECLARED name back. Compiled into
> Trulic.Compiler through the checked-in bootstrap snapshot (ADR-0018).

## Functions

### `pure DeclaredCapabilities(): List<String>`

Every capability a `using [...]` clause may declare, in declaration order —
which is the order a row's positional capability inputs pair against.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **the closed set** _[verified]_
  - `()` == ["Moment", "CauseId", "Collation"]

### `pure DeclaredCapability(spelling: String): String`

The declared capability a written spelling names, or "" when it names none.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **a spelling resolves to the declared name** _[verified]_
  - `"Moment"` == "Moment"
  - `"moment"` == "Moment"
  - `"MOMENT"` == "Moment"
  - `"CauseId"` == "CauseId"
  - `"causeid"` == "CauseId"
  - `"Collation"` == "Collation"
  - `"collation"` == "Collation"
  - `"Seed"` == ""
  - `"NotACapability"` == ""

### `pure SlotType(spelling: String): String`

The Trulic type a capability's slot holds, or "" when the spelling names no
capability. `Instant` is a zoned point in time, which is what the emitted
parameter's host type is the mapping of.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **a capability's slot type** _[verified]_
  - `"Moment"` == "Instant"
  - `"moment"` == "Instant"
  - `"CauseId"` == "Uuid"
  - `"Collation"` == "Collation"
  - `"NotACapability"` == ""

### `pure IsCapabilityOnlyType(typeName: String): Boolean`

Whether a built-in type exists only as a synthesized capability slot.

**Obligations:** Happy paths 1/1

**Verified behaviors:**

- **only Collation is capability-only** _[verified]_
  - `"Collation"` == true
  - `"Instant"` == false
  - `"Uuid"` == false
  - `"String"` == false

## Trust

No trust entries.

