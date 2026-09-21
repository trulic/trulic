---
status: accepted
date: 2026-09-21
---

# Maps and sort use one recursive orderability rule

`Map<K, V>` stores entries in ascending key order, and `sort` orders selector
results. Both operations accepted types that the runtime could not compare.
A shape or union then failed only when two values reached the comparer.

## Decision

Module analysis owns one recursive orderability rule. A map key and a sort key
must satisfy that rule. TRULIC2125 reports the first unsupported leaf and its
field or variant path.

A runtime scalar is orderable when its emitted type implements `IComparable`,
except `Bytes`. `Locale`, `DayOfWeek`, `Zone`, `CalendarDuration`, `Collation`,
and `ExternFault` are explicitly not orderable. Containers, entities, and
traits are not orderable.

A shape orders fields lexicographically in declaration order. A union orders
variants in declaration order, then orders payload fields lexicographically.
Each field and payload comparison calls `TrulicOrdering`, so `String` keeps the
code-point order from ADR-0032. Reordering fields or variants changes the
observable order.

Generated shapes and unions implement `IComparable<T>` so a generic type such
as `Box<T>` can become orderable at a concrete use such as `Box<Integer>`.
The interface provides runtime availability. Analysis decides semantic
eligibility at each instantiated ordering position. Thus `Box<List<Integer>>`
is refused even though its generated class carries the interface. A bare type
parameter is refused because Trulic has no generic constraint system.

The generated implementation is explicit and uses the qualified host
interface, so a source field or union variant named `CompareTo` remains valid.

Relational source operators remain scalar-only. TRULIC2126 refuses a shape,
union, entity, trait, or container operand. Generated shapes and unions expose
no relational operators. This boundary keeps aggregate order out of the SMT
model while maps and sort can use it internally.

An explicit `Map<K, V> { ... }` constructor parses each key as an expression.
The constructor type removes the ambiguity with a shape field assignment.

## Consequences

Map iteration stays deterministic. Shape and union keys work in literals,
`set`, folds, and sort selectors. Unsupported positions fail during analysis
instead of throwing from the host comparer.

The runtime keeps a constraint on `TrulicSortBy` as a leak guard. `TrulicMap`
keeps its existing unconstrained host ABI because host code can declare maps
before inserting values, and Trulic analysis governs source key positions.
