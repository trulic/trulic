---
status: accepted
date: 2026-12-30
---

# ADR-0130. Share a union’s transition graph

A returned item and a return slip can follow the same lifecycle. Only the item knows the price.
A separate graph for each record would let their deadlines drift apart.
A single record for both would require the slip to carry data it does not need.

Let each record [extend the union’s graph](../language-reference.md#361-declarative-state-transitions-transitions-block) independently.
The union owns the allowed changes. The record owns the checks and updates that need its fields.
A caller can change only the record it supplies, so a less restrictive slip cannot authorize a refund on the item.
This preserves [control of the whole value](0053-domain-governance-explicit-restoration-and-living-docs.md).

This assumes the records can change independently. A change to the graph affects every record that uses it.
If two records must change together, a shared graph alone cannot enforce that requirement.
