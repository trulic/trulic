# Mutation report migration — 2026-11-02

Production delivery is authorized under ship-plan. Final validation remains in progress.

## Source and ownership

Checkout: `t3-49191277`; branch: `t3/integrate-mutation-report-policy`.
Inherited base: `49c778a4862b6f46fba1bb7a68b7c937fe5427be`.
Current base: `cdc204bda3731f7097995487c475b07d9b3b3b09`, with an identical source tree.
The spike checkout remains read-only and retains its original report and evidence.

`Trulic.BuildTools` owns the command and adapter. This small executable avoids CLI, LSP, verification-execution and solver dependencies. Its policy uses the normal source generator and joins normal docs, formatting, coverage and mutation gates. Verification tests copy it into the dogfood corpus.

The workflow builds the executable, then invokes the entry point that fresh-process tests exercise. Grid rows call the same synchronous adapter. Trulic owns vocabulary, completeness, marker predicates, threshold precedence, write permission and badge/target classification. C# owns scanning, shape validation, counting, formatting and files.

## Corrected behavior and output parity

The original compiler aggregate accepts Killed plus Pending; Runtime rejects it. The replacement shares validation and refuses mixed incomplete statuses and malformed shapes. The grid gains mixed Pending, mixed unfamiliar status and malformed-report axes, crossed with all existing axes. Expectations remain independent of policy output.

Ignored evidence lives under `artifacts/mutation-report-migration`. `integration.json` preserves separate stdout, stderr, summary and README: 18 unchanged-input cases match exactly; six mixed-status cases intentionally differ. For success with Pending, the baseline writes the README and exits zero, while the candidate refuses and preserves it. This is the baseline-red reproduction.

A temporary test passed all 660 archived full output tuples. Its contract run has three unrelated structural failures because the command changed during execution, so that run is not final-head validation. The temporary test is retained as `.txt` evidence and removed from permanent tests. Three compact independently captured contract tuples remain permanent; Python policy does not ship.

The final focused run passes 1,230 tests, with zero failures (exit zero). Full sampled E2E, affected projects, red controls, ABBA and hashes will be recorded before publication.

## Integration findings and limits

The normal mutation gate found two parameter-swap survivors in a redundant completeness wrapper. The wrapper now takes only inputs that its predicate needs. It also exposed a missing overlap boundary row, which was added. These are gate findings, not accepted survivors.

WSL Ubuntu 24.04 initially has no SDK. The official installer placed SDK 10.0.403 under ignored evidence; no VM was installed. Linux validation follows the Windows runs without concurrent writes to build outputs. Linux CI remains required before merge. The three inherited Windows diagram/newline failures belong to the user's separate repair thread.

Performance claims remain limited to measured local test commands. Other machine activity can affect timings. No whole-CI saving is claimed.

## Matched workflow-filter measurement

The sequential ABBA run uses `FullyQualifiedName~Trulic.Compiler.Tests.E2E.Workflow`, Release and sampled grids. All four samples execute 1,629 passing identities with outcome hash `e87116b7c734ac32681011457125208eef585e9236fbb994514d63326d3c5e55`. Only the original 660 aggregate cells use frozen Python on A; new correctness cases and all other workflow tests use final code on both sides. This isolates aggregate launch removal while retaining the current workflow filter. The temporary hook is removed and the project rebuilt afterward.

| Sample | Wall seconds | Exit | Passed |
|---|---:|---:|---:|
| A1 | 111.835 | 0 | 1629 |
| B1 | 65.474 | 0 | 1629 |
| B2 | 47.236 | 0 | 1629 |
| A2 | 81.112 | 0 | 1629 |

The instrumentation build takes 8.99 seconds; the restore build takes 5.19 seconds. These are warm builds, not cold setup. Each sample retains its complete process command, counters, identities, sampled CPU, memory, I/O and raw console output. The spike report retains earlier measurements. Concurrent work affects these local timings; they do not estimate whole-CI savings.

## Red controls

Each control changes one policy function, runs the complete 1,155-cell aggregate grid, then restores source. The restore writes a fresh timestamp and rebuilds the project before green validation. Raw TRX and exact identities remain beside each control.

- publication: exit 1, 1155 executed, 366 passed, 789 failed.
- completeness: exit 1, 1155 executed, 495 passed, 660 failed.
- fault-mapping: exit 1, 1155 executed, 231 passed, 924 failed.

A later output sweep found a badge-rounding defect in the prototype: scaled `Math.Round` disagrees with Python for some binary midpoint values. `BadgePercentage_RoundsTheBinaryValue` pins the expected complete strings. The final record will include its baseline-red and corrected runs. Publication fixtures also cover LF, CRLF, lone CR and a UTF-8 BOM, preserving input behavior without normalizing actual output in assertions.

## Complete Windows project pass

All commands complete without an aborted test host. Their raw counters, identities, failure messages and logs remain in `validation-summary.json` and per-project folders.

| Project | Passed | Failed | Total | Exit |
|---|---:|---:|---:|---:|
| full-e2e | 45534 | 3 | 45537 | 1 |
| compiler | 12077 | 74 | 12151 | 1 |
| verification | 3010 | 5 | 3015 | 1 |
| cli | 266 | 0 | 266 | 0 |
| lsp | 1056 | 22 | 1078 | 1 |
| analyzers | 69 | 0 | 69 | 0 |
| testing | 111 | 0 | 111 | 0 |

The three E2E failures exactly match the inherited list. Compiler, Runtime, LSP and verification production source and compiler/LSP test source are unchanged from the base (`git diff --quiet` over those paths succeeds). Additional failures in these projects still require platform comparison; they are not silently counted as passes. The two dogfood corpus assertions are included in the verification run.

The percentage regression runs against the unfixed adapter: five executed, three fail and two pass (exit one). The replacement uses fixed-point formatting of the binary value and removes trailing fractional zeros. The nonincremental production tooling build completes in 7.938 seconds with warm restore caches (exit zero). Final E2E rechecks the fix.

## Final Windows checks

The final complete sampled E2E run exits one: 45,542 executed, 45,539 pass and the same three inherited failures. All five percentage regressions pass in this run. A later command-binding selection passes all eight cases (exit zero), including missing/unknown arguments and the Runtime workflow command. Canonical formatting check exits zero.

The Linux SDK bootstrap is complete. The existing Windows worktree `.git` pointer uses a Windows absolute path, which WSL Git cannot read. During Linux validation only, the pointer uses the equivalent relative path; both Windows and WSL Git resolve the same prepared checkout. The launcher restores the original pointer afterward. No additional checkout or VM is created.

The source/configuration manifest SHA-256 is `6fa6c770ad82673eb3c596a03daf13be3826ce321a6338eb8a38ba2c86a79ae3`; per-file raw hashes live in `source-manifest.json`. Final diff hashes follow the review and Linux validation.
