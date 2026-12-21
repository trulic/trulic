---
status: accepted
date: 2026-12-17
---

# ADR-0061. Attach evidence to the exact example that ran

One failed example can make a whole block fail. A sibling can still pass.
Two rules can share a label. A comment can move a row without a change to the [Logic Hash](../language-reference.md#67-logic-hash).

Match each result to the declaration, entry and position in the same revision of the verification inputs.
Check each workspace member before combining its pages.
If the revision is absent or ambiguous, withhold the evidence and keep the build verdict visible.
A reusable proof alone cannot identify the current line.

A trace can contain calls from the inputs, the subject and the expectation.
Report the subject's result only when the trace identifies it.
A written expectation cannot establish what ran, and diagnostic text can contain protected values.
These limits can leave a row with an assertion and verdict but no displayed return value.

Two [command overloads](../language-reference.md#361-declarative-state-transitions-transitions-block) can have identical arrows and different checks.
Give each signature its own column and evidence.
A column per name hides which overload lacks an example.
Use parameter types to distinguish overloads because a parameter rename or a change in declaration order leaves the call intact.
Keep creation distinct because its caller supplies no state.
