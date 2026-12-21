---
status: accepted
date: 2026-09-03
---

# ADR-0032. Order text by Unicode code point

A supplementary character occupies two UTF-16 code units.
Its first unit can precede a character with a lower code point.
Consequently a sort on raw host units can disagree with the characters a Trulic rule sees.

Use [code-point order](../language-reference.md#312-string-semantics) for comparisons, aliases, map keys and ordinary sorts.
It uses the same unit as text length and iteration.
An unpaired surrogate retains its own value. A shared high surrogate alone cannot establish that two characters match.

This choice costs extra work where an ordinal host comparison would suffice.
It gives no language-specific alphabet order. That requires an explicit collation ([ADR-0034](0034-collation-is-a-capability.md)).
