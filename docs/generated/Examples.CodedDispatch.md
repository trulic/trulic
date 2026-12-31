# Module: Examples.CodedDispatch

[Source file](../../examples/CodedDispatch.trulic)

_Project: `examples`_

## Rationale

> Coded dispatch rules validate fixed fields and maintain immutable routing
> data. The rules keep tag batches ordered while they remove duplicates and
> expose the final tag as an optional value.

## Scenarios

- accepts the complete marker · `IsInternalSwedish` · verified
- requires both markers · `IsInternalSwedish` · verified
- reads a fixed-width field · `CountryField` · verified
- returns the final tag · `FinalTag` · verified
- keeps absence explicit · `FinalTag` · verified
- keeps the first occurrence · `UniqueTags` · verified
- keeps batch and tag order · `AllTags` · verified
- removes a destination immutably · `WithoutDestination` · verified
- an absent destination is total · `WithoutDestination` · verified

**Evidence in this build** · source `2275c00c7502`

- **Build:** passed
- **Examples:** 9 passed ([IsInternalSwedish](Examples.CodedDispatch.md#/declarations/function/4973496e7465726e616c53776564697368) 2, [CountryField](Examples.CodedDispatch.md#/declarations/function/436f756e7472794669656c64) 1, [FinalTag](Examples.CodedDispatch.md#/declarations/function/46696e616c546167) 2, [UniqueTags](Examples.CodedDispatch.md#/declarations/function/556e6971756554616773) 1, [AllTags](Examples.CodedDispatch.md#/declarations/function/416c6c54616773) 1, [WithoutDestination](Examples.CodedDispatch.md#/declarations/function/576974686f757444657374696e6174696f6e) 2)
- **Claims about all inputs:** none
- **Outcomes:** no branch outcomes to cover
- **Would we notice a change?** [8 changes](Examples.CodedDispatch.md#/evidence) · 8 detected
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/4973496e7465726e616c53776564697368"></a>

### `pure IsInternalSwedish`(code: `String`): `Boolean`

Whether a code belongs to the internal Swedish dispatch channel.

**Rule:** `code.startsWith("INT-") && code.endsWith("-SE")`

**Verified behaviors:**

- **accepts the complete marker** _[verified]_ — listed examples checked
  - <a id="/functions/IsInternalSwedish/verify/1/row/1"></a>`"INT-482-SE"` == true _[verified]_ — returned a value
- **requires both markers** _[verified]_ — listed examples checked
  - <a id="/functions/IsInternalSwedish/verify/2/row/1"></a>`"INT-482-NO"` == false _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 3 changes · 3 caught by examples

- `&& -> ||` (occurrence 1) caught by `Examples.CodedDispatch.IsInternalSwedish` ["requires both markers", row 1](Examples.CodedDispatch.md#/functions/IsInternalSwedish/verify/2/row/1)
- `code.startsWith("INT-") -> code.endsWith("INT-")` (occurrence 1) caught by `Examples.CodedDispatch.IsInternalSwedish` ["accepts the complete marker", row 1](Examples.CodedDispatch.md#/functions/IsInternalSwedish/verify/1/row/1)
- `code.endsWith("-SE") -> code.startsWith("-SE")` (occurrence 1) caught by `Examples.CodedDispatch.IsInternalSwedish` ["accepts the complete marker", row 1](Examples.CodedDispatch.md#/functions/IsInternalSwedish/verify/1/row/1)

<a id="/declarations/function/436f756e7472794669656c64"></a>

### `pure CountryField`(code: `String`): `String`

The two-code-point country field at the start of a dispatch code.

**Rule:** `code.slice(0, 2)`

**Verified behaviors:**

- **reads a fixed-width field** _[verified]_ — listed examples checked
  - <a id="/functions/CountryField/verify/1/row/1"></a>`"SE355000"` == "SE" _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 caught by examples

- `code.slice(0, 2) -> code` (occurrence 1) caught by `Examples.CodedDispatch.CountryField` ["reads a fixed-width field", row 1](Examples.CodedDispatch.md#/functions/CountryField/verify/1/row/1)

<a id="/declarations/function/46696e616c546167"></a>

### `pure FinalTag`(tags: `List<String>`): `Option<String>`

The final tag, when the route has any tags.

**Rule:** `tags.LastOrNone`

**Verified behaviors:**

- **returns the final tag** _[verified]_ — listed examples checked
  - <a id="/functions/FinalTag/verify/1/row/1"></a>`["bulk", "fragile"]` == Some("fragile") _[verified]_ — returned a value
- **keeps absence explicit** _[verified]_ — listed examples checked
  - `[]` == None — inferred: `[]: List<String>`, `None: Option<String>` _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 caught by examples

- `tags.LastOrNone -> tags.FirstOrNone` (occurrence 1) caught by `Examples.CodedDispatch.FinalTag` ["returns the final tag", row 1](Examples.CodedDispatch.md#/functions/FinalTag/verify/1/row/1)

<a id="/declarations/function/556e6971756554616773"></a>

### `pure UniqueTags`(tags: `List<String>`): `List<String>`

The first occurrence of each tag, in the author's order.

**Rule:** `tags.Distinct`

**Verified behaviors:**

- **keeps the first occurrence** _[verified]_ — listed examples checked
  - <a id="/functions/UniqueTags/verify/1/row/1"></a>`["fragile", "bulk", "fragile"]` == ["fragile", "bulk"] _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 caught by examples

- `tags.Distinct -> tags` (occurrence 1) caught by `Examples.CodedDispatch.UniqueTags` ["keeps the first occurrence", row 1](Examples.CodedDispatch.md#/functions/UniqueTags/verify/1/row/1)

<a id="/declarations/function/416c6c54616773"></a>

### `pure AllTags`(batches: `List<List<String>>`): `List<String>`

All tags from ordered batches, with one list level removed.

**Rule:** `batches.Flatten`

**Verified behaviors:**

- **keeps batch and tag order** _[verified]_ — listed examples checked
  - <a id="/functions/AllTags/verify/1/row/1"></a>`[["bulk"], [], ["fragile", "insured"]]` == ["bulk", "fragile", "insured"] — inferred: `[["bulk"], [], ["fragile", "insured"]]: List<List<String>>` _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 caught by examples

- `batches.Flatten -> batches.Flatten.Reverse` (occurrence 1) caught by `Examples.CodedDispatch.AllTags` ["keeps batch and tag order", row 1](Examples.CodedDispatch.md#/functions/AllTags/verify/1/row/1)

<a id="/declarations/function/576974686f757444657374696e6174696f6e"></a>

### `pure WithoutDestination`(routes: `Map<String, Integer>`, destination: `String`): `Map<String, Integer>`

Routing overrides without one destination.

**Rule:** `routes.remove(destination)`

**Verified behaviors:**

- **removes a destination immutably** _[verified]_ — listed examples checked
  - <a id="/functions/WithoutDestination/verify/1/row/1"></a>`(Map<String, Integer> { "SE": 1, "US": 2 }, "SE")` == Map\<String, Integer> { "US": 2 } _[verified]_ — returned a value
- **an absent destination is total** _[verified]_ — listed examples checked
  - `(Map<String, Integer> { "SE": 1 }, "NO")` == Map\<String, Integer> { "SE": 1 } _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 caught by examples

- `routes.remove(destination) -> routes` (occurrence 1) caught by `Examples.CodedDispatch.WithoutDestination` ["removes a destination immutably", row 1](Examples.CodedDispatch.md#/functions/WithoutDestination/verify/1/row/1)

## Verification work

- `Examples.CodedDispatch.IsInternalSwedish` arguments · routine check · reached the input budget. Distinct inputs 18 of 18, checked 18, excluded 0, lost 0. Evaluator calls 18. Evaluator only. Sources Example 2, Boundary 4, Draw 16. Independent draws 1. Generator 5, seed withheld.
- `Examples.CodedDispatch.CountryField` arguments · routine check · reached the input budget. Distinct inputs 18 of 18, checked 18, excluded 0, lost 0. Evaluator calls 18. Evaluator only. Sources Example 1, Boundary 2, Draw 17. Independent draws 1. Generator 5, seed withheld.
- `Examples.CodedDispatch.FinalTag` arguments · routine check · reached the input budget. Distinct inputs 18 of 18, checked 18, excluded 0, lost 0. Evaluator calls 18. Evaluator only. Sources Example 2, Boundary 7, Draw 17. Independent draws 1. Generator 5, seed withheld.
- `Examples.CodedDispatch.UniqueTags` arguments · routine check · reached the input budget. Distinct inputs 18 of 18, checked 18, excluded 0, lost 0. Evaluator calls 18. Evaluator only. Sources Example 1, Boundary 7, Draw 17. Independent draws 1. Generator 5, seed withheld.
- `Examples.CodedDispatch.AllTags` arguments · routine check · reached the input budget. Distinct inputs 18 of 18, checked 18, excluded 0, lost 0. Evaluator calls 18. Evaluator only. Sources Example 1, Boundary 16, Draw 1. Independent draws 1. Generator 5, seed withheld.
- `Examples.CodedDispatch.WithoutDestination` arguments · routine check · reached the input budget. Distinct inputs 18 of 18, checked 18, excluded 0, lost 0. Evaluator calls 18. Evaluator only. Sources Example 2, Boundary 11, Draw 6. Independent draws 1. Generator 5, seed withheld.
- Exploration · questions 6, failures 0, unresolved 6.
- Inputs from the budget 108. Evaluator calls 108, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** no branch outcomes to cover · CC 6

**Mutation:** 8 changes · 8 caught by examples

## Trust

No trust entries.

