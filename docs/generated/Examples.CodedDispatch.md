# Module: Examples.CodedDispatch

_Numeric model: `exact-rational-v1` (language reference §4.8)._

## Rationale

> Coded dispatch rules validate fixed fields and maintain immutable routing
> data. The rules keep tag batches ordered while they remove duplicates and
> expose the final tag as an optional value.

## Functions

### `pure IsInternalSwedish(code: String): Boolean`

Whether a code belongs to the internal Swedish dispatch channel.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 3 variants · 3 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **accepts the complete marker** _[verified]_
  - `"INT-482-SE"` == true
- **requires both markers** _[verified]_
  - `"INT-482-NO"` == false

### `pure CountryField(code: String): String`

The two-code-point country field at the start of a dispatch code.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **reads a fixed-width field** _[verified]_
  - `"SE355000"` == "SE"

### `pure FinalTag(tags: List<String>): Option<String>`

The final tag, when the route has any tags.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **returns the final tag** _[verified]_
  - `["bulk", "fragile"]` == Some("fragile")
- **keeps absence explicit** _[verified]_
  - `[]` == None — inferred: `[]: List<String>`, `None: Option<String>`

### `pure UniqueTags(tags: List<String>): List<String>`

The first occurrence of each tag, in the author's order.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **keeps the first occurrence** _[verified]_
  - `["fragile", "bulk", "fragile"]` == ["fragile", "bulk"]

### `pure AllTags(batches: List<List<String>>): List<String>`

All tags from ordered batches, with one list level removed.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **keeps batch and tag order** _[verified]_
  - `[["bulk"], [], ["fragile", "insured"]]` == ["bulk", "fragile", "insured"] — inferred: `[["bulk"], [], ["fragile", "insured"]]: List<List<String>>`

### `pure WithoutDestination(routes: Map<String, Integer>, destination: String): Map<String, Integer>`

Routing overrides without one destination.

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 1

**Mutation:** 1 variants · 1 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

**Verified behaviors:**

- **removes a destination immutably** _[verified]_
  - `(Map<String, Integer> { "SE": 1, "US": 2 }, "SE")` == Map<String, Integer> { "US": 2 }
- **an absent destination is total** _[verified]_
  - `(Map<String, Integer> { "SE": 1 }, "NO")` == Map<String, Integer> { "SE": 1 }

## Module evidence

**Evidence:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 6

**Mutation:** 8 variants · 8 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

## Trust

**Totals:** 0 outcomes · 0 by rows · 0 by proof · 0 sampled · 0 unverified · 0 dead · 0 without evidence · CC 6; mutation: 8 variants · 8 by rows · 0 by defect · 0 by analysis · 0 by proof · 0 equivalent (Z3) · 0 equivalent (Sampled)

No trust entries.

