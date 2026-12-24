---
status: accepted
date: 2026-10-24
---

# ADR-0040. Read pattern names the same way at every depth

A misplaced binding can turn a test for a specific state into an arm that accepts every state.
If the meaning of a name depended on visible cases, a new import could change the decision.

Use [one grammar for patterns](../language-reference.md#476-predicate-patterns-in-match).
A PascalCase name identifies a case. A lowercase name binds a value.
The distinction applies in a field, in a positional payload and at the head of an arm.
Thus `Some(Draft)` requires a particular case and `Some(d)` captures the value.
The subject determines which cases the position admits ([ADR-0030](0030-a-call-head-is-a-spelling-not-a-call.md)).

A pattern binds a name once.
`(Some(x), Some(x))` looks like a test for two equal values, so it cannot stand for the last of them.
A guard states that test: `(Some(x), Some(y)) when x == y`.

This constrains the names authors can give parameters and locals.
It also lets an arm name a type case and bind the matched value side by side.
A rename must avoid capture. [ADR-0057](0057-binding-use-and-repeated-let.md) covers a binding that may be a misspelled case.
