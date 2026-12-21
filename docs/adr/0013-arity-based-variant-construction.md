---
status: accepted
date: 2026-07-15
---

# ADR-0013. Name the fields of a multi-field variant

An order identifier and a customer identifier can share a type.
A positional constructor would accept them in reverse order. A positional pattern could make the same mistake on the way out.

Require field names when a [variant](../language-reference.md#351-variant-construction-and-patterns-adr-0013) carries two or more fields.
With one field there is no pair to swap, so the shorter form remains useful.
The extra names matter especially in a rejection, where a caller needs to know which value exceeded which limit.

Use the same field syntax as a record. [ADR-0040](0040-one-pattern-grammar-read-by-case.md) explains how a pattern distinguishes a case from a new name.
Labels on a function call serve a different purpose ([ADR-0083](0083-bind-call-arguments-by-name.md)).
