---
status: accepted
date: 2026-12-17
---

# ADR-0062. Derive both sides of a condition from the rule

A fee description can stay unchanged when an author replaces `>` with `>=`.
A reader still needs to know which price applies at exactly 20.

Keep the expression and the identities of both outcomes.
Derive labels only from a disclosed comparison that identifies its parameter and literal, or from a Boolean test.
A second parse of formatted text or a guess from a parameter name could invent a unit or contradict the rule.
Keep an unsupported expression intact.

This assumes that the two labels cover all possibilities.
For numbers that requires a total order. A type with missing or unordered values would require a new rule for the complement.
The [guide](../language-reference.md#225-what-the-rendered-pages-add) keeps each explanation separate from the evidence behind it.
