# Module: Examples.CodedDispatch

_Project: `examples`_

## Rationale

> Coded dispatch rules validate fixed fields and maintain immutable routing
> data. The rules keep tag batches ordered while they remove duplicates and
> expose the final tag as an optional value.

**Claims:** verified

## Functions

<a id="/declarations/function/4973496e7465726e616c53776564697368"></a>

### `pure IsInternalSwedish`(code: `String`): `Boolean`

Whether a code belongs to the internal Swedish dispatch channel.

**Rule:** `code.startsWith("INT-") && code.endsWith("-SE")`

**Verified behaviors:**

- **accepts the complete marker** _[verified]_ — listed examples checked
  - `"INT-482-SE"` == true _[verified]_ — returned a value
- **requires both markers** _[verified]_ — listed examples checked
  - `"INT-482-NO"` == false _[verified]_ — returned a value

**Evidence:** no decision · CC 1

**Mutation:** 3 variants · 3 by rows

<a id="/declarations/function/436f756e7472794669656c64"></a>

### `pure CountryField`(code: `String`): `String`

The two-code-point country field at the start of a dispatch code.

**Rule:** `code.slice(0, 2)`

**Verified behaviors:**

- **reads a fixed-width field** _[verified]_ — listed examples checked
  - `"SE355000"` == "SE" _[verified]_ — returned a value

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

<a id="/declarations/function/46696e616c546167"></a>

### `pure FinalTag`(tags: `List<String>`): `Option<String>`

The final tag, when the route has any tags.

**Rule:** `tags.Last`

**Verified behaviors:**

- **returns the final tag** _[verified]_ — listed examples checked
  - `["bulk", "fragile"]` == Some("fragile") _[verified]_ — returned a value
- **keeps absence explicit** _[verified]_ — listed examples checked
  - `[]` == None — inferred: `[]: List<String>`, `None: Option<String>` _[verified]_ — returned a value

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

<a id="/declarations/function/556e6971756554616773"></a>

### `pure UniqueTags`(tags: `List<String>`): `List<String>`

The first occurrence of each tag, in the author's order.

**Rule:** `tags.Distinct`

**Verified behaviors:**

- **keeps the first occurrence** _[verified]_ — listed examples checked
  - `["fragile", "bulk", "fragile"]` == ["fragile", "bulk"] _[verified]_ — returned a value

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

<a id="/declarations/function/416c6c54616773"></a>

### `pure AllTags`(batches: `List<List<String>>`): `List<String>`

All tags from ordered batches, with one list level removed.

**Rule:** `batches.Flatten`

**Verified behaviors:**

- **keeps batch and tag order** _[verified]_ — listed examples checked
  - `[["bulk"], [], ["fragile", "insured"]]` == ["bulk", "fragile", "insured"] — inferred: `[["bulk"], [], ["fragile", "insured"]]: List<List<String>>` _[verified]_ — returned a value

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

<a id="/declarations/function/576974686f757444657374696e6174696f6e"></a>

### `pure WithoutDestination`(routes: `Map<String, Integer>`, destination: `String`): `Map<String, Integer>`

Routing overrides without one destination.

**Rule:** `routes.remove(destination)`

**Verified behaviors:**

- **removes a destination immutably** _[verified]_ — listed examples checked
  - `(Map<String, Integer> { "SE": 1, "US": 2 }, "SE")` == Map<String, Integer> { "US": 2 } _[verified]_ — returned a value
- **an absent destination is total** _[verified]_ — listed examples checked
  - `(Map<String, Integer> { "SE": 1 }, "NO")` == Map<String, Integer> { "SE": 1 } _[verified]_ — returned a value

**Evidence:** no decision · CC 1

**Mutation:** 1 variants · 1 by rows

## Module evidence

**Evidence:** no decision · CC 6

**Mutation:** 8 variants · 8 by rows

## Trust

No trust entries.

