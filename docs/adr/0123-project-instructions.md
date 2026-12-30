---
status: accepted
date: 2026-12-29
---

# ADR-0123. Preview project instructions before an edit

An agent without a skill needs the commands of the installed release and a reason to question an expected result.
The project may already have instructions that the team maintains ([#2117](https://github.com/trulic/trulic/issues/2117)).

Make [project instructions](../guide/getting-started/README.md#project-instructions-for-coding-agents) an explicit choice.
The author chooses the file and reviews the exact block. Apply the [preview token principle](0120-preview-release-migrations.md)
so that an edit between preview and confirmation requires a fresh decision.
Automatic setup would change how agents work in projects that only requested a domain library.
Text for the author to paste would leave each team to detect duplicates and remove the right lines.

Assume that the team can reserve one marked block for the CLI.
Only the exact block from this release permits automatic removal. A local edit or an older block can require manual reconciliation.
Keep policy and expected results outside the block. The agent can change a rule and its examples together,
so a successful build alone cannot establish that the agent preserved the policy.
