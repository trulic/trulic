---
status: proposed
date: 2026-12-20
---

# Show named calculations before the result

## Context

A name for the amount due made the guide show the source of a fee rule (#1678).
The reader lost the decision table and the links from each result to its examples.

## Decision

Keep the result and its outcome identities. Give the rule an optional list of calculations in source order.
Show the written name, any type annotation and the expression for each calculation.
This assumes each step computes a value before the rule reaches a single result or decision.
Keep the whole body as source if a step can reject or emit, contains a separate decision or needs a statement block.

A protected input can reach a pattern through several names.
A name can also supply a protected argument or field.
Follow these dependencies in both directions under [the disclosure rules](../language-reference.md#96-generated-documentation-governance-406).

## Alternatives

- Substitute each expression at its uses. This loses the names and can show a calculation twice when the function runs it once.
- Give the sequence a new rule kind. A reader must then unwrap it to find the decision and its evidence.

## Consequences

The rule keeps one address for search and its examples keep their verdicts.
A step can contain a comparison, so the guide cannot assume a changed comparison belongs to the final condition.
A protected comparison can hide earlier calculations because they can state the protected value.
