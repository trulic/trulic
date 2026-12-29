---
status: accepted
date: 2026-12-29
---

# ADR-0123. Ask about an input independently of its result

Two payment policies agree on the examples but disagree on an overpayment (#1821).
A reviewer needs to recognize the same case after the rule changes.
A line number moves with the examples. A key that includes the result loses the link exactly when the result changes.

Identify the case by the qualified rule, its overload and the complete inputs.
Include every field of the initial state. Two orders can share an identity and owe different amounts.
Keep the comparison location and replay result with the revision that produced them.
The guide can then show the result offline. A tool can also ask the question without the result.

The build can supply an input but has no authority to choose the expected answer.
A generated expectation would accept the current rule by construction.
Keep [generated questions](../language-reference.md#generated-questions) outside the decision log and verification results.
An explicit example answers its own question even when it fails. The failure then shows the disagreement.
A requirement for [approval](0119-review-business-decisions.md) would ask for the same answer twice.

Vary one argument per rule. Group examples by the other inputs so that a new answer cannot start a search on a different argument.
Reserve the limited places before removing answered cases. This can leave fewer questions on the page.
It lets a reviewer resolve one case without a different case immediately taking its place.
This assumes a short list for review is more useful than a search for every difference.
