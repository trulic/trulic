---
status: accepted
date: 2026-12-20
---

# ADR-0082. Call declared functions by name

An import should not make a helper look like an operation every integer supplies.
Use `Clamp(raw, lo, hi)` or a qualified name for a declared function.
Reserve member notation for built-in operations and fields.
This distinction applies to Trulic source. It does not change the .NET methods.

A mechanical rewrite based only on the last name could mistake a built-in member for a helper.
Resolve the declaration under the import rules first ([ADR-0070](0070-an-import-reaches-only-what-it-lists.md)).
Keep the first argument first so the first failure stays the same ([ADR-0072](0072-operands-run-once-in-source-order.md)).

A transition can read fields of its host without having the whole host as a value.
When a call requires that value, the author must decide which inputs the helper actually needs.
