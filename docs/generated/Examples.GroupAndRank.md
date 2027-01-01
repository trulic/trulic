# Module: Examples.GroupAndRank

[Source file](../../examples/GroupAndRank.trulic)

_Project: `examples`_

## Rationale

> A group-and-rank rule: sum a measure per key, drop the rows that do not
> count, rank the result, and keep the top few.
> 
> This shape was inexpressible before #729. Grouping needs a map to fold
> into, ranking needs a descending order that a negated key cannot give a
> String, and a top-N cut needs a bounded truncation. Each of the three was
> missing, so the whole class of rule was out of reach rather than merely
> awkward.
> 
> The rule is ported from a .NET rule set, where the grouping key was folded
> with a culture-sensitive ToLower. Here the locale is named, so the merge
> means the same thing on every machine.

## Scenarios

- carries its media and impressions · `Row` · verified
- two spellings of one channel share a key · `GroupingKey` · verified
- a zero-impression row does not count · `Counts` · verified
- the placeholder does not count, whatever its case · `Counts` · verified
- an ordinary row counts · `Counts` · verified
- an absent key totals zero · `TotalFor` · verified
- a present key reads its total · `TotalFor` · verified
- adds to the key's running total · `Accumulate` · verified
- sums the two spellings into one entry · `Totals` · verified
- drops the rows that do not count · `Totals` · verified
- ranks descending and cuts to the top n · `TopMedia` · verified
- a cut past the end keeps everything · `TopMedia` · verified
- a cut at zero keeps nothing · `TopMedia` · verified

**Evidence in this build** · source `71198ecc769f`

