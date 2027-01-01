---
status: accepted
date: 2027-01-01
---

# ADR-0140. Give a set the same order as map keys

A second grant of a permission does not change access. A list can count
that grant twice. A hash set removes duplicates, but two hosts can report
the same permissions in a different order. A rule that selects the first
missing permission needs one answer on both hosts.

Use the [order for map keys](0036-orderable-values-for-maps-and-sort.md)
to identify equal elements and to enumerate a set. Require the element
type in the literal so that the empty set and each element have the same
type information. The rule, the host and the JSON form share that order.
See [§3.9 of the language reference](../language-reference.md#39-generic-types).

This choice excludes values that have no order. A change to field or
variant order can change which element comes first. The choice depends
on comparison and equality agreeing for every type that permits an order.

The host bounds the number of elements. That fact lets a proof use
the bounds of `Length`. It cannot establish which elements a set holds.
Keep the [proof boundary](0028-list-sequence-sort-and-its-refusal-boundary.md)
for set literals, membership, set operations and enumeration until the
model can preserve both equality and order.
