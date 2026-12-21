---
status: accepted
date: 2026-12-20
---

# ADR-0087. Check fields inside event and rejection payloads

A payment event can identify the right invoice and still report the wrong payment status.
Equality of the invoice checks its identity ([ADR-0021](0021-sameness-is-entity-identity.md)).
The author needs a way to ask about the status directly.

Use the same pattern items inside [rejections](../language-reference.md#613-rejection-expectations) and [events](../language-reference.md#75-verification-syntax) as in a result pattern.
A field path such as `Bill.Paid: false` checks that field explicitly.
A plain field value still uses declared equality.
Expanding every expected value into individual fields would silently change what a row asserts ([ADR-0080](0080-a-row-checks-what-it-compares.md)).

Check the case before its payload and preserve the count and order of events.
A predicate must read the payload it claims to check.
Use the same disclosure rules for a protected field in a result, event or rejection.
A separate payload grammar would force authors to learn two ways to express the same expectation.
