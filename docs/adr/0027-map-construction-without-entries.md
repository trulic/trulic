---
status: accepted
date: 2026-08-14
---

# ADR-0027. Let a rule construct a map in source

A rule that groups items needs an empty accumulator and a way to supply entries.
If only the host could construct a map, a pure rule would have to ask the host to prepare part of its result.

Use the [typed constructor](../language-reference.md#3157-map-literals) for empty and populated maps.
The type distinguishes a key expression from the name of a record field.
A special factory would introduce another syntax for explicit type arguments.

Expose keys and values in the same ascending key order.
Hash order could change the result of a fold across runs.
The order places a constraint on key types ([ADR-0036](0036-orderable-values-for-maps-and-sort.md)).
An entry as a single value would also need a representation for the pair and rules for how authors use it.
