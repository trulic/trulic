---
status: accepted
date: 2026-12-08
---

# ADR-0047. Use a small solver for frequent checks and retain Z3

Many checks need only Boolean reasoning, linear arithmetic or equality between field projections.
For a small query, native construction and a trip to a worker can cost more than the decision.
Other checks require sequences, quantifiers or an actual proof log.

Represent a query once and try the internal solver only within its supported fragment and budget.
Route the rest to Z3 workers ([ADR-0002](0002-unified-verification-runtime.md)).
Keep requests for proof artifacts with the engine that produces them ([ADR-0035](0035-opt-in-z3-proof-artifacts.md)).
The choice of solver cannot change what an author must establish.

A second solver adds another opportunity for a false result.
Validate each candidate model against the original assertions.
A model check alone cannot catch a wrong conclusion that no model exists.
Compare internal answers with Z3 in differential checks and retain the [runtime cross-check](../language-reference.md#697-the-run-checks-z3s-answer).
These checks address different failure modes and cannot establish the correctness of every future query.
