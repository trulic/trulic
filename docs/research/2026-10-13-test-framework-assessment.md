# Test framework assessment

Date: 2026-10-13. Branch: `spike/test-mutation-performance`. This is a source assessment, not a framework benchmark or migration.

TUnit merits a bounded comparison. First tune the existing xUnit v2 path, then compare xUnit v3 4.0.2 with MTP and TUnit under JIT. Retain work on repeated compilation and mutation setup: a framework change cannot remove those costs. The [performance spike](2026-10-13-test-mutation-performance.md) establishes the measured opportunities and their limits; it does not establish a framework speedup.

## What each option changes

| Option | Relevant mechanism | Assessment for Trulic |
| --- | --- | --- |
| Existing xUnit v2 | Deferred theory discovery and bounded collection concurrency | Lowest-cost improvement for focused checks; establish the baseline first. |
| xUnit v3 4.0.2, JIT | Executable test host, MTP support, optional full test-case parallelism | Useful control for runner and scheduling gains before attributing them to TUnit. |
| TUnit, JIT | Generated discovery and invocation; tests parallel by default | Credible candidate for focused startup and large independent theory grids. |
| Native AOT | Ahead-of-time executable | Unsuitable as the initial comparison for dynamic emit-and-execute tests. |

Trulic pins xUnit 2.9.3 and its Visual Studio runner 2.8.2 in [Directory.Packages.props](../../src/Directory.Packages.props). This stack supports `PreEnumerateTheories`, `MaxParallelThreads`, and conservative/aggressive scheduling. The [xUnit runsettings reference](https://xunit.net/docs/config-runsettings) defines these controls. The spike already measures deferred theory discovery for one focused check; preserve row-level discovery for mutation coverage until equivalence is demonstrated.

xUnit v2 runs collections concurrently but serializes tests within each collection. By default a class is a collection, so a large theory in one class cannot use full case concurrency. xUnit v3 package versions 4.0+ add `parallelMode: all`; the default remains `collections`. [Parallel execution](https://xunit.net/docs/running-tests-in-parallel). Use 4.0.2 for the comparison: it fixes cases incorrectly crossing between sequential and parallel execution. [4.0.2 release](https://xunit.net/releases/v3/4.0.2). Version 4.0 defaults to MTP v2 support. [4.0 release](https://xunit.net/releases/v3/4.0.0).

TUnit generates discovery and invocation code for normal JIT builds; Native AOT is an additional deployment choice. Generated discovery avoids runtime reflection at startup, but this does not prove the cost of Trulic's data generation or test bodies disappears. [Engine modes](https://tunit.dev/docs/execution/engine-modes/). Its default parallel execution needs a cap for compilation-heavy grids; TUnit provides global and scoped limits. [Parallel controls](https://tunit.dev/docs/execution/parallelism/).

The E2E suite compiles emitted C# and loads the result with `Assembly.Load` and `AssemblyLoadContext.LoadFromStream`. See [IntrinsicReceiverGridTests](../../src/Trulic.Compiler.Tests.E2E/IntrinsicReceiverGridTests.cs). Native AOT excludes dynamic assembly loading, so the existing execution contract requires JIT or a separate process design. [Native AOT limitations](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/#limitations-of-native-aot-deployment).

## Migration and mutation constraints

The cost extends beyond replacing attributes. [XunitDiscovery](../../src/Trulic.Compiler.Tests.E2E/XunitDiscovery.cs) directly uses v2 discovery APIs, including `Reflector` and `LongLivedMarshalByRefObject`. xUnit v3 removes those APIs and changes test projects into executables. [Migration guide](https://xunit.net/docs/getting-started/v3/migration). [GateProvenanceAudit](../../src/Trulic.Compiler.Tests.E2E/GateProvenanceAudit.cs) independently derives classes from `FactAttribute`; [CustomFactFixture](../../src/Trulic.Compiler.Tests.E2E/CustomFactFixture.cs) proves subclassed attributes remain visible. A migration must retain independent discovery checks, custom-attribute coverage, assertion-exception handling, theory population, and disposal behavior.

The verification suite deliberately disables parallel execution in [AssemblyInfo.cs](../../src/Trulic.Verification.Tests/AssemblyInfo.cs). Preserve that constraint in either framework. Increasing case concurrency elsewhere can increase simultaneous Roslyn compilations and memory pressure; treat throughput as a measurement, not a default-parallelism promise.

Stryker's current [configuration reference](https://stryker-mutator.io/docs/stryker-net/configuration/#test-case-filter-string) says `test-case-filter` cannot be used with current xUnit v3 and TUnit MTP runners because they do not expose `--filter`. Their native filtering syntax is therefore not a drop-in replacement for the focused mutation command.

The March 13 [MTP announcement](https://stryker-mutator.io/blog/stryker-net-mtp-runner/) describes a persistent runner, but also says per-mutant individual-test selection was incomplete. That describes the 4.13 preview. Exact installed 5.0.0 MTP source was not retrieved here, so this report does not assert that limitation still holds. Verify selected test sets and coverage behavior on 5.0.0 before ranking mutation throughput. A faster ordinary test command does not establish a faster or equivalent mutation run.

## Bounded comparison

Use isolated candidate projects or worktrees. Do not migrate the repository to obtain the measurement.

1. Compare current xUnit v2, tuned xUnit v2, xUnit v3 4.0.2 with MTP, and TUnit JIT. Pin all versions and record runner configuration.
2. Use an existing focused check, a complete expensive theory grid, and a bounded compiler mutation target. Keep input source, assertions, logical rows, and mutation scope identical.
3. Measure clean and incremental builds separately from discovery, first-test latency, execution, and complete command time. Alternate fresh processes across candidates and record repeated medians, spread, CPU, peak memory, and GC activity.
4. Compare equivalent concurrency caps, such as one, two, and four concurrent operations. Include each framework's best safe setting as a separate result. Retain verification serialization.
5. Derive expected logical rows independently from grid axes. Assert exact discovered and executed populations, outcomes, duplicate identities, and report-summary consistency. Raw framework IDs can differ; compare stable logical identities.
6. Inject assertion failures, empty data, skipped rows, and setup/disposal failures. Confirm nonzero exits and the exact corresponding population and outcome changes. A green run with missing rows fails the comparison.
7. Compare every mutant identity and outcome, static flag, and mapped coverage set. Report any unavailable filtering or per-test coverage as a separate capability difference; do not present a smaller workload as a speedup.

Adopt a framework change only after it improves the relevant local and CI commands while preserving these contracts. Keep reusable measurement code in the gated benchmark project, as required by the [testing guide](../agents/testing.md#probes-and-diagnostics). No tests, builds, or benchmarks ran for this assessment; the report cites existing local evidence and primary documentation.
