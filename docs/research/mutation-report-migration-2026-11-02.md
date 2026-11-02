# Mutation report migration — 2026-11-02

The implementation is integrated locally. Production delivery remains subject to independent review and the remaining validation below.

## Scope and source

Checkout `t3-49191277`, branch `t3/integrate-mutation-report-policy`.
Inherited SHA `49c778a4862b6f46fba1bb7a68b7c937fe5427be` and current base `cdc204bda3731f7097995487c475b07d9b3b3b09` have identical source trees. Implementation commit `c0d3a62a106cb7b8a9039f4c647f1bd5c1f99a40` precedes the R1 repair.

The previous spike checkout remains read-only. Its report and ignored `mutation-policy-spike` artifacts retain the original performance evidence. This migration's complete logs, TRX, full output tuples, commands, samples, and source manifests are ignored under `artifacts/mutation-report-migration`; no frozen Python policy ships.

`Trulic.BuildTools` owns the executable and adapter. It avoids CLI, LSP analyzer, verification-execution and solver dependencies. The workflow builds this executable and invokes the same entry point as fresh-process tests. Grid rows call the same synchronous adapter. No pool, cache or worker protocol is introduced.

Trulic owns status vocabulary, completeness predicates, marker validity, fault precedence, publication permission and badge/target classification. C# owns scans, schema shape checks, counts, numeric formatting and filesystem effects. Runtime and compiler reports share parsing and status validation. Source revision, main-only publication, nonforced push, matrix cancellation/no-fail-fast, artifact separation and config threshold ownership remain gated.

## Correctness and independent contracts

The old compiler aggregate accepts Killed plus Pending. The replacement refuses it. Malformed shapes also refuse without a traceback. Fresh-process evidence `integration.json` retains separate stdout, stderr, summary and README: 18 unchanged-input cases match exactly; six mixed-status cases intentionally differ. The success/Pending baseline exits zero and writes the README; the candidate exits one and preserves it.

All 660 archived full output tuples passed a temporary differential test. Its run has three structural failures because the workflow command changed during execution; it is not a final gate. The temporary test remains only as `.txt` evidence. Three compact independent full tuples remain permanent. Actual outputs are never normalized in comparisons; only expected platform line endings are adapted.

Round1 found R1: twenty complete shards hide an extra rejected report. A fresh-process probe reproduces six erroneous exit-zero writes. Eight new xUnit whole-output rows run against unfixed code: seven fail and one passes. The fix counts every discovered file before parse and requires both discovered-report and complete-shard counts to equal the matrix size. New refusal text avoids the contradictory “only20/20” explanation. The expanded cross has15 report states×5verdicts×11markers×3scores=2475 cells, including extra and duplicate malformed, incomplete, unscored and complete reports. The fixed focused selection passes2575/2575 (exit zero).

A separate formatter regression exposes scaled Math.Round's disagreement with Python for binary values such as65.45 and65.55. Five cases execute: three fail before the fix; all five pass in the subsequent full E2E run. Fixed-point formatting preserves the original percentage string. Fresh-process fixtures also cover summary append, refusal, LF/CRLF/lone-CR inputs, UTF-8 BOM, environment, working directory and argument rejection. Exact Runtime errors and the9-state vocabulary mapping remain independent assertions.

## Normal integration and red controls

The module joins normal root source discovery, source-generator builds, dogfood verification/coverage, canonical formatting, mutation baselines and generated docs. No module exemption or analyzer suppression is added. The full native build verifies1098 rows and retains one inherited excluded Email refusal (1099 total, exit zero). The R1 declaration produces five variants, zero survivors;13 accepted variants belong to the existing baseline. Generated docs are refreshed normally. Earlier native runs exposed two wrapper parameter-swap survivors and one missed overlap boundary; the wrapper inputs and oracle rows were corrected before the passing runs.

Each policy control restores source with a fresh timestamp and rebuilds before green validation:

| Control | Executed | Passed | Failed | Exit |
|---|---:|---:|---:|---:|
| publication | 1155 | 366 | 789 | 1 |
| completeness | 1155 | 495 | 660 | 1 |
| fault-mapping | 1155 | 231 | 924 | 1 |
| status-mapping-red | 1 | 0 | 1 | 1 |
| status-mapping-green | 1 | 1 | 0 | 0 |
| rounding-regression-red | 5 | 2 | 3 | 1 |
| r1-red | 8 | 1 | 7 | 1 |
| r1-green | 2575 | 2575 | 0 | 0 |

## Matched sequential performance

