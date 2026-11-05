# Frozen 9f validation index

Every command below ran on `9f1ccc3513e53de5779c737ef23cff9a3c4fa834`. No result is assigned to f612, new main or a future combined SHA.

Integration review: APPROVE, no K1 findings. Gate: **INCOMPLETE**. No source/test repairs or correction batch. See [failure ledger](failure-ledger.md), [dependency event](dependency-event.json), [held commands](held-commands.json) and [native applicability](applicability.md).

Working directory: `C:/Users/ander/.t3/worktrees/trulic/t3-fa9c469c`, except extension commands in `vscode-extension`. Exact executable/argument vectors, start/end UTC and process exits are in [command-index.json](command-index.json). Global environment/settings and source hashes are in [provenance.json](provenance.json) and [input-hashes.json](input-hashes.json). Release, sampled grids, normal analyzers, four xUnit threads and normal build outputs.

| Record | Process exit | Native executed / passed / failed / skipped |
|---|---:|---|
| F201 | 0 | 9 / 9 / 0 / 0 |
| F202 | 0 | 9 / 9 / 0 / 0 |
| F203 | 0 | 1243 / 1243 / 0 / 0 |
| G002 | 1 | 12744 / 12742 / 2 / 0 |
| G003 | 1 | 1243 / 1241 / 2 / 0 |
| G004 | 0 | 299 / 299 / 0 / 0 |
| G005 | 0 | 184 / 184 / 0 / 0 |
| G006 | 0 | 69 / 69 / 0 / 0 |
| G007 | 0 | 48208 / 48208 / 0 / 0 |
| G008 | 0 | 2065 / 2065 / 0 / 0 |
| G009 | 0 | 1496 / 1496 / 0 / 0 |
| G010 | 0 | 3469 / 3469 / 0 / 0 |
| G011 | 0 | 22 / 22 / 0 / 0 |
| G012 | 0 | 29 / 29 / 0 / 0 |
| G013 | 0 | 29 / 29 / 0 / 0 |
| G014 | 0 | 90 / 90 / 0 / 0 |
| G015 | 0 | 3 / 3 / 0 / 0 |

Counts overlap across invocations; do not sum them as distinct tests. Full E2E G007 executes all 48,208 and passes, with the exact historical case-name population retained. Verification G008/G009 are the workflow SMT/complement partitions: 2,065 + 1,496 = 3,561, disjoint and exactly equal to the previous full population. Proofs: full-e2e-proof.json, e2e-population-comparison.json and verification-partition-proof.json.

G010 writes the workflow-required gate-results/gates.trx, copied byte-for-byte as G010.trx for archival. Every native report counter matches every per-result outcome; native-archive-manifest.json records SHA256, byte count and lossless archive routing. Failure messages are retained in native-counts.json and full native archives.

Non-TRX records: G001/G001b normal Release builds pass with zero warnings/errors; the per-project build supplies a Release collation child. X001-X005 install/lint/test/bundle pass: 463 extension cases, Node 24.13.1. P001 passes six Python tests; P002 passes its three acceptance/eleven refusal resource fixtures. P003 cold comparer fails; P004/P005 warm comparer contracts pass; P006 forced rebuild reproduces audit warnings before JSON. See F3; no warning suppression or source change.

G030-G036 package/probe records pass. All three generator package DLLs match normal Release outputs; all three framework DLLs in the actual adopter output match this worktree's feed. The adopter output is 2,659,649 bytes, below 8,388,608, with no solver/Roslyn. Native package file lists, hashes and byte matches are preserved.

G018/G019 merge the same five coverage inputs through ReportGenerator 5.5.11. G020 verifies all six named totals are present and identical, then the current thresholds: 97.67% lines, 90.76% branches, against 97%/90.5%. LSP input is the documented F203 retry; G003 coverage is preserved separately. Compiler unit coverage still comes from the run with the two F1 audit failures, so a coverage-threshold pass does not clear that job. Original merged output directories were moved into this ignored evidence folder after the checks, using verified workspace-local absolute paths; no generated input is edited.

G021 format check passes: no fix across 37 source files. G022 cold root and G023 root docs/baseline drift are held after the dependency event. Earlier integration I08 remains historical evidence and is not relabelled as a current final-gate cold-root pass. Benchmark B001 is pending the parent-reviewed correction and combined main integration. Linux timezone/signal/ABBA jobs remain CI-only, not local passes.

All 3,422 tracked non-artifact inputs match their start hashes after commands complete. HEAD remains frozen 9f; the checkout is clean before the canonical ledger-only approval/result updates. Source/tests/workflows/generated docs/baseline remain unchanged. The later ledger edits are not a new tested source SHA. No merge, PR, push, stack, comment, watcher, subagent, unrelated process or other-OS action occurs. Usage telemetry is unavailable. The umbrella remains active.
