# Spike #1201: cache the Roslyn stage of E2E tests

This branch is a spike, not a change to merge. It checks two claims from the
#1201 analysis against the full E2E suite (70,923 tests).

## What the spike changes

- `CompilationCache` (E2E test project): every `Emit` and every
  `GetDiagnostics` of a test compilation (about 100 call sites) goes through a disk cache when
  `TRULIC_CELL_CACHE` names a directory. The key is the C# text of each tree
  and its path and language version, the compilation options, the references,
  and the Roslyn build. The assembly name is not in the key.
  `Trulic.Runtime.dll` is keyed by a hash of its sources, because its image
  carries a stamp that changes on every build.
- `GridPartition`: the largest grids (`IntrinsicReceiverGridTests`, two
  theories, and `ListSlotElementGridTests`) split into 4 classes each, so that
  xUnit runs their parts in parallel. Each part carries `[GridPart]`, and the
  gate provenance audit judges it by its declaring class's row.

With `TRULIC_CELL_CACHE` unset, only the partition is active.

## Results (measured, one machine, Release, prebuilt)

| Run | Wall | Cache hits |
|---|---|---|
| main at 7c202e1 | 12m04s | - |
| spike, cache off (partition only) | 11m24s | - |
| spike, cold cache | 10m09s | 5,393 / 22,026 (24%) |
| spike, warm cache, same commit | 6m19s | 22,026 / 22,026 |
| cache filled at 34b41a8, run at 7c202e1 | 6m09s | 21,946 / 22,026 (99.6%) |

Second round, with every call site on the cache (all 70,923 tests pass):

| Run | Wall | Cache hits |
|---|---|---|
| spike, cache off | 10m31s | - |
| spike, cold cache | 10m22s | 6,243 / 25,405 (25%) |
| spike, warm cache | 5m29s | 25,405 / 25,405 |

A profile of a warm run of three heavy grids shows where the rest goes: Trulic
analysis about 38%, building and parsing the C# trees that form the key about
14%, the cache itself about 2%. A cell API that keys on the emitted text before
Roslyn parses it would remove most of the 14%.

The last row crosses two merged PRs (#1175 and #1176): almost all emitted C# is
the same from commit to commit, so a cache that CI keeps between runs pays off
on most PRs.

The first round had 2 failures in `GateProvenanceAuditTests`, because the
part classes had no row. The second round fixes them.

## Correction to the analysis

Scheduling alone (the partition) saves about 5%, not the 17 to 25% the
analysis estimated. The cache is where the time goes.

## How to run

```bash
dotnet build src/Trulic.Compiler.Tests.E2E -c Release
spikes/1201-test-cell-cache/e2erun.sh off
spikes/1201-test-cell-cache/e2erun.sh cold /tmp/cellcache   # empty directory
spikes/1201-test-cell-cache/e2erun.sh warm /tmp/cellcache
python3 spikes/1201-test-cell-cache/trxprof.py /tmp/spike-1201/warm.trx
```

`SPIKE_OUT` sets where logs, TRX files and `summary.txt` go.