- **Build:** passed
- **Examples:** 14 passed ([Row](Examples.GroupAndRank.md#/declarations/function/526f77) 1, [GroupingKey](Examples.GroupAndRank.md#/declarations/function/47726f7570696e674b6579) 2, [Counts](Examples.GroupAndRank.md#/declarations/function/436f756e7473) 3, [TotalFor](Examples.GroupAndRank.md#/declarations/function/546f74616c466f72) 2, [Accumulate](Examples.GroupAndRank.md#/declarations/function/416363756d756c617465) 1, [Totals](Examples.GroupAndRank.md#/declarations/function/546f74616c73) 2, [TopMedia](Examples.GroupAndRank.md#/declarations/function/546f704d65646961) 3)
- **Claims about all inputs:** none
- **Outcomes:** 2 of 2 with passing evidence (2 by examples: [TotalFor](Examples.GroupAndRank.md#/declarations/function/546f74616c466f72) 2)
- **Would we notice a change?** [4 changes](Examples.GroupAndRank.md#/evidence) · 4 detected
- **Assumptions and limits:** none listed in the trust report

## Functions

<a id="/declarations/function/526f77"></a>

### `pure Row`(media: `String`, impressions: `Integer`): [MediaImpression](Examples.GroupAndRank.md#/declarations/shape/4d65646961496d7072657373696f6e)

A row, built from the two fields the ranking reads. Keeps the verify rows
below short enough to read as claims rather than as construction.

**Rule:** `MediaImpression { Media: media, Impressions: impressions, Clicks: 0 }`

**Verified behaviors:**

- **carries its media and impressions** _[verified]_ — listed examples checked
  - `("svd.se", 10)` == MediaImpression { Media: "svd.se", Impressions: 10, Clicks: 0 } _[verified]_ — returned a value
    - checks `result.Media`, `result.Impressions`, `result.Clicks`

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** No changes tested

<a id="/declarations/function/47726f7570696e674b6579"></a>

### `pure GroupingKey`(row: [MediaImpression](Examples.GroupAndRank.md#/declarations/shape/4d65646961496d7072657373696f6e)): `String`

The grouping key: the media name, case-folded under an explicit locale so
two spellings of one channel merge.

The fold is INSIDE the rule because it IS the key. A host cannot pre-fold
it without already knowing how the rule groups.

**Rule:** `row.Media.toLower(Locale.Invariant)`

**Called by Trulic functions:** [Examples.GroupAndRank.Accumulate](Examples.GroupAndRank.md#/declarations/function/416363756d756c617465), [Examples.GroupAndRank.Counts](Examples.GroupAndRank.md#/declarations/function/436f756e7473)

**Verified behaviors:**

- **two spellings of one channel share a key** _[verified]_ — listed examples checked
  - `Row("Aftonbladet.se", 1)` == "aftonbladet.se" — inferred: `Row("Aftonbladet.se", 1): MediaImpression` _[verified]_ — returned a value
  - `Row("AFTONBLADET.SE", 1)` == "aftonbladet.se" — inferred: `Row("AFTONBLADET.SE", 1): MediaImpression` _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** No changes tested

<a id="/declarations/function/436f756e7473"></a>

### `pure Counts`(row: [MediaImpression](Examples.GroupAndRank.md#/declarations/shape/4d65646961496d7072657373696f6e)): `Boolean`

Whether a row counts toward the ranking: it must carry impressions, and it
must not be the placeholder.

**Rule:** `row.Impressions > 0 && GroupingKey(row) != Placeholder`

**Calls:** [Examples.GroupAndRank.GroupingKey](Examples.GroupAndRank.md#/declarations/function/47726f7570696e674b6579)

**Called by Trulic functions:** [Examples.GroupAndRank.Totals](Examples.GroupAndRank.md#/declarations/function/546f74616c73)

**Reads constants:** [Examples.GroupAndRank.Placeholder](Examples.GroupAndRank.md#/declarations/const/506c616365686f6c646572) = `"long tail"`

**Verified behaviors:**

- **a zero-impression row does not count** _[verified]_ — listed examples checked
  - <a id="/functions/Counts/verify/1/row/1"></a>`Row("expressen.se", 0)` == false — inferred: `Row("expressen.se", 0): MediaImpression` _[verified]_ — returned a value
- **the placeholder does not count, whatever its case** _[verified]_ — listed examples checked
  - <a id="/functions/Counts/verify/2/row/1"></a>`Row("Long Tail", 90)` == false — inferred: `Row("Long Tail", 90): MediaImpression` _[verified]_ — returned a value
- **an ordinary row counts** _[verified]_ — listed examples checked
  - <a id="/functions/Counts/verify/3/row/1"></a>`Row("expressen.se", 90)` == true — inferred: `Row("expressen.se", 90): MediaImpression` _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 3 changes · 3 caught by examples

- `&& -> ||` (occurrence 1) caught by `Examples.GroupAndRank.Counts` ["a zero-impression row does not count", row 1](Examples.GroupAndRank.md#/functions/Counts/verify/1/row/1), `Examples.GroupAndRank.Counts` ["the placeholder does not count, whatever its case", row 1](Examples.GroupAndRank.md#/functions/Counts/verify/2/row/1), `Examples.GroupAndRank.Totals` ["drops the rows that do not count", row 1](Examples.GroupAndRank.md#/functions/Totals/verify/2/row/1)
- `> -> >=` (occurrence 1) caught by `Examples.GroupAndRank.Counts` ["a zero-impression row does not count", row 1](Examples.GroupAndRank.md#/functions/Counts/verify/1/row/1), `Examples.GroupAndRank.Totals` ["drops the rows that do not count", row 1](Examples.GroupAndRank.md#/functions/Totals/verify/2/row/1)
- `!= -> ==` (occurrence 1) caught by `Examples.GroupAndRank.Counts` ["an ordinary row counts", row 1](Examples.GroupAndRank.md#/functions/Counts/verify/3/row/1), `Examples.GroupAndRank.Counts` ["the placeholder does not count, whatever its case", row 1](Examples.GroupAndRank.md#/functions/Counts/verify/2/row/1), `Examples.GroupAndRank.TopMedia` ["a cut past the end keeps everything", row 1](Examples.GroupAndRank.md#/functions/TopMedia/verify/2/row/1), `Examples.GroupAndRank.TopMedia` ["ranks descending and cuts to the top n", row 1](Examples.GroupAndRank.md#/functions/TopMedia/verify/1/row/1), `Examples.GroupAndRank.Totals` ["drops the rows that do not count", row 1](Examples.GroupAndRank.md#/functions/Totals/verify/2/row/1), `Examples.GroupAndRank.Totals` ["sums the two spellings into one entry", row 1](Examples.GroupAndRank.md#/functions/Totals/verify/1/row/1)

<a id="/declarations/function/546f74616c466f72"></a>

### `pure TotalFor`(totals: `Map<String, Rational>`, key: `String`): `Rational`

A key's running total, or zero when the key is not yet present.

`get` returns an `Option`, consumed by `match` (§3.9.6).

**Rule:** cases of `totals.get(key)`

| case | result | shown by |
|---|---|---|
| `Some(total)` | `total` | ["adds to the key's running total", row 1](Examples.GroupAndRank.md#/functions/Accumulate/verify/1/row/1), ["ranks descending and cuts to the top n", row 1](Examples.GroupAndRank.md#/functions/TopMedia/verify/1/row/1), ["a present key reads its total", row 1](Examples.GroupAndRank.md#/functions/TotalFor/verify/2/row/1), ["sums the two spellings into one entry", row 1](Examples.GroupAndRank.md#/functions/Totals/verify/1/row/1) |
| `None` | `0` | ["a cut at zero keeps nothing", row 1](Examples.GroupAndRank.md#/functions/TopMedia/verify/3/row/1), ["a cut past the end keeps everything", row 1](Examples.GroupAndRank.md#/functions/TopMedia/verify/2/row/1), ["ranks descending and cuts to the top n", row 1](Examples.GroupAndRank.md#/functions/TopMedia/verify/1/row/1), ["an absent key totals zero", row 1](Examples.GroupAndRank.md#/functions/TotalFor/verify/1/row/1), ["sums the two spellings into one entry", row 1](Examples.GroupAndRank.md#/functions/Totals/verify/1/row/1) |

**Called by Trulic functions:** [Examples.GroupAndRank.Accumulate](Examples.GroupAndRank.md#/declarations/function/416363756d756c617465), [Examples.GroupAndRank.TopMedia](Examples.GroupAndRank.md#/declarations/function/546f704d65646961)

**Verified behaviors:**

- **an absent key totals zero** _[verified]_ — listed examples checked
  - <a id="/functions/TotalFor/verify/1/row/1"></a>`(Map<String, Rational> {}, "a")` == 0 _[verified]_ — returned a value
- **a present key reads its total** _[verified]_ — listed examples checked
  - <a id="/functions/TotalFor/verify/2/row/1"></a>`(Map<String, Rational> { "a": 7 }, "a")` == 7 _[verified]_ — returned a value

**Evidence:** 2 outcomes · 2 by rows · CC 2

**Mutation:** No changes tested

<a id="/declarations/function/416363756d756c617465"></a>

### `pure Accumulate`(acc: `Map<String, Rational>`, row: [MediaImpression](Examples.GroupAndRank.md#/declarations/shape/4d65646961496d7072657373696f6e)): `Map<String, Rational>`

One row folded into the running totals. The totals are Rational because an
Integer total can overflow after enough large rows.

**Rule:** `acc.set(GroupingKey(row), TotalFor(acc, GroupingKey(row)) + row.Impressions)`

**Calls:** [Examples.GroupAndRank.GroupingKey](Examples.GroupAndRank.md#/declarations/function/47726f7570696e674b6579), [Examples.GroupAndRank.TotalFor](Examples.GroupAndRank.md#/declarations/function/546f74616c466f72)

**Called by Trulic functions:** [Examples.GroupAndRank.Totals](Examples.GroupAndRank.md#/declarations/function/546f74616c73)

**Verified behaviors:**

- **adds to the key's running total** _[verified]_ — listed examples checked
  - <a id="/functions/Accumulate/verify/1/row/1"></a>`(Map<String, Rational> { "a": 1 }, Row("A", 4))` == Map\<String, Rational> { "a": 5 } — inferred: `Row("A", 4): MediaImpression` _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** 1 change · 1 caught by examples

- `+ -> -` (occurrence 1) caught by `Examples.GroupAndRank.Accumulate` ["adds to the key's running total", row 1](Examples.GroupAndRank.md#/functions/Accumulate/verify/1/row/1), `Examples.GroupAndRank.TopMedia` ["ranks descending and cuts to the top n", row 1](Examples.GroupAndRank.md#/functions/TopMedia/verify/1/row/1), `Examples.GroupAndRank.Totals` ["sums the two spellings into one entry", row 1](Examples.GroupAndRank.md#/functions/Totals/verify/1/row/1)

<a id="/declarations/function/546f74616c73"></a>

### `pure Totals`(rows: List\<[MediaImpression](Examples.GroupAndRank.md#/declarations/shape/4d65646961496d7072657373696f6e)\>): `Map<String, Rational>`

Impressions summed per grouping key.

The fold seeds an empty map and reads it back through `keys`. `entries` is
absent because an entry is a key beside a value and Trulic has no tuple
type, so the two projections are read separately and stay aligned by
sharing one key order.

**Calculations**

- `counting` = `rows.filter(r => Counts(r))`

**Rule:** `counting.fold(Map<String, Rational> { }, (acc, r) => Accumulate(acc, r))`

**Calls:** [Examples.GroupAndRank.Accumulate](Examples.GroupAndRank.md#/declarations/function/416363756d756c617465), [Examples.GroupAndRank.Counts](Examples.GroupAndRank.md#/declarations/function/436f756e7473)

**Called by Trulic functions:** [Examples.GroupAndRank.TopMedia](Examples.GroupAndRank.md#/declarations/function/546f704d65646961)

**Verified behaviors:**

- **sums the two spellings into one entry** _[verified]_ — listed examples checked
  - <a id="/functions/Totals/verify/1/row/1"></a>`[Row("Aftonbladet.se", 40), Row("AFTONBLADET.SE", 60)]` == Map\<String, Rational> { "aftonbladet.se": 100 } — inferred: `[Row("Aftonbladet.se", 40), Row("AFTONBLADET.SE", 60)]: List<MediaImpression>` _[verified]_ — returned a value
- **drops the rows that do not count** _[verified]_ — listed examples checked
  - <a id="/functions/Totals/verify/2/row/1"></a>`[Row("expressen.se", 0), Row("long tail", 500)]` == Map\<String, Rational> {} — inferred: `[Row("expressen.se", 0), Row("long tail", 500)]: List<MediaImpression>` _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** No changes tested

<a id="/declarations/function/546f704d65646961"></a>

### `pure TopMedia`(rows: List\<[MediaImpression](Examples.GroupAndRank.md#/declarations/shape/4d65646961496d7072657373696f6e)\>, n: `Integer`): `List<String>`

The top `n` media keys by impressions, best first.

`sort` is ascending, and `reverse` exists because there is no descending
flag — a negated key would only work for a numeric one. The key here is
`TotalFor`, a Rational. Text order enters through `keys` alone, which is
ascending by code point (§3.1.2) and is what makes a tie between two media
deterministic rather than arbitrary. `take` is total, so a request for more
than there are yields everything rather than a defect.

**Calculations**

- `totals` = `Totals(rows)`

**Rule:** `totals.Keys.sort(k => TotalFor(totals, k)).Reverse.take(n)`

**Calls:** [Examples.GroupAndRank.TotalFor](Examples.GroupAndRank.md#/declarations/function/546f74616c466f72), [Examples.GroupAndRank.Totals](Examples.GroupAndRank.md#/declarations/function/546f74616c73)

**Verified behaviors:**

- **ranks descending and cuts to the top n** _[verified]_ — listed examples checked
  - <a id="/functions/TopMedia/verify/1/row/1"></a>`([Row("sv", 10), Row("Ab", 40), Row("AB", 60), Row("ex", 50)], 2)` == ["ab", "ex"] — inferred: `[Row("sv", 10), Row("Ab", 40), Row("AB", 60), Row("ex", 50)]: List<MediaImpression>` _[verified]_ — returned a value
- **a cut past the end keeps everything** _[verified]_ — listed examples checked
  - <a id="/functions/TopMedia/verify/2/row/1"></a>`([Row("sv", 10)], 99)` == ["sv"] — inferred: `[Row("sv", 10)]: List<MediaImpression>` _[verified]_ — returned a value
- **a cut at zero keeps nothing** _[verified]_ — listed examples checked
  - <a id="/functions/TopMedia/verify/3/row/1"></a>`([Row("sv", 10)], 0)` == [] — inferred: `[Row("sv", 10)]: List<MediaImpression>`, `[]: List<String>` _[verified]_ — returned a value

**Evidence:** no branch outcomes to cover · CC 1

**Mutation:** No changes tested

## Constants

<a id="/declarations/const/506c616365686f6c646572"></a>

### `Placeholder`

The key a reporting feed gives every row it could not attribute. It is
not a media channel, so it never ranks.

**Type:** `String`

**Value:** `"long tail"`

## Shapes

<a id="/declarations/shape/4d65646961496d7072657373696f6e"></a>

### `MediaImpression`

One media channel's measured traffic.

| Field | Type |
|-------|------|
| `Media` | `String` |
| `Impressions` | `Integer` |
| `Clicks` | `Integer` |

## Verification work

- `Examples.GroupAndRank.Row` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 1, Boundary 8, Draw 8. Independent draws 1. Generator 5, seed withheld.
- `Examples.GroupAndRank.GroupingKey` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 2, Trace 1, Boundary 13, Draw 1. Independent draws 1. Generator 5, seed withheld.
- `Examples.GroupAndRank.Counts` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 3, Trace 1, Boundary 12, Draw 1. Independent draws 1. Generator 5, seed withheld.
- `Examples.GroupAndRank.TotalFor` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 2, Trace 1, Boundary 13, Draw 1. Independent draws 1. Generator 5, seed withheld.
- `Examples.GroupAndRank.Accumulate` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 1, Trace 1, Boundary 14, Draw 1. Independent draws 1. Generator 5, seed withheld.
- `Examples.GroupAndRank.Totals` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 2, Trace 1, Boundary 13, Draw 1. Independent draws 1. Generator 5, seed withheld.
- `Examples.GroupAndRank.TopMedia` arguments · routine check · reached the input budget. Distinct inputs 17 of 17, checked 17, excluded 0, lost 0. Evaluator calls 17. Evaluator only. Sources Example 3, Boundary 13, Draw 1. Independent draws 1. Generator 5, seed withheld.
- Exploration · questions 7, failures 0, unresolved 7.
- Inputs from the budget 119. Evaluator calls 119, emitted calls 0, reused observations 0.
- Engine agreements 0, shared defects 0, disagreements 0. Lost inputs 0.

Exploration does not prove a claim. Counts exclude fresh confirmation, reduction and draft comparisons. One input can have several sources.

<a id="/evidence"></a>

## Module evidence

**Evidence:** 2 outcomes · 2 by rows · CC 8

**Mutation:** 4 changes · 4 caught by examples

## Trust

No trust entries.

