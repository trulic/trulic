---
status: accepted
date: 2026-12-28
---

# ADR-0118. Check affected examples quickly from the CLI

An author who changes one threshold or helper wants immediate feedback on the examples that the edit affects, without waiting for proofs, exploration, mutation analysis, and documentation rendering.
Overloading `trulic compile` with a partial mode would give the [gate command](../../CONTEXT.md#compiler-and-runtime) two meanings and let a pipeline skip verification by accident ([ADR-0016](0016-verification-channels-not-dotnet-build.md)).
Running only a text search or a file diff would miss callers across module and project boundaries.

Add a top-level `trulic check` command as a non-gate CLI feedback surface on top of the [shared verification runtime](0002-unified-verification-runtime.md).
Keep `trulic compile` as the one full build and gate.

## Selection, reuse, and widening

`trulic check` checks parse and semantic errors and runs only concrete `verify` examples (`--errors-only` stops after analysis).
Pure rules execute through the [Core-IR evaluator](0049-core-ir-evaluator.md), lowering only the modules that the selected rows reach; rules that depend on `extern` implementations or that the evaluator refuses fall back to compiled execution over their minimal import closure.

To target edits across separate CLI invocations, `trulic check` keeps a hash-keyed snapshot under `.trulic/check-cache/` keyed by toolchain version, runtime globalization, project configuration, host `impl` file stamps, per-file content hashes, the files that decisions cite, declaration Logic Hashes, and per-row hashes ([ADR-0004](0004-live-verification-lsp-integration.md)).
`trulic compile` seeds this snapshot after a build so an edit right after a full build is immediately warm, while `trulic compile` never reads the snapshot.

- When no file, configuration, or host `impl` file changed since a clean complete snapshot and each file that a decision cites is still there, `trulic check` serves current cached results directly.
- When a subset of files changed in a single-project build with no pending warnings and no module rename, `trulic check` analyzes only the modules linked to the edited files and leaves untouched modules outside the selection. An import links two modules. So does a [decision](0117-business-decisions.md) that one module defines and the other names, because a decision needs no import.
- When the snapshot is missing, unreadable, partial, or invalidated by a toolchain, globalization, configuration, host `impl`, or structural change, an affected run widens to all own examples and states why.
- A narrow named run (`trulic check <target>`) updates only its freshly executed entries in the snapshot and clears the file-hash fast path when files differ, so an unrelated edit or failure always remains visible to both a later `trulic check` and `trulic compile`.

Every run reports its selected scope, one dependency path per affected rule, fresh results, reused results, unselected rules, and omitted checks, and leaves source files, `docs/generated/`, and `mutation-baseline.json` untouched. With `--explain`, it also lists each selected example's reuse or invalidation reason.

## Rejected alternatives

- **Add a partial flag to `trulic compile`:** rejected because a single command with gate and non-gate modes invites misconfigured pipelines ([ADR-0016](0016-verification-channels-not-dotnet-build.md)).
- **Nest under `trulic compile check`:** rejected because frequent edit-check loops benefit from a short top-level verb alongside `trulic compile`, `trulic compare`, `trulic release`, and `trulic explain`.
- **Use `git diff` to find edited rules:** rejected because it fails outside Git repositories, misses untracked or already-committed edits, and cannot derive semantic dependency paths or per-row hashes.

## Constraints and boundaries

- This record depends on the [Logic Hash](../language-reference.md#67-logic-hash) and per-row hash capturing every semantic dependency of an example.
- Compact structured JSON diagnostics and repeat-command generation remain in `#2114`.
- Persistent cross-call verification sessions were evaluated and declined in `#2116`.
- Optional time limits remain in `#2108`.
