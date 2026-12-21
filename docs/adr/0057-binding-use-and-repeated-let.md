---
status: accepted
date: 2026-12-16
---

# ADR-0057. Distinguish an unused name from a misspelled case

A lowercase name in a pattern binds a value ([ADR-0040](0040-one-pattern-grammar-read-by-case.md)).
A typo for a case can therefore turn one arm into a match for every input.
An unused parameter, on the other hand, can be part of a required signature.

Treat an unread binding where a case could stand as a possible error in the decision.
A handling arm needs special care. A name can accept all successes, while a wildcard can also accept rejections.
A suggestion must preserve that distinction, every existing read and coverage of the other cases.

## Which reads count

A read confined to unreachable code or another unused calculation gives no evidence that the author needs the value.
But a calculation can still reject, emit an event or encounter a defect.
Removing it can change the first observable result ([ADR-0072](0072-operands-run-once-in-source-order.md)).
A verification that names a parameter also says nothing about whether the implementation uses it.

Let the author mark an intentionally unused name with an underscore.
Forbid a `let` that reuses an in-scope name because subsequent reads would silently change meaning.
See [binding diagnostics](../language-reference.md#31514-every-binding-is-read).
