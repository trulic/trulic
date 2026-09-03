---
status: accepted
date: 2026-08-14
amended: 2026-09-03
---

# Maps get in-source construction; `entries` waits for a tuple type

> **Amendment 2026-09-03.** "Why the key order is promised" said the store used
> "an ordinal key comparer", which was true on 2026-08-14 and is not now: #944
> routed every ordering through the runtime seam, and ADR-0032 moved that
> seam's unit to the Unicode code point. The promise itself is unchanged —
> ascending key order, not hash order — and #431 still owns the choice of a
> sorted store. Only the comparer's name and unit moved.

`Map<K, V>` was boundary-supplied and read-only — `get`, `contains`,
`containsKey`. §A.2 deferred literals, constructors and `keys`/`values`/
`entries` to one coherent map story.

The practical effect was stronger than "deferred". A `fold` into a `Map` had no
empty seed, so grouping and per-group aggregation had no expression in the
language at all (#729). §3.13 makes the collection intrinsics the only
iteration, so a missing one has no fallback.

## Decision

`Map<K, V> { … }` constructs a map in source, empty or populated. `.keys` and
`.values` read it back as a `List`, in ascending key order. `entries` does not
land.

**Measured correction.** This ADR was written expecting the empty seed to be
work. It was not: `Map<K, V> { }` already parsed, analysed, emitted and
verified, because a constructor block with no fields is the constructor
production and `new TrulicMap<K, V>()` is a valid empty map. So the gap #729
reported as total — "a `fold` into a `Map` is not expressible, because there is
no empty-map seed" — was narrower than reported at exactly one point.

What was genuinely missing is the POPULATED form and the read-back. A map entry
carries a key EXPRESSION, and a constructor field carries a name; the two are
not one production, so `{ "a": 1 }` failed to parse where `{ }` succeeded.

## Why the constructor block, and not `Map.Empty<K, V>()`

Explicit generic arguments do not parse at a call site. `Parser.Expressions`
commits generic-argument speculation only when a constructor block follows.
Without a `{`, the `<` rewinds to a comparison — deliberately, per #512, so
`Max2(Total < Cap, Reserve > D)` keeps parsing.

`Type<Arg> { … }` is therefore the one production where generic arguments
already commit. The empty form seeds a `fold`, and already did. The populated
form is the map literal §A.2 deferred.

It did **not** arrive from that production free, as this ADR first claimed. A
constructor field is `Identifier: value`; a map entry's key is an expression, so
the entry needed its own slot on the assignment, its own edge on the shared AST
walk, a lookahead that commits on a literal key, and a formatter branch — the
formatter printed an entry as `{ : 2 }` until it learned the key, which deleted
source. The claim that restricting to zero fields would be "extra work that buys
a worse spec sentence" was the wrong way round.

What the production did buy is that the two forms share a syntax, so the seed
and the literal cannot drift apart, and no call-site generic spelling had to
reopen the #512 ambiguity.

This leaves an asymmetry: a list seeds with `List.Repeat(item, 0)`, a map with
a constructor block. Uniformity would mean adding `List<T> { }` too, which is
its own decision.

## Why `entries` does not land

Trulic has no tuple type. §A.3 defers tuple destructuring in `let`, and no pair
type exists elsewhere. An entry is a key beside a value, so `entries` needs a
type the language does not have. `keys` and `values` need none.

`groupBy` was considered instead of map construction and fails on the same
point: a group is a key beside its members.

## Why the key order is promised

`TrulicMap` stores an `ImmutableSortedDictionary`, chosen under #431 so
iteration is not hash-ordered, keyed by the ordering seam `TrulicOrdering`,
which orders a string by code point (ADR-0032). Ascending key order is already
true. Promising it in §3.12 pins the representation, and determinism is the
language's central claim. An author will depend on the order whether or not it
is written down.

## Consequences

- §A.2 must be rewritten to defer only `entries`, naming the tuple type as its
  blocker.
- Proofs over `keys` and `values` refuse. See ADR-0028.
