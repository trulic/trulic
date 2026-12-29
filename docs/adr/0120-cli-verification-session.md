---
status: accepted
date: 2026-12-29
---

# ADR-0120. Reuse a verification session across CLI calls

Separate invocations of `trulic check` pay cold runtime startup and JIT compilation on every edit, even when [focused selection](0118-focused-cli-checks.md) runs only a few examples.
Reading only an on-disk snapshot avoids redundant verification, but cold startup still adds hundreds of milliseconds per pure edit and over a second when `extern` code invokes C# compilation.
At the same time, reusing state across CLI calls must never mix two worktrees, leak unsaved editor buffers, hide a newer failure behind a stale verdict, or weaken the [authoritative full build](0002-unified-verification-runtime.md).

## Decision

Auto-start one local same-user background verification session per toolchain build and runtime globalization mode when `trulic check` runs.

- **Fast client dispatch:** `trulic check` connects directly to the local session (Unix domain socket on macOS and Linux, same-user named pipe on Windows) before loading the full CLI command graph or compiler assemblies. A single-instance daemon lock prevents duplicate daemons on concurrent cold starts and protects the active socket from removal during a previous daemon's shutdown drain. When the session cannot start or connect, or when GitHub Actions annotations (`GITHUB_ACTIONS=true`) are active, `trulic check` falls back directly to in-process execution with the same verdict.
- **Per-root isolation:** Inside the session, every project or workspace root keeps its own isolated state keyed by its canonical folder path, never by module name alone. Two worktrees with identical module names never share parsed sources, snapshots, or verdicts. The CLI session always reads files from disk and stays separate from the language server, so unsaved editor text never enters CLI results.
- **Monotonic commits and cancellation:** Each project session assigns a monotonic generation to every request. If an older in-flight request finishes after a newer request has committed results for changed files, or after the project is evicted, the older commit is discarded in both memory and `.trulic/check-cache/snapshot.json`. Concurrent requests on identical disk inputs merge non-conflicting entries regardless of completion order. Client cancellation or disconnection cancels the in-flight verification promptly without disturbing other clients, and exits the daemon if a non-cooperative `extern` call ignores cancellation past a short grace period.
- **Reuse and invalidation explanations:** `trulic check --explain` lists which examples the session reused and which it recomputed, distinguishing a changed [Logic Hash](../language-reference.md#67-logic-hash), an edited example, changed settings, a new toolchain, a missing result, a forced fresh run (`--fresh`), and an unknown reason when earlier inputs are unavailable. Protected values and labels for `@Secret` or redacting-tag rules stay out of explanations.
- **Lifecycle and memory:** Idle project roots evict automatically and the session compacts memory and exits after an idle timeout. Authors inspect or stop the session with `trulic session status` and `trulic session stop` (`--all` stops the background process across all roots), force recomputation with `trulic check --fresh`, and bypass the session with `trulic check --no-session` or `TRULIC_NO_SESSION=1`.
- **Full build unchanged:** `trulic compile` runs directly in its own process as the authoritative gate and still seeds `.trulic/check-cache/snapshot.json` on disk; the session validates snapshot bytes on each call so `trulic check` immediately picks up compile-seeded results.

## Rejected alternatives

- **One background process per worktree:** rejected because opening several worktrees multiplies idle memory and pays a cold runtime start per worktree, while canonical-root partitioning inside one per-toolchain process provides full data isolation at 1× idle memory.
- **Opt-in session startup only (`trulic session start`):** rejected because everyday `trulic check` loops stay slow unless authors remember an extra setup command.
- **Route `trulic compile` through the check session:** rejected because full builds retain large compilation graphs, exploration buffers, and native solver workers in memory and serve as the isolated CI gate ([ADR-0002](0002-unified-verification-runtime.md)).
- **Trust file modification times instead of content hashes:** rejected because coarse filesystem timestamps and same-length rewrites can miss rapid edits or external snapshot updates.

## Consequences and constraints

- Warm `trulic check` runs drop from ~541 ms to ~46 ms wall-clock on single-file pure edits (11.9× faster), from ~127 ms to ~39 ms on unchanged runs (3.3× faster), and from ~1,039 ms to ~59 ms on `extern` host edits (17.7× faster), with single-digit millisecond server-side execution.
- This record depends on the local socket or pipe directory being user-private and on the toolchain endpoint fingerprint changing whenever any shipped toolchain assembly changes.
- Reopen this decision if `trulic` ships as a native AOT binary where cold client startup approaches single-digit milliseconds or if `trulic compile` later requires an opt-in warm build server.
