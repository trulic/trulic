---
status: accepted
date: 2026-12-23
---

# ADR-0102. Check extra inputs on every build

[Five rules overflowed](https://github.com/trulic/trulic/issues/2067) on inputs their examples and claims missed.
A filter limits an assertion. It does not prevent a caller from supplying a value outside that filter.

Run [exploration](../language-reference.md#6101-explore-extra-inputs) by default in the CLI build.
This supersedes [ADR-0097](0097-opt-in-exploration.md).
Check a private rule over its declared domain too. A change to a caller can remove a guard without a change to the rule.
The [fixed seed and project budget](0098-exploration-budget.md) repeat the search for the same project, baseline and toolchain.
An edit elsewhere can reduce a rule’s share and hide a failure. Keep the failing input for [replay](../language-reference.md#6102-replay-a-failure).
We assume authors accept a modest cost on unchanged builds to find defects in the full input domain.
Allow a one-build opt-out to isolate the cost or a failure of this step. Keep [editor exploration](0046-live-editor-mutation-evidence.md#optional-exploration) optional.

The evaluator found the same three overflows as both engines in the earlier courier and arithmetic examples.
On repeat workspace builds it added about two seconds. A comparison with generated C# added about eight.
Use the evaluator locally and compare both engines in CI. A local build can miss an error in generated C#.
Revisit this choice if the cost of the comparison falls.

Require fresh confirmation before a defect or a violated assertion fails the build, even if the project waives ordinary claim failures.
A confirmed contradiction of a proof or disagreement between engines indicates a toolchain error.
Report gaps separately so a missing generator cannot fail a correct rule.
Keep each assertion and engine comparison separate. Agreement earns no proof, outcome or mutation credit.
