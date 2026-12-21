---
status: accepted
date: 2026-12-20
---

# ADR-0080. A row checks what it says it compares

An invoice can keep its identity after payment.
An expected invoice that states both its identifier and payment status can therefore look like a check on both while equality compares only the identifier.

Keep the same equality in examples and production ([ADR-0021](0021-sameness-is-entity-identity.md)).
Reject a field in an expected entity value when the comparison would ignore it, including inside another value.
Let the author choose a [pattern](../language-reference.md#63-pattern-matching-in-verifications) to inspect that field.
An automatic change to a pattern could strengthen the assertion and change the verdict.

## Other observations

Reserve `is` for patterns. A success row can also specify the events it expects.
An explicit empty event list checks that no event occurred. An omitted list checks nothing about events.
The guide can name the paths a row checks without exposing their values ([ADR-0087](0087-a-payload-holds-pattern-items.md)).

A runtime example observes values. Static tag analysis describes which tags can flow on possible paths.
A possible path cannot establish that a tag reached a particular result in a run.
Keep that judgment in the return contract ([ADR-0066](0066-tag-arguments-and-redaction.md)).
