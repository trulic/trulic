---
status: accepted
date: 2026-08-14
---

# ADR-0028. Prove collection operations only where the model preserves their meaning

A proof about a slice needs the order and length of a list.
An opaque value loses both. A sequence model gives `take` and `drop` a direct interpretation.

Other operations need different evidence.
A total function from keys to values cannot by itself enumerate the finite keys of a map.
A recursive definition of reversal on an arbitrary sequence can leave the solver unable to decide the claim.
An abstract function for case mapping also lacks the tables that determine which strings share a key.

Keep these [proof limits](../language-reference.md#692-discharge) explicit.
A deliberate refusal lets the sampler try where it can ([ADR-0065](0065-evidence-for-each-sampled-assertion.md)).
A solver that returns an inconclusive answer leaves the claim unverified.
Support for execution alone cannot justify a proof.
