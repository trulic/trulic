---
status: accepted
date: 2026-07-15
---

# ADR-0015. Keep business policy in domain patterns

A refund can be negative even when a price cannot.
A single standard money type would force both domains to share a choice about signs, currencies and allocation of remainders.

Distribute [domain patterns](../language-reference.md#104-domain-patterns-patterns) as source the adopter owns.
The checks, examples and claims travel with the rule, so each project can verify its own choices.
The cost is that copies can diverge. Projects that must exchange one type need a shared definition.

Reserve the standard library for primitives an author cannot express in Trulic and the types their signatures require ([ADR-0001](0001-extern-restricted-to-extern-modules.md)).
A fix to a shared implementation can then reach all adopters without a patch to every copy.
