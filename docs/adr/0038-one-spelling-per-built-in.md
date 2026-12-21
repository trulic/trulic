---
status: accepted
date: 2026-10-22
---

# ADR-0038. Give each built-in type one spelling

A second name for the same number invites an author to infer a second arithmetic contract.
Several widths would also require rules for promotion, literal ranges and conversion inside collections.
A host implementation detail could then decide which operations a domain rule permits.

Use `Integer` for a whole number ([ADR-0008](0008-bounded-runtime-integers-unbounded-verification.md)).
Express a narrower business range with a check. A host adapter can select a storage width after validation.
Separate exact fractional arithmetic from bounded storage ([ADR-0044](0044-exact-rational-arithmetic.md)).

Choose names that state a domain meaning even when .NET uses a different name.
For example, `LocalDateTime` makes the absence of a zone visible ([ADR-0029](0029-replace-the-time-model-with-instant-and-zone.md)).
Diagnose a [foreign spelling](../../CONTEXT.md#flagged-ambiguities) in a type position and suggest the Trulic name.
Reserving every foreign name everywhere would also take useful identifiers away from authors.
