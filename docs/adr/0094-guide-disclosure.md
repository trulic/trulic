---
status: accepted
date: 2026-12-22
---

# ADR-0094. Separate source access from protection of a rule

A business reader needs to see a refund limit. A fraud team may need to keep its threshold confidential.
Both teams need the verdicts from the same build (#2025).

Use [one guide](0068-one-guide.md). Make source access an explicit choice for each build.
A workspace can narrow a member’s choice. A developer who requests more code cannot override a member’s explicit limit.
This assumes a team reviews the guide before publication. A separate public format could suggest that all business logic was safe to share.

Use the [position of a tag](../language-reference.md#96-generated-documentation-governance-406) to identify what the author protects.
A new modifier would duplicate the team’s vocabulary for protected data.
A redacting tag on a shape or an entity protects the value of each field. An author who tags the whole type expects no less than a tag on every field gives.
A number that a claim or a row compares with a protected value states that value. Hide the number and keep the name, because the name tells the reader what the comparison is about.
Hide every literal of the inputs there, and every value that shares an expression with the protected one, such as the `1` of `Pin + 1`. To keep the harmless ones, the guide would have to prove that they do not give the protected value.
A rule with public inputs and results can still have a confidential implementation.
Even examples can identify its threshold, so retain counts by result and omit the details.

Keep callers and helpers readable. Automatic protection in both directions could hide the whole call graph.
Withhold direct quotes from protected runs and access to files that could disclose a protected neighbour.
Authors must protect sensitive helpers and review what readers can infer from public examples.
