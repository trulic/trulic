---
status: accepted
date: 2026-10-27
---

# ADR-0041. Treat entry into a constrained alias as a call that can reject

A wire identifier can be invalid whether the author constructs it explicitly or returns a base value to an alias slot.
An implicit conversion that throws would hide a possible business refusal from the caller.

Give each [landing](../../CONTEXT.md#validity-and-rejection) the same checks.
A function can carry the rejection in its contract. A `match` on explicit construction can handle it locally.
Elsewhere the author must establish that construction succeeds ([ADR-0042](0042-an-unproven-landing-does-not-build.md)).
A lambda has no channel for a rejection to leave the surrounding function.

## Name the rejection

An inline rejection belongs to the alias. Its message explains the check and can change independently of the rejection's identity.
Requiring a separate error declaration for every alias would add a second place to maintain a single rule.
Naming the alias alone in a function contract would silently widen that contract with each new check.

Allow a [closed set of rejections](../language-reference.md#33-constrained-aliases-validated-types) from several owners.
A caller can propagate only the kinds its own contract covers.
The same identity lets a host inspect the result of `Create` and lets an example supply a witness ([ADR-0010](0010-witness-first-rejection-completeness.md)).
