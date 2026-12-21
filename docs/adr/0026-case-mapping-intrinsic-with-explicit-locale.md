---
status: accepted
date: 2026-08-14
---

# ADR-0026. Make the locale an explicit input to case mapping

A rule that groups names can get a different key on a machine with a different default locale.
Require an explicit locale for [case mapping](../language-reference.md#312-string-semantics).
A named choice is ordinary data, so a pure rule can use it without access to ambient state.

Make the operation a built-in member.
An extern would introduce a possible host fault for every key and force a collection operation to handle that fault.

The host tables already supply Unicode normalization.
A separate case-fold table would add another version of Unicode data to maintain without making both operations independent of the host.
State the limits of case mapping explicitly. For example, it does not merge `ß` with `ss`.
Case-insensitive equality uses the invariant mapping. Linguistic order has a different dependency ([ADR-0034](0034-collation-is-a-capability.md)).
