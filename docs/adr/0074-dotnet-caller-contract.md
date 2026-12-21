---
status: accepted
date: 2026-12-18
---

# ADR-0074. Check that a .NET caller supplied a value

A host can zero a struct without a constructor.
An untouched array slot could otherwise look like a successful parse or a domain rejection.
Reserve the uninitialized state for absence of an outcome.
A sentinel payload cannot do this because zero can itself be a valid success or error.

An incomplete form can have no errors. Partial validation can also report errors before it has a value.
Only a complete parse establishes success ([ADR-0052](0052-alias-default-guards-input-wire-casing-and-json-alignment.md)).

## Check representation before the rule

A .NET signature cannot exclude every null reference or undeclared enum value.
A check on field access would miss ignored fields and could let an earlier rejection hide a host defect.
A new business rejection would make callers handle a value Trulic cannot express.

Check the representation at the [typed boundary](../language-reference.md#46-typed-net-calls) before domain predicates run.
A separate traversal can cost time, but preserves the first declared rejection for valid representations.
For replay the boundary is one step. A scan of the whole stream would read past a rejection.
This assumes immutable values and stable host properties.
