---
status: accepted
date: 2026-12-16
---

# ADR-0060. Give a lambda one parameter list and one result

A fold needs an accumulator and an element at the same time.
A chain of single-argument lambdas would suggest that the outer call returns a function.
The [collection operation](../language-reference.md#312-collection-operations-multi-paradigm) determines how many arguments the callback receives.

Keep a short expression for a simple calculation.
Allow a block for local names and decisions, with an explicit result on each path ([ADR-0056](0056-statement-and-item-list-separators.md)).
An early return gives the result for that invocation alone.

The operation can invoke the callback many times or never.
It has no contract to propagate a rejection or an event to the caller.
A callback must handle possible rejections locally where permitted.
A checked alias construction still requires the guarantee in [ADR-0042](0042-an-unproven-landing-does-not-build.md).
