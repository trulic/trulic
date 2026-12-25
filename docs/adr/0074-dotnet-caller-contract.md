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

## Refuse a missing event where the host builds the outcome

A host can build a [`DomainOutcome`](../language-reference.md#76-events-in-generated-c) itself, in a test or an adapter.
Its constructor refuses a null list of intents and a null entry, as the other runtime collections do.

`Events` selects the intents that are events, so it would skip a null entry and the host would lose that event without an error.
A null list would fail later, at the first read of `Events`, under a parameter name the host never wrote.
To read a null list as an empty one would hide the same mistake and claim that the rule produced nothing.

A null `Result` stays valid because a permitted absence has no state to return.
Generated code always supplies the list, so only a host that ignores the nullable annotations sees the refusal.
