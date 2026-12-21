---
status: accepted
date: 2026-12-15
---

# ADR-0053. Separate creation, changes and restoration

A new order may have to start as a draft. A saved order can already be paid.
Letting ordinary construction accept either state would let a caller skip the payment rule.
Forcing every restored order through creation would reject valid history.

## Control the whole value

Enforce the declared entry into a [state machine](../language-reference.md#361-declarative-state-transitions-transitions-block).
An edit to another field can change the meaning of the state.
Require an authorized transition even when it leaves the state unchanged.
An ordinary host record copy could bypass the transition without a constructor check.

For a record with checks alone, validate the entire update at once.
A sequence of individual writes can expose an invalid intermediate value or reject a valid combined change.

## Make restoration explicit

Use a separate restorer for persisted data.
It can bypass the initial state requirement but must preserve structural checks and invariants.
Keep that authority local to the operation. Ambient permission could accidentally admit a new request as historical data.
An unfinished form still goes through creation when the host completes it ([ADR-0052](0052-alias-default-guards-input-wire-casing-and-json-alignment.md)).

## Keep examples separate

A demonstration can start from an assumed state. That gives production code no authority to create it.
Keep example values out of production and distinguish an assumed state from a demonstrated one in the guide.
One row can exercise a shared arrow without demonstrating every source state ([ADR-0061](0061-evidence-for-documented-examples.md)).
