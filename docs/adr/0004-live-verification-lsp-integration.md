---
status: accepted
date: 2026-05-28
amended: 2026-12-20
---

# Live verification: LSP integration on top of the unified runtime

The scheduler's resource-lifetime contract is defined by `VerificationScheduler.DisposalCompleted` and its class remarks. `SchedulerCancelledDrainTests` checks prior cancellation, admitted waiters and bounded shutdown; the shared-pool consumer waits for that same resource completion.

> **Amendment 2026-12-20 (#1969, #1974).**
> The server and the extension share one wire shape. Field names are camelCase, a
> `trulic/liveDecorations` state travels by its name (`Unknown`, `Running`, `Verified`, `Failed`,
> `Unverified`, `Refused`), and an absent value is `null`. A client reads a state it does not
> know as `Unknown`. A failed row offers the diff only when it has two different values, so a
> row with withheld values
> ([ADR-0077](0077-a-protected-decision-protects-the-inputs-of-its-function.md)) shows no diff.
> `trulic/references` uses the same camelCase names and 0-based positions; live decoration rows
> use 1-based lines and columns.

> **Amendment 2026-12-12 (#1649, [ADR-0049](0049-core-ir-evaluator.md)).**
> Live mutation no longer reads the warm `IncrementalDriver`: a pure import closure runs its
> mutation baseline rows on the Core-IR evaluator, and `IMutationBaselineSource` is deleted.
> Live verification runs on the evaluator too. When a closure with no extern module loads after
> an edit, `IncrementalDriver` runs every row of the closure once on the evaluator and serves each
> request from those results, so it emits, compiles and loads nothing. A closure with an extern
> module, and a closure with a row the evaluator refuses, compiles as below; the whole load
> compiles, so one load never mixes the evidence of two sets of branch tables. Proof, module VC
> and dead-outcome work is unchanged and reads the rows of the load.

> **Amendment 2026-12-01 (#1463, [ADR-0046](0046-live-editor-mutation-evidence.md)).**
> `IncrementalDriver` exposes an internal warm-baseline handoff (`IMutationBaselineSource`)
> so `LiveMutationCoordinator` can run rows-only mutation checks in memory after an idle
> delay with zero second baseline compile. Live mutation uses its own bounded worker pool,
> never stalls the instant edit lane or enters the SMT pool, and cancels on superseding edits.

> **Amendment 2026-10-21 (#922).** The `proof` and `conjecture` keywords are
> removed. A universal claim has one spelling, `verify "label" forall (…) [where
> …] { … }`, allowed only on a function's `verify` block. Z3 answers it first.
> Only when Z3 refuses does the sampler answer it, and the refusal still warns
> (`TRULIC3006`). Claim badges follow
> [the language reference §6.9](../language-reference.md#69-universal-claims-verify--forall). Below, read "`proof`" as the Z3 tier of a `verify …
> forall` claim and "`conjecture`" as the sampler tier that answers after a Z3
> refusal. The cold tier schedules `verify … forall` claims where it scheduled
> `proof` and `conjecture` blocks. The CodeLens of a sampled claim reads
> `verified · N sampled`, so a sampled claim is never shown as proven.

> **Amendment 2026-09-21 (#716).** `IncrementalDriver` remains the long-lived
> in-process coordinator. Native SMT checks run in the verification runtime's
> reusable child-process pool, and cancellation terminates an active worker.

> **Correction (2026-07-17).** Three consequences below name mechanisms the
> shipped system does not (yet) provide, recorded so the ADR reads honestly
> against HEAD:
> - **`trulic why` does not exist.** #204 is an open, deferred proposal; no
>   `why` command is registered. The CodeLens click drives
>   `trulic.showObligationDetails`, not `trulic why`. Every "`#204 trulic why`"
>   reference below is aspirational.
> - **The CI SLO numbers are not asserted.** The only benchmark CI touchpoint is
>   the `--smoke` gate (each `[Benchmark]` run once, failing only on throw); no
>   workflow or test asserts any percentile. The "asserts the SLO numbers"
>   consequence is unkept.
> - **No `PublicAPI.*.txt` for `Trulic.Verification`.** `IncrementalDriver` and
>   `EntryDescriptor` do not ship with analyzer-guarded public-API baselines;
>   `PublicApiAnalyzers` is referenced only by `Trulic.Runtime`.

ADR-0002 committed `Trulic.Verification` to a single verification runtime.
ADR-0003 locked the whole-module VC claim catalog and the per-VC
`Tier` metadata channel. This ADR locks the LSP-facing surface (#276) that
turns those substrates into edit-driven live feedback: a new
`IncrementalDriver` session API in `Trulic.Verification`, an LSP-side
`VerificationScheduler` that owns tier policy, a single custom
`trulic/liveDecorations` notification for VSCode inline + gutter rendering,
and a benchmark surface in `Trulic.Benchmarks` measuring the
edit-to-decoration round trip against `examples/` + `stdlib/`.

## Scope

This ADR covers the LSP integration that consumes the runtime ADR-0002
defined, on the substrate ADR-0003 widened to module-level claims:

- The `IncrementalDriver` API contract — what it owns, what it doesn't.
- The split between the driver (dumb) and the LSP scheduler (smart).
- The cancellation policy on incoming edits.
- The wire surface to VSCode: standard LSP primitives plus one custom
  notification.
- The failure-rendering bandwidth path (virtual document + native diff
  editor + shared pretty-printer with #204).
- The worker pool sizing for cold SMT during live editing.
- The benchmark shape that enforces the latency SLO.

It does **not** re-decide the runtime substrate (ADR-0002), the claim
catalog or tier metadata source (ADR-0003), the proof cache key (ADR-0002's
`{logicHash, toolchainVersion}`), or the `verify` / `proof` / `conjecture`
language surface (#200).

## Decisions

### IncrementalDriver — long-lived session, pre-parsed AST handoff

A new public API in `Trulic.Verification` (`IncrementalDriver`) sits
alongside the cold `VerifyRunner`. The driver keeps a warm
collectible `AssemblyLoadContext` and reuses the loaded assembly across
edits that don't touch it. It accepts `ApplyEdit(filePath, ModuleDecl)`
calls from the LSP workspace, which mark the warm state stale; the next
`ExecuteEntries` re-emits the workspace and recompiles it in-memory
(`CSharpCompilation.Create`), loads the result into a fresh ALC, and runs
only the requested manifest entries. The driver consumes pre-parsed
`ModuleDecl`s — it never re-reads files from disk and never re-parses text
the LSP already parsed for its own surfaces.

`VerifyRunner.RunFiles` stays as the cold one-shot CLI path
(`trulic compile`). The two paths share emission, manifest, and execution
machinery; they diverge only on what's kept warm between calls.

### Driver dumb, scheduler smart

The driver does not act on `VcTier`. It exposes:

- `ListEntries() → IReadOnlyList<EntryDescriptor>` — each descriptor
  carries `Tier`, target FQN, and the entry's transitive Logic Hash.
- `ExecuteEntries(IEnumerable<EntryDescriptor>, CT) → DriverRun`
  — runs the requested batch and returns a `DriverRun` carrying the
  compiler diagnostics and the per-entry `VerificationResult`s. Cache hits
  short-circuit inline; an Instant-only request skips the proof / conjecture
  and module-VC phases so cold SMT never runs on the edit lane.

`Trulic.Lsp.Verification.VerificationScheduler` is the only component that
reads `Tier` as a scheduling concept. It batches `Instant` entries for
synchronous execution, dispatches `Fast` and `Background` to a bounded
worker pool, and owns the cancellation policy below. This preserves
ADR-0003's "tier is metadata for downstream consumers, not a runtime mode
switch" line — the driver remains tier-blind.

### Affected-verify targeting via transitive Logic Hash diff

The targeting key is `LogicHasher.ComputeTargetHashes` (`Trulic.Compiler`).
On each `ApplyEdit`, the driver recomputes the target-hash map; for every
FQN whose hash changed, every verify/proof/conjecture/module-VC whose
`TargetFunction == FQN` is marked dirty and queued for the scheduler.
Unaffected entries hit the `{logicHash, toolchainVersion}` proof-discharge
cache (#207, ADR-0002) and skip execution.

The #42 trace fingerprint serves a different question — which outcomes the
rows took (TRULIC3005; once a count of distinct traces, replaced by the
outcome obligation, #302) — and is not used for targeting. The issue
body's framing of "#42 provides the verify → function map" is corrected
here: #207's transitive Logic Hash is the targeting primitive.

Former caller labels follow the [diagnostic history contract](../language-reference.md#caller-diagnostic-history). They explain unmet outcomes without replaying verification evidence.

### Cancel-by-Logic-Hash-diff on new edits

On `ApplyEdit`, the scheduler cancels only in-flight discharges whose
target declaration's transitive Logic Hash changed in the edit. Discharges
for unaffected declarations continue to completion, populate the proof-cache,
and the next round reads them as cache hits. This generalises the issue
body's "cancel-and-restart" recommendation — it reduces to that on broad
edits, and is strictly better when typing affects a narrow closure.

Race semantics are safe by the cache contract: any in-flight that writes
cache after its target's hash already drifted produces a cache entry for
the *old* hash; the next round computes the new hash and misses, so the
stale entry is harmless.

### Standard LSP primitives plus one custom notification

The issue's "no protocol extensions" stance is relaxed for a single
purpose-specific notification. The standard LSP primitives carry the
structured state:

- **CodeLens above each verification owner** — short state-word form: `verified`,
  `1 failed`, `running…`, `verified · 1 proof refused`, etc. Clicking
  drives `#204 trulic why`.
- **Hover on function name / assertion** — full obligation table on the
  function; per-assertion failure message inline on assertions.
- **Diagnostics** — failures (`error`) and refusals (`warning`) only.
  Verified rows do not pollute the Problems panel.

The custom surface is the live decoration channel:

- **`trulic/liveDecorations` notification** (server → client) — per-document
  list of `(line, column, state)` tuples. The VSCode extension subscribes
  and translates to `TextEditor.setDecorations` calls for inline coloured
  dots beside each assertion line and a gutter-column summary beside each
  verify/proof/conjecture block.

Other LSP clients (vim, emacs, neovim) ignore the unknown notification and
degrade gracefully to the standard-primitive surfaces. The custom channel
is additive, not a replacement.

### Failure rendering: virtual document + native diff editor

A failed verify with a complex `Actual` / `Expected` payload exceeds the
hover tooltip's ~500-char ceiling. The hover renders the values inline
only when their combined length stays under that threshold; otherwise it
shows a one-line summary plus a markdown command link that opens a
virtual document URI (`trulic-verify://<module>/<function>/<block>/<assertion>`)
as a read-only VSCode diff editor — `Expected` on the left pane, `Actual`
on the right. Clicking the inline assertion dot has the same effect.

A new `WitnessPrettyPrinter` in `Trulic.Verification` renders both the
`Actual` / `Expected` strings on `VerificationResult` and the `Witness`
tree from ADR-0003 into a stable line-based form. `#204 trulic why`
reuses the same printer for terminal output with ANSI colouring, so the
CLI's failure rendering and the IDE's diff editor agree byte-for-byte
modulo colour codes. This resolves ADR-0003's deferred "WitnessModel
rendering at the diagnostic surface" open question by giving it a
concrete location and a second consumer.

### Worker pool — `min(8, ProcessorCount - 1)`, configurable, single pool

The scheduler owns one worker pool whose default size is
`VerificationScheduler.DefaultWorkerCount` (`Math.Min(8, Math.Max(1, Environment.ProcessorCount - 1))`).
The cap at 8
is an isolation guarantee, not a performance limit: each Z3 context
allocates 50–200 MB, and uncapped parallelism on high-core dev workstations
causes the LSP process to experience GC thrashing, eating into the < 100 ms P50 budget on
*unrelated* code paths. Steady-state typing rarely saturates the pool;
the cap matters most at cold-cache moments where dozens of proofs queue
at once.

`trulic compile` instead defaults to the available processor count through
`SmtParallelism.DefaultWorkerCount`. Batch verification prioritizes throughput;
the editor cap protects interactive work. This permits more concurrent solver
memory in the CLI. `verify.maxParallelSmt` remains the explicit limit for hosts
that need it. `VerifyRunner` reads
`verify.maxParallelSmt` and passes it to `ProofConjectureDispatcher` and
`ModuleVcGenerator`. Cache reads and write-back stay on the coordinating
thread. The incremental LSP driver keeps degree 1 inside one
`ExecuteEntries` call so the scheduler pool does not nest.

The runtime reuses child processes across checks to avoid process-start cost.
A timeout, cancellation, crash, or runtime disposal removes and drains the
affected worker before another request can use it.

`trulic.json` exposes `"verify": { "maxParallelSmt": <int> }` for adopters
who want different sizing. The single-pool decision (rather than a
tier-split Fast/Background pool) is sized for v0.2; tier-split pools
remain a follow-up if measurements show Fast-tier starvation behind
Background induction.

### Driver pool — one driver per import closure

The driver is single-threaded: every access serialises through one lock, so a
long SMT/proof discharge holds it for its full duration. With a single
workspace-wide driver an edit in one file would wait behind a discharge running
for an unrelated file. `DriverPool` (`Trulic.Lsp.Verification`) removes that
cross-file stall by partitioning the workspace into the connected components of
its import graph and giving each component its own driver, scheduler, and lock.
An edit in one import closure never contends with a discharge in a disjoint one.

The split is sound because the driver compiles a module set together precisely
to satisfy cross-module imports: a `pure` in module A that calls into B must be
compiled and hashed with B present. `ImportGraphPartitioner` (graph keyed by
module `Name`, the key the compiler resolves `import` against) only separates
modules that are mutually unreachable through imports, so each per-component
driver still compiles a self-contained set and produces identical results.

Warm state survives edits that don't change topology: a component whose
member-file set is unchanged keeps its driver (loaded assembly + proof cache).
Only components whose closure merged or split — because an edit added or removed
an `import` — are rebuilt, and rebuilt schedulers are disposed (cancel + bounded
drain) so a superseded discharge can't publish stale rows.

### Benchmark surface — `Trulic.Benchmarks/LspLiveVerificationBenchmarks.cs`

The acceptance SLOs (P50 < 100 ms, P95 < 300 ms, P99 < 500 ms for the
inline tier; sub-10 ms cache hits) are enforced by a BenchmarkDotNet
benchmark that exercises the live path against `examples/` + `stdlib/`:

- Canonical `[Benchmark]` edit shapes, each mapping to an acceptance bullet —
  `EditFunctionBody_AffectsOneFunction` (affected-verify targeting, one edit
  per measured op via an iteration-setup reset), `EditUnrelatedComment_CacheHitOnly`
  (cache-hit / unchanged Logic Hash), and `AddProofBlock_TriggersColdSmt`
  (Fast-tier cold discharge).
- Per-phase diagnostic `[Benchmark]` methods (`Phase_ParseOnly`,
  `Phase_SemanticOnly`, `Phase_LogicHasher`) reported separately to triage
  SLO misses.
- The benchmarks run through `LiveVerificationCoordinator.OnDocumentChangedAsync`
  (the real edit-to-decoration round trip), with a recording publisher capturing
  the `trulic/liveDecorations` notifications.
- A `[MemoryDiagnoser]` plus a `ManualConfig` adding the P50 / P95 / P99
  percentile columns (P99 via a custom column, since BenchmarkDotNet ships no
  built-in P99) produce the SLO output and GC-pressure record in
  `BenchmarkDotNet.Artifacts/`.

`Trulic.Benchmarks` gains a project reference to `Trulic.Lsp` to spin up a
real workspace + scheduler for the harness.

## Considered options

### Driver shape

| Branch | Description | Why rejected / chosen |
|---|---|---|
| A | Call `VerifyRunner.RunFiles` on a debounce | Full Parse + Semantic + Roslyn + ALC + Execute on every edit. P50 < 100 ms unreachable on any non-trivial module. |
| B | Cache loaded assembly; partial recompile only of edited module | Worst of both — machinery without the warm-`CSharpCompilation` win. |
| C | Two-stage pipeline (fast analysis live, full runner debounced) | Honest about an SLO miss; ships verify-state as "stale" between edits. Misses the issue's spreadsheet-feedback claim. |
| D ✓ | `IncrementalDriver` long-lived session API | Selected. Closest to the latency budget with a single warm `CSharpCompilation` swapped tree-by-tree. |

### Workspace integration

| Branch | Description | Why rejected / chosen |
|---|---|---|
| A | Driver pulls via text provider | Leaks filesystem concept into a driver that doesn't need it. |
| B | Workspace pushes raw text deltas | Re-parses text the LSP already parsed for hover/symbols — wastes the 93% pipeline cost. |
| C ✓ | Driver consumes pre-parsed `ModuleDecl`s from the workspace | Selected. Halves the per-edit parser cost; `TrulicWorkspace.GetDocumentModule(uri)` already exposes the AST. |
| D | Shared VFS abstraction | Roslyn-Workspace-style VFS — speculative complexity. |

### Targeting key

| Branch | Description | Why rejected / chosen |
|---|---|---|
| A ✓ | Transitive Logic Hash diff (#207) | Selected. Already the proof-cache currency; over-approximates safely; cross-file edits handled. |
| B | Per-file source-text mtime / hash | Misses cross-file dependencies. |
| C | Symbol-table diff at workspace level | Overlaps with (A) without buying anything new. |
| D | Runtime trace fingerprint (#42) | Wrong tool — #42 records intra-function branch traces post-execution, not cross-function dependencies pre-execution. |

### Tier dispatch

| Branch | Description | Why rejected / chosen |
|---|---|---|
| A | Driver internally dispatches by tier | Punctures ADR-0003's "tier is metadata, not a runtime mode switch". |
| B ✓ | Driver publishes tier; LSP scheduler routes | Selected. Honors ADR-0003; scheduler evolves independently. |
| C | Driver exposes separate `RunInstantTier` / `RunBackgroundTier` methods | Same ADR violation as A under a different shape. |

### Cancellation policy

| Branch | Description | Why rejected / chosen |
|---|---|---|
| A | Cancel everything in flight on every edit (issue recommendation) | Conservative. Throws away in-flight work whose result was still valid. |
| B ✓ | Cancel only in-flight whose target Logic Hash changed | Selected. Reduces to A on broad edits; strictly better on narrow ones. |
| C | Let everything complete; ignore stale results | Wastes CPU on entries we'll throw away. |
| D | Tier-aware cancel (Background only) | Half-measure; doesn't match the actual correctness criterion. |

### LSP wire surface

| Branch | Description | Why rejected / chosen |
|---|---|---|
| A | Strict LSP-only (issue acceptance criteria) | Misses positive-feedback UX entirely — diagnostics have no "passing" concept. |
| B | Inlay hints with unicode glyphs | Stays LSP-compliant; loses gutter affordance; text-not-icon. |
| C ✓ | Standard primitives + one `trulic/liveDecorations` notification | Selected. Minimal extension; matches the issue's stated UX; other LSP clients degrade gracefully. |
| D | `Information`-severity diagnostics for verified rows | Pollutes Problems panel. |

### Failure-rendering bandwidth

| Branch | Description | Why rejected / chosen |
|---|---|---|
| A | Hover only; truncate | Loses information on complex shapes. |
| B | Custom webview panel | Reimplements affordances VSCode already has in diff editor. |
| C ✓ | Virtual document + native VSCode diff editor + thresholded hover | Selected. Native primitives handle arbitrary size; shared `WitnessPrettyPrinter` with #204. |
| D | Output channel | Useful as secondary surface; bad as primary. |

### Worker pool sizing

| Branch | Description | Why rejected / chosen |
|---|---|---|
| A | `Environment.ProcessorCount - 1` (issue recommendation) | Pathological on 32+ core dev workstations — GC thrashing eats into unrelated paths. |
| B | `ProcessorCount / 2` | Approximates physical cores under hyperthreading; arbitrary. |
| C ✓ | `min(8, ProcessorCount - 1)`, configurable, single pool | Selected. Cap is an isolation guarantee, not a perf limit. |
| D | Adaptive pool sizing | Speculative complexity. |
| E | Two pools split by tier | Principled but adds knobs and starvation-profile decisions before measurement. |

## Consequences

- `Trulic.Verification` gains a public `IncrementalDriver` API and an
  `EntryDescriptor` record on the public surface. Both ship with their
  own analyzer-guarded `PublicAPI.Shipped.txt` entries.
- `Trulic.Lsp` gains a `Verification/` directory hosting
  `VerificationScheduler`, the `trulic/liveDecorations` notification type,
  and the per-document live-state cache.
- `vscode-extension/src/extension.ts` grows a subscription to the
  notification and a `TextEditor.setDecorations` translation layer. The
  `package.json`'s `displayName` and `description` are updated to
  advertise live verification.
- `Trulic.Benchmarks` gains a project reference to `Trulic.Lsp` and a new
  `LspLiveVerificationBenchmarks` class. CI runs the benchmark on a
  representative configuration and asserts the SLO numbers.
- `WitnessPrettyPrinter` lands in `Trulic.Verification` and becomes the
  single rendering of `WitnessModel` + `Actual` / `Expected` payloads.
  #204's CLI obligation report consumes it directly; the IDE diff editor
  consumes it via the virtual-document path.
- `trulic.json` gains the `"verify": { "maxParallelSmt": <int> }` knob,
  flowing through ADR-0002's `#194` severity-override config mechanism.
- The issue body's two wording errors (the #42-vs-#207 conflation on
  targeting, and the "no protocol extensions" line) are corrected in a
  resolution comment on issue #276; this ADR is the authoritative source.
- ADR-0003's deferred "`WitnessModel` rendering" question is decided here
  (one `WitnessPrettyPrinter`, two consumers).

## Open questions deferred to implementation

- **`LogicHasher.ComputeTargetHashes` hot-path cost.** Recompute over the
  full workspace on every debounced edit. If benchmarks show it exceeds
  ~30 ms on a representative corpus, add per-declaration AST-hash
  memoization. Decided at implementation by measurement.
- **Debounce window.** Issue suggests 50–150 ms; the specific value is
  decided at implementation against the benchmark.
- **Gutter glyph set.** The four `verified` / `failed` / `running` /
  `refused` states need concrete glyphs and theme colours; UX call
  decided alongside the VSCode extension implementation.
- **Stale-state colour during cancel-and-restart.** When the scheduler
  cancels an in-flight discharge, does its assertion's dot revert to its
  prior state or transition to `running…`? Decided at implementation
  based on what feels stable in practice.

## Related

- **#276** — primary issue this ADR resolves.
- **ADR-0002** — unified verification runtime; this ADR's substrate.
- **ADR-0003** — whole-module VCs and the `VcTier` metadata channel this
  ADR's scheduler consumes.
- **#207** — proof-discharge cache; the `{logicHash, toolchainVersion}` key
  is the cache-hit primitive the scheduler relies on for instant cache
  short-circuit.
- **#42** — trace fingerprinting; orthogonal to targeting (serves
  TRULIC3005, not affected-verify selection).
- **#204** — `trulic why`; shares `WitnessPrettyPrinter` with this ADR's
  failure-rendering path.
- **#200** — `proof` / `conjecture`; provides the tier latency table
  the scheduler honours.
- **#263** — diagnostic message quality; the hover and CodeLens text
  follow the same discipline.
- **#268** — typed numeric SMT encoding (ADR-0044); unsupported evidence produces the `refused` state the live
  decoration renders as yellow.
- **#293** — pre-1.0 schema freeze of `VerificationResult`; consumes the
  final shape after `WitnessPrettyPrinter` and the live channel have
  shipped.
- **#294** — MSBuild build-time gating; orthogonal v0.2 follow-up.
