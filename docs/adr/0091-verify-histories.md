---
status: accepted
date: 2026-12-21
---

# ADR-0091. Carry state through a concrete history

An order can ship after payment. A separate example that starts with a paid order cannot tell us whether payment produced that order.
A nested call also loses the point where a rejection was expected ([#1574](https://github.com/trulic/trulic/issues/1574)).

Keep a [history](../language-reference.md#361-declarative-state-transitions-transitions-block) on the machine that owns the first step.
Let the author distinguish changes from observations. A query can return the same type as the machine, so its return type cannot decide which state to keep.
Carry the actual state. A partial expectation can omit fields that later steps need.
A rejected operation supplies no replacement. A rejected creation leaves no instance to continue with.

Each step needs independent [evidence](0061-evidence-for-documented-examples.md).
The verifier can reconstruct a step from earlier changes because the machine is deterministic under the supplied capabilities.
This costs more for long histories. It lets a mutation change the state that later assertions observe without credit for repeated setup.
An input or expectation that depends on the edited rule can compromise all later observations of that state.
A query leaves the state alone, so its expectation cannot compromise later steps.

A passed history demonstrates one route. It gives no proof over all reachable states.
