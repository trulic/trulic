# Module: Examples.CodedDispatch

## Rationale

> Coded dispatch rules validate fixed fields and maintain immutable routing
> data. The rules keep tag batches ordered while they remove duplicates and
> expose the final tag as an optional value.

**Claims:** verified

## Functions

### `pure IsInternalSwedish(code: String): Boolean`

Whether a code belongs to the internal Swedish dispatch channel.

**Rule:** `code.startsWith("INT-") && code.endsWith("-SE")`

**Verified behaviors:**

- **accepts the complete marker** _[verified]_
  - `"INT-482-SE"` == true
- **requires both markers** _[verified]_
  - `"INT-482-NO"` == false

**Evidence:** no decision · CC 1

**Mutation:** 3 variants · 3 by rows

### `pure CountryField(code: String): String`

The two-code-point country field at the start of a dispatch code.

**Rule:** `code.slice(0, 2)`

**Verified behaviors:**

- **reads a fixed-width field** _[verified]_
  - `"SE355000"` == "SE"

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

### `pure FinalTag(tags: List<String>): Option<String>`

The final tag, when the route has any tags.

**Rule:** `tags.Last`

**Verified behaviors:**

- **returns the final tag** _[verified]_
  - `["bulk", "fragile"]` == Some("fragile")
- **keeps absence explicit** _[verified]_
  - `[]` == None — inferred: `[]: List<String>`, `None: Option<String>`

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

### `pure UniqueTags(tags: List<String>): List<String>`

The first occurrence of each tag, in the author's order.

**Rule:** `tags.Distinct`

**Verified behaviors:**

- **keeps the first occurrence** _[verified]_
  - `["fragile", "bulk", "fragile"]` == ["fragile", "bulk"]

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

### `pure AllTags(batches: List<List<String>>): List<String>`

All tags from ordered batches, with one list level removed.

**Rule:** `batches.Flatten`

**Verified behaviors:**

- **keeps batch and tag order** _[verified]_
  - `[["bulk"], [], ["fragile", "insured"]]` == ["bulk", "fragile", "insured"] — inferred: `[["bulk"], [], ["fragile", "insured"]]: List<List<String>>`

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

### `pure WithoutDestination(routes: Map<String, Integer>, destination: String): Map<String, Integer>`

Routing overrides without one destination.

**Rule:** `routes.remove(destination)`

**Verified behaviors:**

- **removes a destination immutably** _[verified]_
  - `(Map<String, Integer> { "SE": 1, "US": 2 }, "SE")` == Map<String, Integer> { "US": 2 }
- **an absent destination is total** _[verified]_
  - `(Map<String, Integer> { "SE": 1 }, "NO")` == Map<String, Integer> { "SE": 1 }

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

## Module evidence

**Evidence:** no decision · CC 6

**Mutation:** 8 variants · 8 by rows

## Trust

No trust entries.

