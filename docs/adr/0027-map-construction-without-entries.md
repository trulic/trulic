---
status: accepted
date: 2026-08-14
amended: 2026-09-03
---

# Construct maps in source and read them in key order

An empty `Map<K, V> { }` already worked as the initial value for a `fold`.
The missing operations were a populated map literal and a way to read back
the keys and values. Without them, a rule could not express common grouping
operations using the collection operations in §3.13.

## Decision

`Map<K, V> { … }` constructs an empty or populated map. `Keys` and `Values`
each return a list in ascending key order. The order follows the key type.
For strings, ADR-0032 specifies Unicode code point order.

## Why the constructor block, and not `Map.Empty<K, V>()`

Explicit generic arguments do not parse at a call site. `Parser.Expressions`
commits generic-argument speculation only when a constructor block follows.
Without a `{`, the `<` rewinds to a comparison — deliberately, per #512, so
`Max2(Total < Cap, Reserve > D)` keeps parsing.

`Type<Arg> { … }` is therefore the one production where generic arguments
already commit. An empty map seeds a `fold`. A populated map literal uses the same syntax.

A constructor field has a name, but a map entry has a key expression.
The parser and formatter must preserve that expression. The same constructor
syntax handles an empty map and a populated one without changing how the
parser distinguishes a comparison from a generic type.

## Why the map has no `entries` member

An entry pairs a key with a value. Trulic has no tuple type to represent
that pair. `Keys` and `Values` each return a list of an existing type.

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

- The proof tier refuses `Keys` and `Values`. See ADR-0028.
