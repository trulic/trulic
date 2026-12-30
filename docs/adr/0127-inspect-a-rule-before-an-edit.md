---
status: accepted
date: 2026-12-29
---

# ADR-0127. Inspect a rule before an edit

An author can change the payment check before the next build ([#2113](https://github.com/trulic/trulic/issues/2113)).
An old guide can still show a result for the previous check.
A new run can execute host code and change files in the project.

Read the current contract, direct callers and authored expectations from the same analysis that supplies the guide.
Use the [rule identity](0124-trace-calls-from-managed-assemblies.md) for each view.
A short name can select a rule only when one target matches.
Keep a question, a replay, an expectation and its approval separate. A replay cannot supply the author's answer.

Use [a local JSON guide](../guide/tooling/README.md#inspect-one-rule-before-an-edit) for results and review status.
Assume the author trusts the local build output. Check its revision against all the build inputs.
An approval, a cited file or access to the source can change without a new library.
Include these inputs in a separate digest. The library stamp still describes only the library.
Check the page and its anchor before a link goes to the reader.

A workspace edit can hide results for an unchanged member. This costs a fresh build for the workspace.
Revisit the scope if the guide can certify all inputs of one rule independently.
