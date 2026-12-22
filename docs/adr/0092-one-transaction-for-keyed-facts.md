---
status: accepted
date: 2026-12-22
---

# ADR-0092. Deliver keyed facts in one transaction

A payment can name one of several orders. An example that directs the payment to an order can pass even when production selects the wrong one.
The [flow](../language-reference.md#keyed-facts-and-transactions) must make that choice in both runs ([#1580](https://github.com/trulic/trulic/issues/1580)).

Each project owns its queue. A reference cannot change an assembly that another project already built.
The project that declares a union must therefore establish its event contract before another project can emit it.

Each machine owns its changes and refusals. The fact arrow that accepts a change can emit its consequences.
A separate rule that sends a command would have to repeat the conditions for that change.
The complete identity gives each recipient one address. A search on a different field could match several instances.
Only an explicit arrow for absence can create an instance or decide that delivery needs none.
This distinguishes a cancellation before shipment from a payment for an unknown order.

We assume one host can supply a consistent snapshot and commit every affected instance and outgoing event together.
The domain decides the order of delivery. The host owns storage, concurrency control and the atomic commit.
A separate commit after each step could leave a payment captured after an order refused it.
A cycle can exhaust the delivery limit. The host then has no batch to commit.
Replay must rebuild local state without another delivery.

A [history](0091-verify-histories.md) exercises the same transaction. It demonstrates one example.
A process record that writes each status could bypass the machines' own rules.
A future proof across machines must cover the same deliveries and refusals.
External services cannot share this assumption about a single commit. Retries and compensation remain separate ([#20](https://github.com/trulic/trulic/issues/20)).
