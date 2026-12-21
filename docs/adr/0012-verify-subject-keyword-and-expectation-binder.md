---
status: accepted
date: 2026-07-15
---

# ADR-0012. A verification must say what it observes

A row can check one call against an expected result.
A law such as commutativity needs to compare two calls to the same function.
Repeating the calculation in the expectation would test the author's transcription of the rule.

A function row starts with its arguments. Reserve [`it`](../language-reference.md#612-the-it-subject-adr-0012) for references to the subject within an expectation or law.
The first parentheses then have one meaning even with a single argument.
A transition row names its command because a block can contain several commands.

## Give each assertion a purpose

A Boolean [law](../language-reference.md#698-laws-assert) has no implicit call that can silently narrow its domain.
Require an application of the subject itself. A helper alone can hide a law unrelated to the rule.
Reject empty expectations and direct comparisons of the same call with itself on the same inputs.
These checks catch mistakes visible in the source. They cannot establish that every predicate can fail.

In a [result pattern](../language-reference.md#63-pattern-matching-in-verifications), a colon associates an expectation with one field.
A bare predicate can relate several fields. For a scalar, `value` gives the predicate the same subject name as an alias check. [ADR-0087](0087-a-payload-holds-pattern-items.md) applies the same distinction to payloads.

## Keep the invocation context

A deadline check can compare February with January if the expected call silently reverts to a default clock.
Calls in the expectation inherit the subject's capabilities.
An explicit label changes one value without coupling the row to the order of the capability list ([ADR-0011](0011-capabilities-required-host-supplied.md)).
