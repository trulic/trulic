---
status: accepted
date: 2026-12-18
---

# ADR-0077. Protect inputs that could reveal a private decision

A condition such as `n == Pin() + 5` can reveal a protected value through a suggested input.
Even if the result contains no private data, an input that selects the branch tells the reader the PIN.
An input just outside a boundary can expose it too.

Protect the evidence of a function whose decision reads a protected value, including through a local name.
Extend the protection to callers.
Keep failure counts and locations, but withhold revealing inputs in diagnostics, reports, the guide and suggested edits.
A reproducible sample can identify the input by its position, so withhold that position too.
The text of the decision states what the protected value is compared with, so a hint, a mutation edit and the guide of a failed build hide it where the guide of a build that passes does.
Check cached suggestions against the current disclosure rules.

This can hide useful inputs for unrelated outcomes of the same function.
A narrower choice would need evidence that the protected decision cannot influence each disclosed input.
Changing the propagation rules instead would also change which domain contracts pass ([ADR-0066](0066-tag-arguments-and-redaction.md)).

Local mutation evidence and baselines can still contain raw inputs.
Treat those records with the same care as the source.
See [disclosure in generated documentation](../language-reference.md#96-generated-documentation-governance-406).
