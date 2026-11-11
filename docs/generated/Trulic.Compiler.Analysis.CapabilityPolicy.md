# Module: Trulic.Compiler.Analysis.CapabilityPolicy

_Numeric model: `exact-rational-v1` (language reference §4.8)._

## Rationale

> The contextual-capability vocabulary: which names a `using [...]` clause
> may declare, and what Trulic type each one's slot holds. The set is
> CLOSED, so a spelling outside it answers with the empty name — a decline
> the seam reads as "no capability" rather than as a slot named after
> whatever was written — `using [Seed]` reaches the unknown-capability
> diagnostic like any other typo (ADR-0017). A verify row labels its
> capability inputs by their declared spelling. Labels match exactly, so the
> lowercase parameter namespace and PascalCase capability namespace do not
> collide. Compiled into
> Trulic.Compiler through the checked-in bootstrap snapshot (ADR-0018).

## Functions

### `pure DeclaredCapabilities(): List<String>`

Every capability a `using [...]` clause may declare, in declaration order —
which is the order a row's positional capability inputs pair against.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** no variants

**Verified behaviors:**

- **the closed set** _[verified]_
  - `()` == ["Moment", "CauseId", "Collation"]

### `pure DeclaredCapability(spelling: String): String`

The declared capability a written spelling names, or "" when it names none.

**Evidence:** 4 outcomes · 4 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 4

**Mutation:** no variants

**Verified behaviors:**

- **a spelling resolves to the declared name** _[verified]_
  - `"Moment"` == "Moment"
  - `"moment"` == ""
  - `"MOMENT"` == ""
  - `"CauseId"` == "CauseId"
  - `"causeid"` == ""
  - `"Collation"` == "Collation"
  - `"collation"` == ""
  - `"Seed"` == ""
  - `"NotACapability"` == ""

### `pure SlotType(spelling: String): String`

The Trulic type a capability's slot holds, or "" when the spelling names no
capability. `Instant` is a zoned point in time, which is what the emitted
parameter's host type is the mapping of.

**Evidence:** 4 outcomes · 4 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 4

**Mutation:** no variants

**Verified behaviors:**

- **a capability's slot type** _[verified]_
  - `"Moment"` == "Instant"
  - `"moment"` == ""
  - `"CauseId"` == "Uuid"
  - `"Collation"` == "Collation"
  - `"NotACapability"` == ""

### `pure IsCapabilityOnlyType(typeName: String): Boolean`

Whether a built-in type exists only as a synthesized capability slot.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **only Collation is capability-only** _[verified]_
  - `"Collation"` == true
  - `"Instant"` == false
  - `"Uuid"` == false
  - `"String"` == false

## Module evidence

**Evidence:** 8 outcomes · 8 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 10

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 8 outcomes · 8 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 10; mutation: 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

