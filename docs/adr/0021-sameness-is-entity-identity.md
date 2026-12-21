---
status: accepted
date: 2026-08-13
---

# ADR-0021. An entity's identity determines sameness

A customer can change address and remain the same customer.
Reference identity would lose that fact after a reload. Structural equality would lose it after an edit.

Let the domain declare which fields identify an [entity](../language-reference.md#37-entities-identity-bearing-records).
Those values can appear in a failure report and a proof can compare them without a model of host memory.
Apply the same equality inside a composite.

An identity comparison cannot tell whether the customer's address changed.
A row that needs that guarantee must check the field directly ([ADR-0080](0080-a-row-checks-what-it-compares.md)).
Use a shape when all fields determine equality.
