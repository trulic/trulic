---
status: accepted
date: 2026-12-01
---

# ADR-0046. Give the editor immediate evidence from mutation rows

A build result can become stale as soon as the author edits a helper.
A complete [mutation analysis](../language-reference.md#612-mutation-analysis) after every edit would compete with proofs and interrupt ordinary feedback.

After an idle interval, limit mutation analysis to the rows for the affected declarations.
Keep that work separate from the proof workers and cancel it on a newer edit.
Use the evaluator where it can reproduce compiled evidence ([ADR-0049](0049-core-ir-evaluator.md)).
Keep live results in memory so an editor session cannot replace the project's build evidence.

## What the editor can say

A change that the rows miss could still fail a universal claim or prove equivalent.
Report only what the rows distinguished.
Reserve the survivor diagnostic for the full build ([ADR-0019](0019-mutation-analysis-native-model.md)).

Prefer a matching build result. Check the declaration, caller evidence, configuration and host implementation before reuse.
A timestamp alone can miss a replacement.
If the build skipped a measurement or the editor cannot run it, disclose that gap.
An old successful result would be especially misleading after a new failure.

## Optional exploration

An author can ask for [exploration in the editor](../language-reference.md#6104-exploration-in-the-editor).
Use the same idle interval and cancellation as the mutation checks.
A small evaluator sample can flag a possible defect while the author edits.
It cannot establish agreement with emitted code. Reserve confirmation and draft selection for the build.
A draft can depend on a caller in another file. Require the whole project revision before an offer, even if an unrelated edit hides a useful draft.
