# Mutation cache-key measurement archive (#1474)

This folder archives the patches and measurement harnesses used for the investigation in [mutation-cache-key-cost-2026-11-22.md](../mutation-cache-key-cost-2026-11-22.md). None of these files are shipped code, and no production code reads `TRULIC_SPIKE_KEYS` or `TRULIC_SPIKE_KEY`.

## Files pinned to `eab84aefa`

These files record the pre-#1476 measurements against pinned base `eab84aefa255972482cedce6772b83b0971822c3`:

- `instrumentation.patch`: Prototype patch pinned to `eab84aefa`. Adds trace collection and `TRULIC_SPIKE_KEYS` (`current`, `shared`, `requested`) to compare eager, shared-analysis, and lazy-walk cache-key computation in one binary.
- `trace-only.patch`: Trace-only patch pinned to `eab84aefa`. Adds timing and key tracing without any prototype mode switch, for two-binary comparisons via `reproduce.py`.
- `reproduce.py`: Runs the synthetic, 7-module real, and root-system corpora, compares keys and artifacts across modes or two CLI binaries (`--cli-current` / `--cli-candidate`), reports `hostBusyTotal` and `hostBusyOther`, and evaluates the R6 decision rule.
- `run-idle.ps1`: Unattended PowerShell driver that applies `instrumentation.patch`, builds in Release, runs interleaved BenchmarkDotNet rounds, runs the `reproduce.py` corpora and replays, and reverses the patch on exit. Supports `-Confirmation` for runs with fewer than five repeats.

## Files pinned to `a1c9ae23d` (`post-1476/`)

These files record the post-#1476 re-measurement against `origin/main` at `a1c9ae23d61cd411f9e24edc9ac60ab5377a392f`:

- `post-1476/prototype.patch`: Prototype patch pinned to `a1c9ae23d`. Ports the seeded graph walk onto `LogicHasher.BaselineHashState` under `TRULIC_SPIKE_KEY` (`main`, `lazy`, `check`).
- `post-1476/run-pairs.sh`: Parameterised shell runner that executes the `check` equivalence run, three alternating cold pairs (`main` vs `lazy`), and three alternating warm control pairs on the root system. Override `REPO`, `CLI`, or `OUT` through environment variables (or pass `OUT` as the first argument).
