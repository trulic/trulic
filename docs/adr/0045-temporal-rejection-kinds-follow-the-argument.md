---
status: accepted
date: 2026-12-01
---

# ADR-0045. Let the argument determine possible time rejections

A shift by one calendar day cannot ask for a missing day of the month.
UTC has no daylight-saving gap or overlap.
A rejection contract that included those cases would oblige an author to demonstrate an impossible outcome ([ADR-0010](0010-witness-first-rejection-completeness.md)).

Use the [constructor rules](../language-reference.md#31-primitives) to remove impossible cases before verification.
An immutable local can preserve that information.
A general parameter conveys less, and the rules of a named zone can change with the bundled data ([ADR-0029](0029-replace-the-time-model-with-instant-and-zone.md)).

A solver cannot decide the signature because the host build also needs it and runs no solver.
A fallback chosen by the author would imply a business choice where the input already settles the question.
