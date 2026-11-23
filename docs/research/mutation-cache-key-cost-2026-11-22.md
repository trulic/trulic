# Mutation cache-key cost investigation (#1474)

At `eab84aefa`, in-process key construction took about 60% of a cold root-system `trulic compile` build (`170.17 s` median key time out of `274.47 s` median wall time). After #1476 (`a1c9ae23d`) added `LogicHasher.BaselineHashState` and parallelized the lookup loop, key cost dropped from `170.17 s` median in-process key time to a `7–15 s` lookup phase, and a seeded graph walk adds no measurable end-to-end gain. We close #1474 without a production change and keep the smoke-gated microbenchmark.

## Question

How much wall-clock time does `MutationOutcomeCache.Key` add to `trulic compile`, and does computing hashes only for declarations reached by the mutated target and selected row subjects deliver a repeatable end-to-end speedup?

## Method and decision rule

At pinned base `eab84aefa255972482cedce6772b83b0971822c3`, one instrumented Release binary (`TRULIC_SPIKE_KEYS`, recorded on branch `perf/mutation-cache-key-cost-1474` at `583bba24c`) compared three modes on identical inputs:

- `current`: Eager `LogicHasher.ComputeTargetAndSpecifiedHashes` over all modules, building `ModuleAnalysis` twice per module (once for logic hashes, once for specified hashes).
- `shared`: Eager graph over all modules, sharing one `ModuleAnalysis` per module across both passes.
- `requested`: Seeded walk from the mutated target (logic properties) and the selected row subjects (specified properties), lazily building `ModuleAnalysis` only for reached modules.

The decision rule (R6) was fixed before measurement:

- **Gain**: Every alternating pair favours the candidate (`current - candidate > 0`), and the median wall-clock saving exceeds the largest absolute paired difference (`max |d|`) in the unchanged-warm control.
- **Regression**: The mirror (every pair favours `current`, and `|median saving| > warm max |d|`).
- **Equivalence**: Every keyed variant produces the exact same cache key (including null keys), cache hit count, verdict, witness, console output, `mutation-results.json`, `mutation-baseline.json`, and `docs.json`.
- **Proceed**: At least one workload shows a gain, no workload shows a regression, and all equivalence checks pass across at least five alternating pairs per workload.

