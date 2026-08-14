---
status: accepted
date: 2026-08-14
---

# Maps get in-source construction; `entries` waits for a tuple type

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

## Why the constructor block, and not `Map.Empty<K, V>()`

Explicit generic arguments do not parse at a call site. `Parser.Expressions`
commits generic-argument speculation only when a constructor block follows.
Without a `{`, the `<` rewinds to a comparison — deliberately, per #512, so
`Max2(Total < Cap, Reserve > D)` keeps parsing.

`Type<Arg> { … }` is therefore the one production where generic arguments
already commit. The empty form seeds a `fold`. The populated form is the map
literal §A.2 deferred, and it arrives from the same production at no extra
cost. The alternative was to reopen the #512 ambiguity for one seed spelling.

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

`TrulicMap` stores an `ImmutableSortedDictionary` with an ordinal key
comparer, chosen under #431 so iteration is not hash-ordered. Ascending key
order is already true. Promising it in §3.12 pins the representation, and
determinism is the language's central claim. An author will depend on the
order whether or not it is written down.

## Consequences

- §A.2 must be rewritten to defer only `entries`, naming the tuple type as its
  blocker.
- Proofs over `keys` and `values` refuse. See ADR-0022.
