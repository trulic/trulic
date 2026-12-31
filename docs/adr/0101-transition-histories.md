---
status: accepted
date: 2026-12-23
---

# ADR-0101. Start each history at a legal entry

Two draft orders can have different totals. The same payment can succeed on one and fail on the other.
An earlier rejection can also matter to a claim about a history.

Start each [history](../language-reference.md#6105-explore-transition-histories) at its entry in each engine.
Carry the actual state forward after success. Keep the prior state after rejection.
A search that starts directly at a desired status could report a failure that no legal command can reach.
A cache keyed by status could lose a failure even if both entries were legal.

This decision assumes that short histories can expose useful defects at an acceptable cost.
Bound both the number of histories and their depth. Show repeated work in the step count.
Longer routes can still fail. [ADR-0132](0132-search-every-state-of-a-machine.md) searches the states of a machine without this bound.
It reuses a state only when every field agrees, and it still replays each history that it reports from the entry.
