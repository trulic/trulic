---
status: accepted
date: 2026-06-13
---

# ADR-0007. Exclude floating point from domain values

A proof over real numbers cannot account for floating-point rounding, infinities or the equality rules of NaN.
A conversion from a host floating-point value to an exact number would hide where precision was lost.

Require the host to choose how an approximate measurement becomes a domain input.
Read JSON numbers without a floating-point intermediate.
Keep [arithmetic and settlement](../language-reference.md#48-arithmetic-division-and-rounding) exact until the rule explicitly selects a representation ([ADR-0044](0044-exact-rational-arithmetic.md)).
This costs an adapter for approximate inputs, but keeps that policy visible to the application.
