---
status: accepted
date: 2026-05-28
---

# ADR-0004. Keep verification responsive as the author edits

An edit to one rule should not have to wait for an unrelated proof.
The editor shares the build's verification semantics ([ADR-0002](0002-unified-verification-runtime.md)) and controls when each check runs.
It uses the text already open in the editor. A fresh read from disk could verify an earlier rule.

## Independent edits

Group modules that depend on each other through imports, in either direction.
A separate session for each file would lose cross-module calls.
A single session for the entire workspace would let one long proof block unrelated edits.
An import edit can merge or split these groups.

Reuse work only while its dependencies still match.
A file timestamp misses edits in a helper. A workspace revision cancels useful work after unrelated changes.
Use the transitive [Logic Hash](../language-reference.md#67-logic-hash) to target work and cancel stale checks.
Wait for admitted work to finish before releasing shared resources.
[ADR-0049](0049-core-ir-evaluator.md) explains when the editor can run rows without a compilation.

## Worker pool

Reserve capacity for edits. Each native solver can use substantial memory, especially on a cold start.
A single bounded pool avoids nested parallelism and lets short checks share idle capacity.
The build can use more processors because it prioritizes throughput.
The [verification settings](../language-reference.md#693-four-state-outcome) let the host limit concurrency.

## Results in the editor

Use standard diagnostics for failures so that any language client can show them.
Inline marks also need to distinguish a pending check from a refusal and a successful result.
An unknown state must never look successful. Show a diff only when two distinct values are available for disclosure ([ADR-0077](0077-a-protected-decision-protects-the-inputs-of-its-function.md)).
