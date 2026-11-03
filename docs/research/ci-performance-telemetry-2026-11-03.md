# Bounded CI performance observation

Integrated base: `f70c57ef77bf981260e31194454ccb7781b62c49` (#1300).
Both independent `suites` and `e2e` lanes retain their projects, coverage,
crash-dump handling, draft guards and final-gate dependencies. The suite closure
builds use separate steps so each measured build has a unique binlog.

## Activation and evidence contract

Sampling is active only from **2026-11-03 08:00 UTC to 2026-11-05 08:00 UTC**.
Set `CI_PERF_DISABLED: '1'` in both lanes to stop early. Their default is `'0'`.
If publication moves outside this window, change both epoch constants and the
boundary fixtures once before publication. The window never renews itself.
No schedule or additional hosted full-CI run is added.

Selected build/test steps use GNU time and fresh TRX directories. Metadata
records source revision, grid mode, execution context, runner image, CPU and
affinity, memory and cgroup ancestry, SDK/runtime and collector versions.
Missing, partial or unavailable measurements mean unknown, never zero.

CPU includes descendants whose usage reaches the timed shell through waits;
detached or unawaited children can escape it. RSS is a maximum process
high-water mark, not simultaneous tree memory. The helper records the returned status explicitly: GNU time reports `%x=0` on a signal even when it returns 143. A cancelled wrapper can leave status unknown. TRX row durations overlap and
cannot be added into wall time. GNU time block counts are not physical wait.
The wrapper retains GitHub's existing `bash -e` semantics, command output and
failure exit. Metadata failure does not prevent the command. Expiry clears the
extra arguments. Evidence upload uses `always()` and cannot fail a workload gate.

Builds add `ReportAnalyzer` and uniquely named binlogs with `ProjectImports=None`.
The helper explicitly disables full environment logging. MSBuild still records
used environment values and build properties, so raw artifacts remain private
and expire after three days. [MSBuild's binary-log documentation](https://github.com/dotnet/msbuild/blob/main/documentation/wiki/Binary-Log.md)
explains these limits. Inspect Csc/analyzer/generator, restore/download and copy
spans without adding nested or parallel task durations as wall-time shares.
Other jobs retain their existing step API timings:

```sh
gh api --paginate repos/trulic/trulic/actions/runs/41547212622/jobs \
  > artifacts/ci-performance-telemetry/41547212622-jobs.json
```

## Local source and environment

The [selected hosted job](https://github.com/trulic/trulic/actions/runs/41547212622/job/125625612006)
uses Ubuntu 24.04, SDK **10.0.403**, runtime **10.0.14**, and coverage **18.12.0**
on runtime **8.0.33**. Local Linux uses those versions. GNU time's package is
1.9-0.2build1; trace is 10.0.750501. The existing SDK was reused. Only the missing
runtime and trace tool were installed in project-scoped artifact tooling with
native ext4 backing; no system SDK or global WSL configuration changed.

Docker Desktop starts successfully and reports cgroup v1; no containers were
changed. Experiments instead use a temporary root-created WSL v1 process scope.
Descendants verify quota **200000/100000**, memory **8589934592** and memsw
**8589934592**. CPU affinity remains 20 logical CPUs: this is a two-core CPU
budget, not two pinned host cores. WSL has an i9-13900H host, approximately
16 GiB guest memory and kernel 5.15.133.1. The source filesystem is the Windows
mount, unlike hosted Linux storage. These are local comparisons, not hosted
latency predictions.

The original user systemd request did not enforce limits. The resource helper
now reads v1 or v2 paths and tighter ancestors, rejects unknown limits, and
has CI tests with two exact acceptances and nine exact refusals. The old v2-only
helper demonstrably fails inside the same correctly constrained v1 scope.

Unmodified main reproduces all **72/12152** Windows failures, with identical
identities and outcomes to the original telemetry-head run. Verified LF
conversion and forced rebuild remove 62 failures. The remaining ten compare
Windows-produced CRLF output against LF expectations. Linux passes all 12152.
Cross-OS display identities are not identical: 278 rows have changed parameter
displays, including newline escaping and truncation. No cross-OS timing claim
uses these populations. Conversion hashes and complete failures are preserved;
no unrelated Windows repair is included.

## Measured helper overhead

Release, sampled grids, covered `PatternPositionGridTests`, two-CPU budget and
8 GiB memory. Four sequential A/B/B/A runs execute **1515 passed rows each**;
the independent TRX comparer confirms identical full identities and outcomes.
Both arms write TRX as a population witness and use the same coverage command.

| Order | Helper | Wall seconds | User CPU seconds | System CPU seconds |
|---|---|---:|---:|---:|
| A1 | Off | 119.10 | 178.28 | 6.70 |
| B1 | On | 148.88 | 217.39 | 6.73 |
| B2 | On | 179.88 | 280.78 | 9.94 |
| A2 | Off | 182.34 | 273.90 | 10.03 |

Means are 150.72 seconds off and 164.38 on: **9.1% slower observed**. Large
within-arm drift prevents a reliable causal estimate from four runs. Do not
present this as a measured full-CI penalty or gain. The candidate's outer/inner
timers isolate 0.75 and 0.57 seconds around the workload. Those boundary costs
include a fresh environment capture each time. This first trial predates the final package/hash metadata probes, explicit status capture and broad-environment-log suppression. Shared TRX costs and
incremental binlog/analyzer-report/upload costs are not isolated by this trial.

A matched native one-second workload checks the final wrapper separately:
A1=1.00s, B1=1.37s, B2=1.05s, A2=1.00s; all outputs and exits match.
The outer/inner timers show approximately 0.37s for a fresh environment capture
and 0.05s for a later step (0.01s timer resolution). This isolates wrapper and
metadata cost, not TRX, binlog, analyzer-report or upload cost. It is a small
local measurement, not a whole-CI prediction.

A five-second pretrial Linux sample shows the only pre-existing dotnet process
stopped with unchanged CPU, and approximately 0.06% guest CPU activity. Later
Windows CPU-delta samples detect active test runs. Their existence alone was
not treated as load. Residual host activity, CPU placement, caches, frequency
and test ordering remain limitations. Source patches, command hashes, binlogs,
versions, raw timings and every TRX row remain under the ignored artifact root.

## Bounded profile

A 30-second sampled-thread-time and GC trace attaches to the testhost descended
from the selected covered command. All 1515 rows pass. TRX places the first
selected test at 08:40:03.821Z, after the capture window beginning at
08:39:22.216Z. This capture measures **startup/discovery**, not steady row cost.
It includes `TypingCorpus.Build`, `EmittedProgramCorpus.Build`, file reads,
waits, startup callbacks and unresolved symbols. It does not establish xUnit
execution overhead, Roslyn's whole-suite CPU share, or collector attribution.

During capture, logical rchar grows 141219 to 27456597 and kernel read_bytes
2080768 to 24563712. These are different counters; neither establishes host
physical wait. Task-delay accounting is disabled and kernel user_events is
unavailable. A separate Windows test run overlaps later timing. The workload
finishes successfully, but its 346.03 seconds is not a clean overhead estimate.
The controller was stopped before it could launch an uncontrolled timing pair.
A second capture waits for the first passed selected test before attaching.
TRX verifies its 30-second window falls within selected-case execution. Both
profile and control execute the same 1515 raw test IDs, names and outcomes.
The profiled run takes 99.56s (158.58 user/6.26 system CPU seconds); its control
100.41s (162.61/5.30). One pair cannot resolve profiling overhead or a gain.
No other SDK/test activity was observed before launch or before the control;
Windows UI/system activity remained, including a 29% formatted host-CPU sample.
This is a diagnostic comparison with residual noise, not an idle-host claim.

Steady working stacks include Roslyn `MethodCompiler.CompileNamedType` (12.14%)
and `BindMethodBody` (8.54%) inclusive among all sampled thread time. These
nested values must not be added. Waits are prominent; this sampler is not an
exclusive CPU partition. The selected harness reaches Roslyn binding/compilation;
the startup trace separately identifies eager corpus enumeration. The collector
runs in another process, so its whole cost is not assigned by a testhost trace.
During steady capture, logical rchar increases by 190625 while kernel read_bytes
stays at 24580096. Cached/logical IO and host physical wait remain distinct.

## Reproduction and remaining confirmation

`eng/ci-performance/abba.sh` accepts baseline/candidate command scripts and a
fresh output directory. Run it inside verified v1/v2 two-CPU/8-GiB controls.
Set `TRULIC_GRIDS=sampled` (or explicitly `full`) and `TZ=UTC`; restore and build
Release first. Each script writes fresh TRX beneath `$CI_PERF_RESULTS` and
preserves failure exit. The helper records source/patch/script identities and
stops on workload failure or changed populations. Use the matched SDK/runtime
and collector versions rather than an unpinned generic SDK image.

```sh
bash eng/ci-performance/abba.sh baseline.sh candidate.sh artifacts/ci-performance-telemetry/trial-01
dotnet run eng/ci-performance/compare.cs -- baseline-trx-directory candidate-trx-directory
```

Local reproduction scripts, bootstrap commands and resource launcher are in
`artifacts/ci-performance-telemetry`; the evidence index is
`artifacts/ship-plan-ci-telemetry/validation.md`. Shell contracts execute in the normal workflow-gates job. The comparer includes raw test IDs so truncated display names cannot hide a changed case. Red demonstrations cover swallowed exits, accepted
population drift, metadata failure, v1 refusal and broad environment logging.

Cache activation remains off. The observed hosted restore is only 11 seconds
from one run, not a stable baseline. A useful trial must beat lookup, download,
decompression and amortized save costs while preserving restore and cold proof.
For one lane, a bounded `actions/cache@v4` NuGet trial can use
`~/.nuget/packages`, no prefix fallback, and key
`nuget-trial-v1-${{ runner.os }}-${{ runner.arch }}-${{ hashFiles('global.json', 'nuget.config', 'src/**/*.csproj', 'src/**/*.props', 'src/**/*.targets') }}`.
Record hit/miss, archive size and action costs on the next ordinary miss/hit
runs; do not dispatch full CI. There are no NuGet lockfiles.

Evaluate `artifacts/z3-feed` separately with OS/architecture and
`src/Z3Acquisition.targets` checksum/version inputs; preserve checksum validation
on hits. An npm trial caches only `~/.npm`, keyed by OS/architecture, actual Node
version and `vscode-extension/package-lock.json`, retaining `npm ci`. Neither
candidate has matched cost evidence. Never cache bin/obj, test or proof results.
All original restore, checksum, coverage, mutation and cold proof gates remain.

Local Release/UTC/sampled validation passes unit (12152), LSP (1078), CLI (266)
and testing-framework (111) projects. The covered E2E run passes 47370/47372;
its two new documentation-gate failures are fixed, and all 3521 affected gates
pass after rebuild, including the added shell-pin cases. Unaffected E2E evidence
is retained; no runtime/compiler behavior changes follow that run.

Parent owns independent review and publication. No PR, push, hosted full-CI
trigger or merge occurs in this implementation phase. Review rounds used: zero.
The ordinary-run two-day observation and any justified hosted cache confirmation
remain pending. No full-CI speedup is claimed.