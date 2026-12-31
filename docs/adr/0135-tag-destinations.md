---
status: accepted
date: 2026-12-31
---

# ADR-0135. Give tags explicit protection and destinations

A rename of `PII` or `Secret` could expose a value in a trace, a guide or generated C# (#2218).
A warning about a missing tag could disappear when the author added the tag to a prohibited field (#2219).

Give each tag the meaning of its declaration. Supply no default tags.
A built-in name would need a separate decision for each new tag feature.
We assume no production project needs a migration gate. Authors must review existing declarations before they publish a guide.
An unresolved tag must stop the build and keep the affected details private.

Keep disclosure independent of flow, as [ADR-0066](0066-tag-arguments-and-redaction.md) requires.
Require explicit propagation for a [prohibited destination](../language-reference.md#prohibited-destinations).
Reuse `blocks` for destination tags. A capability describes access to an operation and cannot identify the field that receives a value.
A warning cannot enforce a prohibition. Stop the build for a prohibited write or a dependency that Trulic cannot check.
Distinguish these failures so that an author knows whether to change the rule or supply a contract.

Follow explicit data dependencies. A public label can depend on a private condition.
This choice permits disclosure through branch choices. A host must review that risk and test the result contracts it supplies for external calls.