After `origin/main` moved to `a1c9ae23d61cd411f9e24edc9ac60ab5377a392f` (#1476), we ported the seeded walk onto `LogicHasher.BaselineHashState` (recorded on branch `research/mutation-cache-key-post-1476` at `f04447580`) and ran a same-binary A/B check (`TRULIC_SPIKE_KEY=main|lazy|check`) on the root system using three alternating cold pairs and three alternating warm control pairs.

## Corpora

- **Synthetic (4 states)**: Small cross-module fixture checking cache-key movement and hit counts across `cold`, `body-helper` (cross-module helper edit), `spec-helper` (verify-only helper edit), and `expectation` (verify row edit).
- **Real (7 modules)**: Seven `.trulic` files, 130 variants, 122 pending/keyed (100 non-null keys), 589 rows. The `row` phase edits one verify row (12 variants, 120 rows).
- **Root system**: Repository root system (43 `.trulic` files plus 2 `.impl.cs`), 976 variants, 924 pending (904 keyed: 878 non-null keys, 26 null type-alias keys; 20 in unkeyed host-code scopes), 4,409 rows. The `row` phase edits one verify row in `VerificationPolicy.trulic` (`== 10` to `== 5 + 5`; 13 variants, 208 rows).

## Host conditions

All measurements ran on a shared Windows 11 host (20 logical CPUs, .NET SDK 10.0.400) while other sessions ran builds and test suites concurrently, with no isolated idle window. For the pre-#1476 paired runs, the table below reports total host CPU utilization (which includes the measured CLI process itself). For the post-#1476 runs, host load was not measured (the load probe returned `0` on every row).

## Results at `eab84aefa` (pre-#1476)

These are one-off Release measurements from the five-pair paired run on `583bba24c` (base `eab84aefa` plus the measurement harness), not CI assertions.

### Equivalence and replay

All three modes (`current`, `shared`, `requested`) produced identical keys, cache hits, verdicts, witnesses, console output, `mutation-results.json`, `mutation-baseline.json`, and `docs.json` across every run: synthetic (4 states), real (10 pairs plus `100/100` replay hits), and root (10 pairs plus `865/878` replay hits).

In root replay, 13 of 878 non-null keys missed in every mode (`865/878` hits). All 13 misses belong to `Trulic.Verification.VerificationPolicy.VerifyExitCode` (6 `ParameterTransposition`, 1 `RelationalSwap`, 6 `ArgumentTransposition`). The replay fixture copies the pair-1 system directory after the `row` phase edited `FailingCount`'s verify row (`== 10` to `== 5 + 5`). Because `VerifyExitCode` calls `FailingCount`, the `row` phase re-measured `FailingCount` (updating its outcome cache entries) while reusing `VerifyExitCode` from `mutation-results.json` because `VerifyExitCode`'s own rows and `FailingCount`'s logic hash did not change. Deleting `.trulic/mutation-results.json` for replay forced `VerifyExitCode` to re-measure against the edited file; its transitive `ComputeSpecifiedHashes` reaches `FailingCount`'s edited verify block, yielding fresh keys absent from the `cold`-populated cache. This confirms transitive specified-hash invalidation rather than a key mismatch. The remaining 26 keyed variants have null keys because they mutate type aliases.

### End-to-end paired CLI runs (5 alternating pairs)

| Corpus | Candidate | Cold median saving | Cold key median (`cur -> cand`) | Row median saving | Warm control `max \|d\|` | Cold host CPU (incl. measured process) | R6 verdict |
| --- | --- | ---: | ---: | ---: | ---: | ---: | --- |
| `root` | `requested` | `+91.85 s` (`274.47 -> 182.62 s`) | `170.17 -> 83.69 s` (`-50.3%`) | `+4.55 s` (5/5 positive) | `4.61 s` | 26.9%–35.0% | **gain** (cold); inconclusive (row) |
| `root` | `shared` | `-24.98 s` (`373.11 -> 510.28 s`) | `242.64 -> 324.86 s` | `-4.70 s` | `16.61 s` | 41.3%–93.6% | `no_repeatable_gain` |
| `real` | `requested` | `-1.51 s` (`16.27 -> 19.10 s`) | `4.19 -> 3.41 s` (`-7.6%`) | `-1.11 s` | `24.44 s` | 30.1%–99.3% | `no_repeatable_gain` |
| `real` | `shared` | `-3.99 s` (`104.63 -> 108.62 s`) | `4.34 -> 4.72 s` | `-0.28 s` | `26.06 s` | 26.6%–100.0% | `no_repeatable_gain` |

Each saving is the median of the five paired differences (`current - candidate`). Each parenthetical gives the per-mode medians, so its difference need not equal the saving. The key percentage is the median paired key saving divided by the `current` median key time.

During `root`/`requested` cold runs, the measured CLI process itself (`cpu / (wall × 20)`) accounted for `22.5–28.8` percentage points of total CPU, leaving about `4–6%` other-host load. By contrast, `root`/`shared` and most `real` runs experienced heavy concurrent contention.

Per-pair wall savings on `root` cold (`requested` vs `current`): `+96.07, +96.64, +83.62, +91.85, +83.04 s` (5/5 positive). Root row (`requested`) was 5/5 positive (`+10.12, +4.55, +10.29, +0.81, +2.66 s`), missing the `4.61 s` warm-control floor by `0.06 s`, while key time fell `2.27 -> 1.24 s`. Root replay wall times were `255.87 s` (`current`), `251.70 s` (`shared`), and `163.53 s` (`requested`).

On `real` cold (`requested` vs `current`), all five pairs had negative wall savings (`-1.51, -0.75, -1.50, -3.35, -31.54 s`), staying inside the `24.44 s` warm-control floor (no regression under R6). In-process key time fell in four of five pairs (`+1.83, +0.32, +0.14, -0.29, +2.96 s`), showing that the negative wall sign came from host variance outside the key path.

`shared` produced no repeatable gain on either corpus under mostly heavy contention (`root` 41.3%–93.6%, `real` 26.6%–100.0% total host CPU) and was dropped.

### Microbenchmarks at `eab84aefa`

These runs used `[ShortRunJob]` sequentially per mode on the busy host, yielding wide confidence intervals:

- **R1 `MutationOutcomeCacheKeyBenchmarks`**: `SmallDependencySet` (now `SmallDependencySet_Full`) dropped from `14.68 ms` (`12.67 MB`) in `current` to `7.79 ms` (`5.17 MB`) in `requested` (`shared`: `13.35 ms`). `SharedLargeDependencyGraph` (now `SharedLargeDependencyGraph_Full`) measured `29.81 ms` (`15.65 MB`) in `current`, `33.41 ms` (`13.02 MB`) in `shared`, and `36.93 ms` (`13.00 MB`, 99.9% CI `±108.26 ms`) in `requested`; an earlier attempt on identical binaries measured `38.5 ms` (`current`) vs `13.9 ms` (`requested`), confirming the spread was host noise.
- **R2 `NativePolicyMutationCacheBenchmarks.CliWarm`**: Attempt 2 measured `124.70 ms` (`158.25 MB`, iterations `127/120/126 ms`) in `current`, `114.96 ms` (`157.54 MB`) in `shared`, and `270.51 ms` (`159.87 MB`, iterations `268/270/273 ms`) in `requested`. Attempt 1 on identical binaries measured `221/208/168 ms` (`current`) vs `207/174/139 ms` (`requested`). The ~2x regression in attempt 2 did not reproduce across attempts and reflects scheduling noise over the single-module, 12-variant fixture.

## Post-#1476 re-measurement at `a1c9ae23d`

PR #1476 (`a1c9ae23d`) introduced `LogicHasher.BaselineHashState` and parallelized the cache-lookup loop. For each variant, `BaselineHashState.ComputeForSubstituted` re-rewrites and recomputes `DeclContribution` only for the substituted module and its transitive importers, reuses baseline contributions for unchanged modules, assembles the reference graph, and folds `TransitiveHashes` over all declarations.

To test whether a seeded graph walk still helps on top of #1476, we ported the seeded walk onto `BaselineHashState` (`research/mutation-cache-key-post-1476` at `f04447580`) and ran three alternating cold pairs and three alternating warm control pairs on the root system on the same shared Windows 11 host (host load was not measured; the load probe recorded `0` on every row):

- **Equivalence (`check-cold`)**: The check ran inside `MutationOutcomeCache.Key` and verified identical keys between `lazy` and `main` across all **904 keyed variants** (976 total, 924 pending, 20 in unkeyed host-code scopes; 878 non-null + 26 null keys; the keyed count comes from the `eab84aefa` instrumentation, and the post-#1476 run logs the same 976/924 totals). Because `check` computes both keys per variant, its lookup phase took `16 s` (wall `262.8 s`). Every run emitted byte-identical `.trulic/mutation-results.json` (`906,705` bytes).
- **Cold root pairs (`main` vs `lazy`, alternating order)**:

| Pair | Order | `main` wall | `lazy` wall | Saving (`main - lazy`) | `main` phases (`prep / lookup / compile / run`) | `lazy` phases (`prep / lookup / compile / run`) |
| --- | --- | ---: | ---: | ---: | --- | --- |
| 1 | `main -> lazy` | `286.0 s` | `313.1 s` | `-27.1 s` | `1m34s / 15s / 1m44s / 24s` | `2m15s / 13s / 1m13s / 20s` |
| 2 | `lazy -> main` | `141.4 s` | `215.0 s` | `-73.6 s` | `55s / 7s / 41s / 11s` | `1m37s / 11s / 53s / 17s` |
| 3 | `main -> lazy` | `155.9 s` | `157.0 s` | `-1.1 s` | `1m01s / 8s / 42s / 12s` | `1m05s / 7s / 43s / 15s` |

- **Warm control pairs (`main` vs `lazy`, alternating order)**: `20.0 s` vs `23.6 s` (`|d| = 3.6 s`), `22.7 s` vs `34.3 s` (`|d| = 11.6 s`), and `33.1 s` vs `22.8 s` (`|d| = 10.3 s`); warm control `max |d| = 11.6 s`.

Under #1476, the `main` lookup phase on a cold root build takes **7–15 s** (`lazy`: **7–13 s**; the double-hashing `check` run took `16 s`), down from `170.17 s` median key time at `eab84aefa`. By the letter of R6, the three-pair wall comparison is a regression (`3/3` pairs favour `main` and median `|-27.1 s| > 11.6 s` warm control `max |d|`), though it ran only three pairs where R6 requires at least five, and the large wall swings came from unattributed variance in `preparing` (`55 s`–`2m15s`) and `compiling` (`41 s`–`1m44s`) rather than `looking up`. In `looking up` itself — the only phase the change touches — `main -> lazy` moved `15 -> 13 s`, `7 -> 11 s`, and `8 -> 7 s` (mixed sign). Under either reading, the candidate delivers no gain and is rejected.

## Conclusion

We close #1474 without modifying `LogicHasher` or `MutationOutcomeCache`:

1. **#1476 already captured the end-to-end gain.** Baseline contribution reuse and parallel lookups reduced the root-system `main` lookup phase from `170.17 s` median key time at `eab84aefa` to `7–15 s` (`lazy`: `7–13 s`; double-hashing `check`: `16 s`).
2. **A seeded walk adds no measurable gain on `a1c9ae23d`.** Skipping unreached declarations in graph assembly and `TransitiveHashes` moved lookup time within `±4 s`, mixed sign, while adding branching complexity in a hash-sensitive path.
3. **The remaining ceiling is bounded by the measured lookup phase (`7–15 s`).** From code inspection (no profiler trace of the lookup phase was taken), the remaining per-variant work is eager UFCS re-rewriting, `InferEmits`, and recomputing contributions for the mutated module and its transitive importers; lazily rewriting importers appears to be the main remaining lever, with total savings bounded by the `7–15 s` `main` lookup phase.
4. **Retained benchmark.** `src/Trulic.Benchmarks/MutationOutcomeCacheKeyBenchmarks.cs` stays in the repository (smoke-gated) to track `MutationOutcomeCache.Key` over `BaselineHashState` alongside the full-recomputation reference path across small, shared-large, and wide fan-in fixtures.

## Reproduction

The prototype patches and measurement harnesses are not merged into `main`. They are preserved on two pushed record branches (for reference only, not for merge):

- `perf/mutation-cache-key-cost-1474` — commit `583bba24c` (base `eab84aefa`): the harness and instrumentation as measured for the pre-#1476 five-pair run.
- `research/mutation-cache-key-post-1476` — commit `f04447580` (base `a1c9ae23d`): the seeded-walk prototype (`TRULIC_SPIKE_KEY=lazy|check`), the as-run `run-pairs.sh`, and `results.tsv`.
