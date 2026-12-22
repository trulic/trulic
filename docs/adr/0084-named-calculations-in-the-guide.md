---
status: accepted
date: 2026-12-20
---

# ADR-0084. Show named calculations before the result

An author who names the amount due should still see the fee decision and its examples in the guide.
Substitution would erase that name and could display the same calculation twice even though the rule runs it once.

Keep the final decision and its evidence together.
List simple prior calculations in source order.
If a step can reject, emit an event or introduce a separate decision, show the body only when [source disclosure](0094-guide-disclosure.md) permits it.
A sequence of unconditional calculations would misrepresent that control flow.

A protected argument can pass through several names.
Follow the dependencies in both directions under the [disclosure rules](../language-reference.md#96-generated-documentation-governance-406).
A comparison inside an earlier calculation can also change the result.
The guide cannot assume that a mutation affected the final condition.
