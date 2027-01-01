---
status: accepted
date: 2027-01-01
---

# ADR-0139. Keep absence and order explicit in collection and text operations

A rule can lose an invoice line if it pairs two lists only up to the shorter
length. A host parser can change an amount if it rounds to fit a decimal.
Both errors leave a value that looks valid (#2236).

Use an option when a result can be absent. Reserve the empty list for a
successful operation with no items. A range takes a count like repetition
so a rule can ask for one number per line. Reject a range that exceeds
the [limit](../language-reference.md#312-collection-operations-multi-paradigm) before allocation.
The limit assumes business rules need bounded batches. Revisit it if
ordinary workloads need larger batches and the host can budget for them.

A selector names the result of each pair. A map already gives its callback
a key and a value together. Give that pair a name so a helper can accept it.
Keep the existing host pair and leave `Entry` available for domain types.
Neither use requires general tuple syntax. The host must check both fields
even when an entry sits inside another container.

Grouping uses [map key order](0036-orderable-values-for-maps-and-sort.md).
Keep input order within each group so a rule can still select its first line.
Search counts the same code points as text length. Exact parsing accepts
one spelling convention independent of the host locale. A rule that accepts
other formats must say how to interpret them.

Execution alone supplies no proof of ordering, bounds or exactness.
Keep [the proof boundary](0028-list-sequence-sort-and-its-refusal-boundary.md)
until the model preserves these results, including the absent cases.
