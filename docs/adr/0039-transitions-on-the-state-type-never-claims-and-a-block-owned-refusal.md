---
status: accepted
date: 2026-10-22
---

# ADR-0039. Put transitions and refusals on the state they govern

A single status can have a lifecycle without a record around it.
A record can also have other fields that must change with the status.
Put the [transitions](../language-reference.md#361-declarative-state-transitions-transitions-block) on the union itself or on the record that owns the state field.
This keeps the allowed changes with the values they protect ([ADR-0053](0053-domain-governance-explicit-restoration-and-living-docs.md)).

## Who owns a refusal

A payment command can be unavailable in the current state even when every business check passes.
Adding a synthetic case to the author's error type would change every exhaustive match over that error.
The transitions block owns `NotAllowed`. It carries a domain rejection separately when an applicable rule refuses the command.
The host can tell which happened without a new error declaration for every machine.

## What the graph establishes

A missing direct arrow and the absence of any route are different claims.
A rule that forbids a direct return to draft can still allow a return through review.
Let the author state either `never` or `never ever` and treat a contradiction of either as an error.
Report the route for an indirect contradiction.

Infer terminal states from the graph.
A state with no exit can be the intended end of a lifecycle.
Only the domain can say which routes must be impossible.
