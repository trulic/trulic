---
status: accepted
date: 2026-12-28
---

# ADR-0116. Keep business answers separate from verification

A rule can pass every example while the team still disputes which orders qualify for a refund.
A comment can record that doubt. It cannot reliably tell the guide which example or branch the question concerns (#1826).

Attach a [business question](../language-reference.md#226-business-decisions) to a complete construct.
Keep an inline question local to its target. Give a reusable decision a name in its defining module.
One decision can govern checks and examples in modules that never call each other.
Resolve names within the project independently of imports so that a shared policy cannot change the call graph.
A citation lets a reader follow the discussion. It adds no target and can point back to the original question.

A team can settle the question without evidence that the implementation matches the answer.
Keep the answer, date and reason together. A team name is optional because an individual can supply the answer.
A change to this record leaves the executable rule and its verification obligations intact.

A public example can share a question with a protected rule. The text of the question can disclose that rule.
Use the strictest protection of all targets and any explicit restriction before a reader sees the record.
This can hide useful context on a public page. Separate records let the author disclose an independent public decision.
