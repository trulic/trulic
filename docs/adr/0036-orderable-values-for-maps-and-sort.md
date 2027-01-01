---
status: accepted
date: 2026-09-21
---

# ADR-0036. Check orderability before a map or sort needs a comparison

A map with one key can appear to work until the second key requires a comparison.
A nested field can cause the same failure even when its outer shape has a host comparer.

Use one recursive [orderability rule](../../CONTEXT.md#compiler-and-runtime) for set elements, map keys and the keys of `sort` and `groupBy`.
Check the concrete type arguments at the use site.
A generic wrapper can admit both an orderable integer and a list that lacks an order.
Report the field or variant that prevents comparison.

Declaration order gives shapes and unions a deterministic order without a separate comparator language.
A change to field or variant order can therefore change observable results.
The ability to order keys does not grant aggregate relational operators in source.
That would require a corresponding model in proofs.