Both ABBA rounds use Release, sampled grids and the actual workflow filter `FullyQualifiedName~Trulic.Compiler.Tests.E2E.Workflow`. On A, only the original four report states use frozen Python in RunAggregate:660 grid rows plus3 permanent tuple calls. Other rows use the candidate on both sides. B uses the in-process adapter throughout. Each round uses one built test binary; temporary hooks are removed and rebuilt afterward.

| Round | A1 seconds | B1 seconds | B2 seconds | A2 seconds | Passing identities per sample |
|---|---:|---:|---:|---:|---:|
| Pre-R1 | 111.835 | 65.474 | 47.236 | 81.112 | 1629 |
| Final R1 | 128.171 | 97.251 | 97.193 | 126.683 | 2968 |

Pre-R1 identity/outcome SHA-256: `e87116b7c734ac32681011457125208eef585e9236fbb994514d63326d3c5e55`.

Final R1 identity/outcome SHA-256: `56f73519a9644c8d853bf4faf6178fcacba24b51fb06591fc9f6d1e7363c70dc`.

Repeated process launches are a demonstrated cost; these results do not attribute Python CPU specifically. Sampled process-tree CPU, memory and I/O are observations, not exact accounting. Concurrent machine activity affects timings. This does not estimate whole-CI savings or claim a faster single production invocation.

The warm nonincremental production build takes7.938 seconds, exit zero. The initial WSL tooling build takes146.759 seconds with a fresh Linux package cache. The official SDK bootstrap downloads240,199,984 bytes; its elapsed time was not instrumented. Warm measurement/setup rebuild logs remain separate from sample walls. The production aggregate now pays a one-time SDK/build cost.

## Complete project validation

The Windows project runs complete without aborted hosts. Counts remain failures, including those outside the migration:

| Project | Passed | Failed | Total | Exit |
|---|---:|---:|---:|---:|
| full-e2e | 45534 | 3 | 45537 | 1 |
| compiler | 12077 | 74 | 12151 | 1 |
| verification | 3010 | 5 | 3015 | 1 |
| cli | 266 | 0 | 266 | 0 |
| lsp | 1056 | 22 | 1078 | 1 |
| analyzers | 69 | 0 | 69 | 0 |
| testing | 111 | 0 | 111 | 0 |

After the percentage fix, full sampled Windows E2E executes45542 tests:45539 pass and the same3 inherited failures, exit one. All five percentage cases pass. The later command-binding selection passes8/8, and the canonical format check exits zero. The new R1 population is covered by the2575-test focused run; full final-input validation follows below.

The initial WSL pass uses SDK10.0.403 on Ubuntu24.04 with the Windows CRLF source files. It completes all projects:

| Project | Passed | Failed | Total | Exit |
|---|---:|---:|---:|---:|
| Trulic.Compiler.Tests.E2E | 45542 | 1 | 45543 | 1 |
| Trulic.Compiler.Tests | 12088 | 63 | 12151 | 1 |
| Trulic.Verification.Tests | 3010 | 5 | 3015 | 1 |
| Trulic.Cli.Tests | 266 | 0 | 266 | 0 |
| Trulic.Lsp.Tests | 1056 | 22 | 1078 | 1 |
| Trulic.Analyzers.Tests | 69 | 0 | 69 | 0 |
| Trulic.Testing.Tests | 111 | 0 | 111 | 0 |

Compiler/runtime/LSP/verification production source and compiler/LSP test source are unchanged from the base. This alone does not turn their failures into passes. WSL removes two inherited E2E failures, but the remaining test searches for LF inside a CRLF raw literal. A direct input probe returns index-1 for that literal and920 for its canonical Git LF form. Canonical-source validation will verify this hypothesis without editing expectations or normalizing actual output.

The canonical-source launcher uses the same prepared checkout, backs up changed CRLF bytes in an ignored ZIP, runs with Git LF text inputs as on Linux CI, and restores the original bytes afterward. A temporary equivalent relative .git pointer lets Windows and WSL Git resolve the same checkout and is also restored. No extra checkout or VM is created. Earlier overlapping-build and mid-command-change runs remain excluded from final-green claims. Evidence snapshots have `.txt` suffixes; no ignored nested Trulic root is retained.

## Remaining gates

Canonical-input Linux validation, independent round2 review, Copilot review, required CI and merge remain pending. No PR or CI run exists yet. The user's separate Windows newline repair is not duplicated here. Final source/diff hashes and the external validation result will be added before publication.

R1 source/configuration manifest SHA-256: `b63cf71cde4d66af7a19ce11239d9a479c5fedabbb1cb0675d601fe938f5f9a6`. Raw per-file hashes remain in `r1-source-manifest.json`.
