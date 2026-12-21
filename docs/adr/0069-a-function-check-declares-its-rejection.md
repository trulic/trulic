---
status: accepted
date: 2026-12-18
---

# ADR-0069. Declare the rejections of function checks

A caller can supply a value that violates a function's check.
If the check throws while the signature promises a plain result, neither the host nor the caller's proof can account for the refusal.

Include each function check in the [closed rejection set](../../CONTEXT.md#validity-and-rejection).
Treat the rejection like an explicit `reject`. The caller must handle it or carry it in its own contract.
Inferring the contract from the checks would let a new check silently change every caller's obligations.

A restriction intrinsic to the input can instead belong to a constrained alias ([ADR-0041](0041-a-landing-is-a-call-that-can-reject.md)).
That choice moves the responsibility to the point of construction.
A callback that cannot propagate a rejection still has to respect its own boundary ([ADR-0060](0060-lambda-parameter-lists-and-block-bodies.md)).
