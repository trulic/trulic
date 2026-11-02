# Local performance follow-up

Continues [the first measurement round](local-ci-performance-2026-11-02.md), on the same unchanged main SHA `5a3c3a373d6de819a74b0aba5549a9073b94010b` and local Windows machine. No GitHub workflow was dispatched. Trials use Release, sampled grids, and no coverage collector unless explicitly stated. These are measurements on a shared workstation, not hosted-runner speedup predictions.

## Concurrency: no demonstrated latency win from a lower limit

The selected population is six complete classes: `PatternPositionGridTests`, `EmittedCodeInferenceGateTests`, `CitationIntegrityTests`, `WorkflowMutationHonestyTests`, `RoundedResultSlotGridTests`, and `QualifiedPatternHeadIdentityE2ETests`. The runner accepts `-- xUnit.MaxParallelThreads=N xUnit.DiagnosticMessages=true`, as documented in [xUnit's RunSettings reference](https://xunit.net/docs/config-runsettings#maxparallelthreads).

| Order | Worker limit | Wall seconds | Sampled descendant CPU seconds | Maximum overlapping class spans |
|---|---:|---:|---:|---:|
| 1 | 20 | 112.25 | 649.83 | 6 |
| 2 | 4 | 120.55 | 466.34 | 4 |
| 3 | 4 | 117.99 | 534.39 | 4 |
| 4 | 20 | 117.99 | 662.95 | 6 |

All four runs exit zero with exactly 9,746 passed tests, no failures/skips, and matching sorted TRX identity/outcome hashes: `74b987ec9b68d50d5c4a3785a18512c4113e38c9d9c4dda19440aaca7f76fb2e`. Class-span overlap, derived from each class's first/last TRX timestamps, corroborates that the settings change scheduling. A 20-worker limit allows all six selected classes to overlap; this is not a test of 20 simultaneously executing classes.

Mean wall times are 115.12 seconds at 20 and 119.27 at four. Mean sampled CPU falls from 656.39 to 500.37 seconds. Lower concurrency reduces contention but introduces queue time; two repetitions per setting do not establish significance. Keep the current setting for now. These observations do not settle full-suite or four-core hosted-runner behavior.

## Allocation and GC in the inference gate

`dotnet-counters` and `dotnet-trace` version 10.0.750501 attach only to the test host descended from the measured command. The first capture runs all 599 `EmittedCodeInferenceGateTests` cases successfully. It exits zero, as do both diagnostic tools. Its wall time is 101.55 seconds, including profiling overhead.

The 100 one-second runtime-counter samples report approximately 17.53 GB of allocation-rate increments, eight generation-2 collections, and 1,326 ms of GC-pause increments. Managed heap size peaks at 368.84 MB. These are counter observations over the capture window; they exclude unobserved startup and do not assign allocations to particular methods. GC pauses are a small fraction of captured wall time. Concurrent GC CPU is not measured by pause duration, so this does not exonerate every GC cost.

The initial trace collector says it completes, but `dotnet-trace report` refuses the file with `System.FormatException: Read past end of stream`. That trace cannot support stack-attribution claims. A second capture stops after 35 seconds while the process remains alive and produces a readable report. All 599 tests still pass with the same reported identities/outcomes.

The readable capture uses `dotnet-sampled-thread-time,gc-collect`. Its all-thread totals are dominated by idle/waiting threads. These percentages are not percentages of CPU spent waiting, nor proof of thread-pool starvation. No Roslyn-versus-Trulic CPU percentage is inferred from them. Direct stage timers provide the next measurement instead.

## Counted repetition in host compilation

A temporary wrapper instruments 185 unqualified `CSharpCompilation.Create` call sites in 131 E2E source files. It runs the complete pattern-position and inference-gate classes: 2,114 passed tests, exit zero, with the same reported identities/outcomes as their subset in the concurrency run.

The fingerprint includes ordered syntax text and file paths, text encoding/checksum kind, equal parse and compilation options, and the identities/order of shared metadata-reference objects. Assembly name is recorded separately. It deliberately does not equate independently created metadata references; counts can therefore understate reusable content. These observations cover E2E-owned direct calls, not production verification-pipeline compilations or every compiler invocation in the solution.

| Measured caller | Calls | Distinct inputs excluding assembly name |
|---|---:|---:|
| PatternPositionGridTests.HostRefusals | 1,053 | 794 |
| EmittedProgramCorpus.Compile | 298 | 298 |
| Inference gate's negative/control fixtures | 3 | 3 |
| Total | 1,354 | 1,095 |

There are 167 repeated pattern-grid input groups: 92 appear three times and 75 appear twice. This gives 259 calls beyond the first occurrence. Every actual full compilation identity is distinct because the pattern helper creates a new GUID-based assembly name. The fingerprint alone does not prove assembly names are irrelevant to every future fixture.

`HostRefusals` emits a PE only to read diagnostic codes; it does not load that PE. This makes its repeated input groups a concrete candidate for scoped reuse. Keep every test row and re-run Trulic analysis/emission so the generated-input key still changes when code generation changes. Before accepting reuse, prove that an altered source/options/reference input misses the cache and that both accepted and refused host programs retain their complete results. Do not replace `Emit` with `GetDiagnostics` merely because both return diagnostics: they are different compiler stages.

The wrapper does not demonstrate repeated Roslyn input in the inference corpus. A broad cache is therefore not justified by these measurements. All source edits from this count experiment are restored byte-for-byte and the original project builds successfully afterward. Probe source, patches, backups, results, and commands are retained as investigation artifacts, not shipped code or CI gates.

## Direct stage attribution: the inference walk dominates

A separate temporary probe adds stopwatches around the inference gate's existing calls. It preserves their order, return values, and assertions. All 599 tests pass with the same identity/outcome hash as both diagnostic runs. Process exit is zero. Calling-thread allocations use `GC.GetAllocatedBytesForCurrentThread`; they exclude allocations on worker threads. Timer/closure overhead and this single local observation limit precision.

These four outer stages are disjoint across the 298 corpus programs:

| Stage | Calls | Summed seconds | Calling-thread allocation, GiB |
|---|---:|---:|---:|
| Build and validate the Roslyn compilation | 298 | 7.164 | 3.171 |
| Walk host syntax and query semantic information | 298 | 52.369 | 11.043 |
| Emit again with the conversion recorder | 298 | 3.881 | 1.820 |
| Compare recorded conversions | 298 | 0.008 | 0.002 |

The entire command takes 67.74 seconds; summed TRX test time is 63.47 seconds. The walk accounts for approximately 82.5% of that test time in this run. The three remaining tests are control/refusal fixtures and do not enter these corpus stages.

Nested stages inside compilation preparation include Trulic analysis (1.474 seconds), emission (1.323), C# parsing (0.691), and Roslyn diagnostics (3.465). These are already included in the outer compilation total and must not be added to it. Trulic parsing across both corpus passes totals 0.184 seconds. The second emit pass is real repeated preparation, but the semantic walk is substantially larger.

The largest single walk is `dogfood:Trulic.Compiler`: 15.91 seconds and 4.64 billion calling-thread allocated bytes. The verification execution and verification corpora take another 7.17 and 6.69 seconds respectively. Optimizing parsing or the conversion-comparison error text would therefore miss the observed dominant cost.

The next optimization target is [HostInference.Violations/Classify](https://github.com/trulic/trulic/blob/5a3c3a373d6de819a74b0aba5549a9073b94010b/src/Trulic.Compiler.Tests.E2E/EmittedCodeInferenceGateTests.cs), which walks expressions and asks the semantic model for symbols and conversions. An alternative traversal must preserve the full violation set, including implicit conversions, generic inference, open type parameters, and the host-implementation exclusion. Compare against the existing implementation on the full corpus and deliberate violating fixtures before replacing it. Keep every gate and corpus row.

## Exact query attribution

A final separate run times the semantic-model calls inside the walk. It exits zero with all 599 tests passed and the same reported identity/outcome hash. Instrumentation adds closures and counters, so its command time is not a candidate speedup measurement.

| Query | Calls | Summed seconds inside query | Calling-thread allocated bytes |
|---|---:|---:|---:|
| GetConversion(expression) | 1,095,844 | 52.610 | 11,815,098,360 |
| GetSymbolInfo(invocation) | 49,658 | 0.461 | 40,821,168 |
| GetSymbolInfo(open type-parameter candidate) | 298 | 0.002 | 74,120 |
| GetTypeInfo(open type-parameter candidate) | 1 | 0.0005 | 40 |

This is the strongest actionable finding: repeated conversion queries dominate this gate. It does not establish that Roslyn is intrinsically slow, or that the same share holds across all E2E classes. Prototype a traversal that obtains conversion information in bulk, such as walking bound operations at the appropriate roots, then compare its complete violation set with the current implementation. This is a design candidate, not a demonstrated equivalent implementation or measured speedup.

All temporary query and stage probes are removed, source status in the measurement worktree is clean, and the restored project builds with zero warnings/errors. No product or workflow change is retained. Evidence, commands, wrapper scripts, temporary patches, original-source backups, TRX, counters, and traces are archived at `C:/Dev/trulic/artifacts/local-ci-performance-followup-2026-11-02.zip`. The two diagnostic tools and the psutil installation are excluded from the archive; their versions are recorded above and in the first report.
