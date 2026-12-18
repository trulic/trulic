---
status: accepted
date: 2026-12-01
amended: 2026-12-18
---

# Live editor mutation evidence after idle edits

> **Amendment 2026-12-12 (#1649, [ADR-0049](0049-core-ir-evaluator.md)).**
> A pure import closure takes its baseline rows on the Core-IR evaluator
> (`EvaluatedMutationBaseline`): no Roslyn compile and no load context before its variants run,
> and no dependency on the live verification driver. The warm baseline reuse below
> (`IMutationBaselineSource`, `TryAcquireWarmMutationBaselineLease`,
> `DriverPool.TryCaptureMutationBaselineAsync`) is deleted, and so is its bypass for
> `namespace_prefix` projects. A closure with an extern module, and one whose baseline rows the
> evaluator refuses, compiles its baseline in its own load context, as before. The batch record
> says which (`LiveMutationRunRecord.EvaluatedBaseline`, `BaselineModules`, `BaselineRefusal`).
> A run over an evaluated baseline reads `.trulic/mutation-cache/` but writes nothing to it
> (`MutationRunOptions.CacheReadOnly`), so the shared cache below holds only outcomes whose
> scope emitted C# checked.

> **Amendment 2026-12-18 (#1552).** The build can measure variants when a live outcome lacks evidence.
> The editor cannot infer excluded outcomes from its rows alone. Compare the source inputs to the build measurement, including caller logic and rows.
> A skipped check replaces the previous build result. Only a queued live check can say `mutation pending`.
> See [mutation analysis](../language-reference.md#612-mutation-analysis).

## Context

After an edit to executable logic or a `verify` block, the editor's hover line showed `mutation pending` (or omitted mutation status) until the next `trulic compile`, while live gutter decorations and Test Explorer already showed passing rows. Running `trulic compile` solely to learn whether rows still pin the edited logic costs a full build (109 s cold on the root system, [ADR-0037](0037-mutation-variants-share-one-load-and-a-cache.md)). Green rows beside stale mutation status read as protected when they may no longer distinguish a boundary edit.

Earlier policy kept mutation strictly in `trulic compile`:

- Issue #777 recommended keeping mutation out of the LSP due to build latency, tier ambiguity, and accepted-debt UI complexity.
- [ADR-0019](0019-mutation-analysis-native-model.md) stated two editor-only sentences: *"The existing editor hover shows the same mutation vocabulary; no new editor feature is required"* and *"The editor reads the last build's source-pinned result and offers a distinguishing row as a quick fix after the row passes the original and fails the variant."*

Three changes invalidate those objections:

1. **Latency.** [ADR-0037](0037-mutation-variants-share-one-load-and-a-cache.md) added scoped compilation, shared-assembly variant batching, and `.trulic/mutation-cache/`. Reusing the warm `IncrementalDriver` removes the second baseline compile for pure scopes.
2. **Tier honesty.** Naming the editor tier explicitly (`mutation current (rows only): …` and `not told apart by rows`) and letting matching build results outrank live results prevents partial-tier evidence from masquerading as a full build verdict.
3. **Retired debt ledger.** #1285 retired human acceptance keys (`Accepted`, `Reason`) and baseline schemas 0.1–0.3, removing the accepted-debt ledger complexity that #777 debated.

## Decision

The language server runs rows-only live mutation checks in memory after an idle delay following workspace changes (#1463).

- **Rows-only tier in the editor.** Live checks run `MutationRunner` with `IncludeProofTier = false` and `CheckEquivalence = false`. Unseparated variants read as `not told apart by rows`, never as survivors or proved equivalents. Live runs never publish `TRULIC3017`, never offer the **Add verify row** quick fix, never alter `vscode-extension/`, and never write `.trulic/mutation-results.json` or `mutation-baseline.json`. Only `trulic compile` runs proof and equivalence tiers, enforces `TRULIC3017`, and updates persisted build artifacts.
- **Hover `Status:` line and precedence.** Hover renders build or live mutation evidence through the dogfooded policy module `src/Trulic.Lsp/MutationFeedbackPolicy.trulic` (`ResolveFeedback`, `DecideAdmission`, `SchedulingLane`, `IsFreshPublish`). When `.trulic/mutation-results.json` has a current build entry matching the declaration's Logic Hash and source inputs to the rows hash, build evidence outranks live evidence and renders unchanged. When a build is actively measuring the declaration (`.trulic/mutation-progress.json`), `mutation measuring now` outranks live states. Otherwise hover shows exactly one of four live states: `mutation pending`, `mutation checking (rows only)`, `mutation current (rows only): …`, or `mutation unavailable (<reason>)`.
- **Explicit unavailability — never clean when unavailable.** Declarations with no workspace root (`no workspace root`), folder-derived module names (`folder-derived module names`, configured via `module_names: folders`), effective errors in their undirected import closure (`errors in import closure`), failing own verify rows (`own verify rows do not pass`), or an exhausted live check retry (`live check failed`) report `mutation unavailable (<reason>)` and never display a verdict mix or silently drop the status line.
- **Warm baseline reuse (zero second baseline compile for pure scopes).** `IncrementalDriver` implements internal `IMutationBaselineSource` (`TryAcquireWarmMutationBaselineLease`), retaining only an already-loaded, current `ExecutionStage` and its emission-time branch tables briefly under `_driverLock` (never reloading or compiling under that lock) and running baseline rows outside `_driverLock` over a ref-counted stage lease so baseline capture never stalls the instant edit lane. `DriverPool.TryCaptureMutationBaselineAsync` routes pure single-shard scopes to the warm shard; `LiveMutationExecutor` verifies the warm driver's module hashes match the requested snapshot before reusing it, and always uses the isolated off-lock fallback assembly for host C# scopes and `namespace_prefix` projects so mutable `static readonly` arrays in host code never overlap concurrent row execution (`LiveMutationFeedbackTests`, `LiveMutationConcurrencyTests`).
- **Cross-file and host C# scopes.** `LiveMutationPlanner` computes `MutationScope.RunNames` for invalidated declarations and excludes unrelated modules. For live editor runs (`MutationRunOptions.IncludeHostCallEdges = true`), `MutationOracleIndex.AddHostCallEdges` adds method-scoped host C# call edges per `{Name}__Impl` body (and local helpers) so rows passing through an `extern` host C# call into Trulic judge the callee's variants without changing `trulic compile` or `mutation-baseline.json`. Bound host `.cs` files are stamped by content SHA-256 from the exact compiled bytes (`HostSourceStamps`), invalidating on edit even within the same filesystem timestamp tick, superseding stale build results until the next build, rejecting mismatched in-flight results on publish and on read, and compiling host scopes uncached as on `trulic compile`.
- **Precise invalidation, cancellation, and isolation.** `LiveMutationCoordinator` tracks per-declaration in-memory evidence keyed by snapshot version, Logic Hash, rows hash, effective config fingerprint, and bound host C# content stamps. Logic edits, row edits, removed imports, `trulic.json` reloads, created/deleted `.trulic` files, and host `.cs` edits invalidate only affected declarations while unrelated declarations remain `current` and run zero variants. Checks run off the edit lane on a bounded worker pool separate from the SMT pool; superseding edits cancel obsolete in-flight batches synchronously; stale results are rejected on publish and read; `Dispose` cancels and drains admitted work within a 5 s bound.
- **Shared variant outcome cache.** Live runs read and write `.trulic/mutation-cache/` ([ADR-0037](0037-mutation-variants-share-one-load-and-a-cache.md)) for pure scopes, accelerating both repeated editor checks and the subsequent `trulic compile`. Host C# scopes remain uncached.

## Measured latency and scheduling derivation

`LiveEditorMutationBenchmarks` (`src/Trulic.Benchmarks/LiveEditorMutationBenchmarks.cs`, exercised by `Trulic.Benchmarks --smoke` and reportable via `--live-mutation-stages`) measures all four edit classes over the full 44-module root system (`src/`, `examples/`, `stdlib/`), recording every stage (Release build, Windows x64, 2026-12-01):

| Edit class | Warm driver | Baseline loads | Compiled modules | Executed rows | Plan ms | Baseline ms | Prepare ms | Cache ms | Compile ms | Execute ms | Publish ms | Total ms |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Pure leaf edit, cold cache (`Trulic.Lsp.ProgressPolicy.MutationProgressIsLive`) | Yes | 1 | 1 | 4 | 4.34 | 0.49 | 2.20 | 0.82 | 55.93 | 9.45 | 0.01 | 73.23 |
| Pure leaf edit, warm cache hit (`Trulic.Lsp.ProgressPolicy.MutationProgressIsLive`) | Yes | 1 | 0 | 0 | 4.36 | 0.52 | 1.78 | 14.58 | 0.00 | 0.01 | 0.01 | 21.26 |
| Cross-file pure edit with callers (`Examples.Shared.Clamp`) | Yes | 1 | 6 | 14 | 13.96 | 16.52 | 1,608.69 | 525.95 | 3,537.64 | 35.16 | 0.01 | 5,737.92 |
| Host C# scope edit, uncached whole-system (`Standard.Digests.Sha256Digest`) | No | 1 | 44 | 22 | 1.67 | 3,855.64 | 272.51 | 0.04 | 1,338.70 | 54,793.85 | 0.48 | 60,262.90 |

Two scheduling parameters follow directly from these numbers:

1. **Idle delay (`LiveMutationCoordinator.DefaultIdleDelay = 500 ms`).** Active typing inter-keystroke intervals sit at 100–250 ms, and inline live verification debounces at 150 ms ([ADR-0004](0004-live-verification-lsp-integration.md)). Because a cross-file pure edit spends 3.54 s in Roslyn compilation (and a host C# scope spends 60.26 s uncached across the 44-module system), firing on keystroke or at 150 ms would discard repeated Roslyn compiles while typing. A 500 ms idle delay clears typing bursts and lets the 150 ms inline lane warm the `IncrementalDriver` first (hitting the 0.49–16.52 ms warm baseline capture path), while keeping pause-to-verdict latency for a leaf edit near 0.57 s cold / 0.52 s warm.
2. **Worker pool bound (`LiveMutationCoordinator.DefaultMaxWorkers = min(2, max(1, cores / 4))`) and host-last priority.** Roslyn variant compilation (3.54 s) and uncached host execution (54.79 s) run beside interactive typing, inline verification, and the SMT worker pool (`min(8, max(1, cores - 1))`). Bounding live mutation to at most 2 concurrent workers (1 worker on ≤7 cores, 2 on ≥8 cores, capping per-batch variant parallelism so concurrent workers never exceed the bound) leaves cores free for interactive work and prevents GC/CPU contention. Because host C# scopes are orders of magnitude slower than pure leaf edits (73.23 ms) and cross-file pure edits (5.74 s), `MutationFeedbackPolicy.SchedulingLane` runs edited pure declarations first (`EditedPure`), affected pure declarations second (`AffectedPure`), and host C# scopes last (`EditedHost`, `AffectedHost`).

## Supersedes and related documents

- Supersedes #777's build-only recommendation for editor mutation visibility.
- Supersedes the two editor-only sentences in [ADR-0019](0019-mutation-analysis-native-model.md) (amended in the same commit).
- Extends [ADR-0004](0004-live-verification-lsp-integration.md) with the warm-baseline handoff (`IMutationBaselineSource`) and separate idle mutation lane.
- Updates `CONTEXT.md` (**Verification surface**, **Mutation results**) and [the language reference §6.12](../language-reference.md#612-mutation-analysis).

## Rejected alternatives

- **Running mutation on the edit lane or on every keystroke.** Even a 6-module cross-file edit compiles for 3.54 s; running it on the edit lane would break ADR-0004's sub-second inline feedback SLO.
- **Running proof and equivalence tiers or publishing live `TRULIC3017` in the editor.** Re-discharging Z3 proofs and equivalence checks per variant multiplies latency and would emit transient red diagnostics before the author finishes editing.
- **Sharing the SMT worker pool.** Sharing `_smtPool` would let long-running `forall` discharges stall rows-only mutation or let uncached host-scope mutation starve live proof feedback.
- **Mtime-only host C# invalidation.** Same-tick filesystem writes miss mtime checks; SHA-256 content stamps (`HostSourceStamps`) detect every edit deterministically.
- **Silently omitting hover status when unavailable.** Dropping the mutation line under `module_names: folders`, closure errors, or failing rows would let an unmeasured declaration look clean, violating Trulic's honesty guarantee.
