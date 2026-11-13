# Large-match runtime investigation

Large matches spend most of their time copying binder guards. The coverage budget does not count this work.

## What the tests check

`DerivedCoverage_StaysWithinTheAnalysisBudget` parses a module, runs semantic analysis, and emits project files. It does not compile the emitted C# or invoke Z3. Its budget counts coverage computations and visited arm or matrix rows, not seconds or allocations. The literal fixture with 1,600 arms permits 19 computations and 30,419 visited rows. `closing-first` has 1,500 redundant arms after a closing range and permits 19 computations and 30,020 rows.

The separate `DerivedCoverageOwner_StaysWithinTheAnalysisBudget` times module analysis construction and the exhaustiveness check. Its limits are wall-clock hang guards: 45 seconds for the two largest inputs, 15 seconds for the 800-arm inputs. These checks can fail on sufficiently slow runners. The pipeline work-count check has no wall-clock limit.

## CI evidence

Downloaded performance artifacts from [November 9](https://github.com/trulic/trulic/actions/runs/42576077538) and [November 13](https://github.com/trulic/trulic/actions/runs/43358665350) contain these TRX durations:

| Row | November 9, seconds | November 13, seconds |
|---|---:|---:|
| Pipeline: literal-prefix-1600 | 131.392 | 183.879 |
| Pipeline: closing-first | 131.223 | 180.272 |
| Pipeline: literal-prefix-800 | 17.830 | 25.128 |
| Pipeline: range-prefix-800 | 21.390 | 30.056 |
| Pipeline: dag-domain | 7.422 | 9.656 |
| Owner: literal-prefix-1600 | 13.589 | 13.776 |
| Owner: closing-first | 7.371 | 10.224 |
| Whole class | 334.5 | 458.3 |

The owner measurement includes binder work; it does not isolate the coverage algorithm. The pipeline repeats binder walks through analysis and emission consumers.

## Cause and fix

For arm k, `BoundSites.Visit` carries k earlier exclusions. Previously, each call to `Append` copied the entire accumulated list. That costs O(k²) copies for one arm and O(n³) over n arms. Tables have the same mechanism. This affects production analysis and emission for large matches and tables.

The match loop dates to `1f7ba80c4` (July 23), before the performance test. The fix constructs one private list per arm or row, copies inherited guards once, and appends exclusions directly. Guard values, order, shadowing, and sibling isolation retain their existing semantics. This removes cubic copying; the explicit exclusion lists still require quadratic space and work over the whole match.

A local dotnet-trace sample at 400 literal arms attributed approximately 81% of inclusive samples to binder collection and 70% to `List<PathGuard>.AddRange`. These stack percentages overlap. Coverage derivation did not appear among the first 60 entries. Parsing took tens to hundreds of milliseconds in the scratch harness.

## Local measurements and limits

These are one-off Windows Release measurements, not CI assertions. The machine had competing test processes; elapsed times cannot identify an exact cross-commit slowdown. The scratch harness lives outside the repository and separates analysis from emission.

| Literal arms | Unfixed analyze + emit, seconds | Fixed analyze + emit, seconds |
|---|---:|---:|
| 400 | 9.168 | 1.249 |
| 800 | 44.709 | 2.425 |
| 1,600 | minutes in the full test | 5.810 |

The fixed closing fixture took 7.065 seconds in the harness. These figures establish a large improvement, not a Linux runtime forecast.

Allocation comparisons provide stronger cross-commit evidence than the noisy timings. Units below are MiB allocated, not peak memory:

| Fixture | November 9 code | November 13 code | Fixed November 13 code |
|---|---:|---:|---:|
| Literal, 200 arms | 2,306 | 2,475 | 104 |
| Literal, 400 arms | 17,645 | 18,914 | 273 |
| Table, 400 rows | 10,913 | 13,027 | 187 |

Doubling literal arms increased unfixed allocations about 7.7 times. The fixed input increased allocations about 2.6 times. `BoundSitesGuardCostTests.FirstMatchExclusions_GrowWithTheSquareOfTheArmCount` protects against cubic allocation growth for both matches and tables. Both cases failed on the unfixed source. They measure allocations on the current thread after warmup, independently of elapsed time.

## What changed between the CI runs

The runs used `a65030f74681247b658bd82ceef56b5dba210aa5` and `b393e6868c8f863866de5a4e7c10c272aab98600`. There are 24 intervening commits. The heavy fixture sources and their budgets did not change. `BoundSites.cs` did not change. Relevant changes include typed table coverage (#1345), return-path analysis (#1377), Option guards (#1378), and subsequent member and rejection analysis. They add or change consumers around the existing expensive walk.

At 400 literal arms, the newer source allocates 7.2% more than the older source. This establishes extra work, but does not explain the full 40% increase in elapsed time. No individual intervening commit was isolated.

Across 14,968 common TRX rows, elapsed time outside this class rose from 522 to 615 seconds (18%). For 28 other classes above two seconds, the median ratio was 1.07; individual ratios ranged from 0.01 to 3.61. Two small CPU-heavy classes rose 32–34%, and the unchanged `dag-domain` pipeline row rose 30%. These observations support runner or contention effects, but source changes also affect these controls. The precise contribution of runner speed, GC, and added walks remains unresolved; attributing all growth to one cause would exceed the evidence.

## Options, in priority order

1. **Remove cubic guard copying.** Low semantic risk; local 800-arm pipeline improved about 18 times. A rough 80–95% reduction in the four large pipeline rows would save 335–398 seconds of summed November 13 row time. This is an estimate pending Linux CI, not a forecast for the whole step: another class can become the critical path.
2. **Share binder results across consumers.** Potential further savings after the fix, but medium-to-high risk around scope, AST ownership, and cache lifetime. Profile again before this refactor. Coverage-result caches already exist and the work-count test checks their reuse.
3. **Reduce the full-pipeline stress sizes while retaining owner and growth checks.** Halving n could save roughly seven eighths of the old copying cost, or roughly three quarters of a purely quadratic cost. This loses the same end-to-end stress size unless another check retains it; it is not a free reduction in cost. No fixture or budget was changed here.
4. **Shard or split the heavy rows.** Can overlap serial work and reduce elapsed CI time. It does not reduce CPU or allocation cost. Another thread owns class splitting; this change does not move existing test files.

A small fix PR is warranted. The allocation regression checks run in CI; the profiles, historical comparisons, and Linux savings estimate are one-off evidence. A fresh Linux run must confirm the resulting CI cost.

## Validation record

The final Release run passed all 405 selected tests with exit code zero. The selection included the full value-match class, `BoundSites` tests, binder convergence, guarded-arm exhaustiveness, and typed tables. The unchanged pipeline rows took 6.394 seconds for `literal-prefix-1600` and 6.771 seconds for `closing-first`. `dag-domain` took 25.907 seconds under the concurrent machine load and remains outside this guard-copying fix. The TRX record is in the machine's temporary directory at `trulic-coverage-final/coverage-fixed.trx`.

Before the fix, the regression test allocated 24,424,120 and 186,901,136 bytes for matches at 150 and 300 arms. Tables allocated 24,256,152 and 186,568,728 bytes. After the fix, the corresponding match values were 837,920 and 2,568,736 bytes; table values were 676,048 and 2,246,064 bytes. The committed assertion separates these growth rates without a wall-clock threshold.
