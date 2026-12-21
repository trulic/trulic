---
status: accepted
date: 2026-06-17
---

# ADR-0008. Prove arithmetic over the integers a caller can supply

A proof over all mathematical integers can produce a counterexample that no caller can supply.
A proof that ignores intermediate overflow can also accept a calculation that throws.

Keep `Integer` bounded by its host representation.
Use mathematical integers in proofs, constrain the inputs and require each checked operation to fit ([ADR-0009](0009-defects-throw-verified-means-defect-free.md)).
This preserves linear arithmetic without a bit-level model of every operation.
An unbounded runtime integer would change the storage contract for counts.

An exact destination cannot repair an earlier overflow.
The author chooses [exact arithmetic](../language-reference.md#482-result-type) through the operands ([ADR-0044](0044-exact-rational-arithmetic.md)).
