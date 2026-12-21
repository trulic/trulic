---
status: accepted
date: 2026-12-18
---

# ADR-0067. Apply one minimum verification standard to every module

A caller can import a fee rule without access to the build settings that produced its verdict.
If one project could waive the rush fee example, an identical rule could pass there and fail elsewhere.

Keep the [minimum evidence obligations](../language-reference.md#661-contract-verification-obligations) independent of local policy.
A project can ask for more. It cannot waive a required row, a live outcome or a surviving mutation.
A confirmed defect or a proven empty assertion also stops the build.
Separate assurance levels would require a rule for every import between levels.

A failed or unverified row cannot judge a change to the rule ([ADR-0019](0019-mutation-analysis-native-model.md)).
Omitting that row would measure a different contract.
Skip that declaration's measurement and fail the build even when `verify.failOn` is empty.
Preserve results for other declarations.

An uncovered outcome still fails the build when other variants can run.
Record which edits the missing evidence excludes and replace any stale measurement with the current result.
The editor cannot reconstruct the build's outcome analysis from live rows alone ([ADR-0046](0046-live-editor-mutation-evidence.md)).
