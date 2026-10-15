# Spike #1201: mutant schemata and a variant outcome cache for `compile mutate`

This branch is a spike, not a change to merge. It checks the mutation claims
from the #1201 analysis. Without the environment variables below, `compile
mutate` runs exactly as on main.

## What the spike changes

- `TRULIC_MUTATION_ENGINE=schema` (`MutationSchema`, `MutationSchemaStage`):
  the baseline is emitted once. Each variant's emitted C# must differ from the
  baseline in exactly one static method. That method joins the baseline as
  `M__mv{id}`, and the original method dispatches to it when the thread's
  `Trulic.MutationSchema.Switch.Active` is `id`. One Roslyn compilation then
  serves every spliced variant. Other variants run the per-variant path from
  main.
- `TRULIC_MUTATION_CACHE=<dir>` (`MutationOutcomeCache`): a variant's rows are
  stored under a key made of the toolchain identity, the Logic Hash of the
  mutated declaration, and for each selected row the Logic Hash of its subject
  and the hash of the declaration that holds the row.
- `TRULIC_MUTATION_TIMING=1` prints the time of each phase to stderr.
- `TRULIC_MUTATION_SCHEMA_CONTROL=1` never sets the switch. It is the negative
  control: every variant then runs baseline code and must survive.

## Results (measured, one machine, wall time of `compile mutate`)

Every report below is byte-identical to main's report on the same input.

| Input | Variants | main | schema | schema + warm cache |
|---|---|---|---|---|
| src/Trulic.Cli | 10 | 7.0 s | 5.5 s | 4.2 s |
| src/Trulic.Lsp | 19 | 7.0 s | 4.4 s | 3.5 s |
| src/Trulic.Verification.Execution | 21 | 11.8 s | 7.0 s | 5.3 s |
| src/Trulic.Verification | 58 | 38.4 s | 11.3 s | 7.9 s |
| src/Trulic.Compiler | 61 | 63.7 s | 22.7 s | 14.7 s |
| dogfood gate total (5 rows above) | 169 | 127.9 s | 50.9 s | 35.6 s |
| examples | 58 | 60.9 s | 17.3 s | 13.9 s |
| examples copied 2x | 116 | 129.8 s | 41.3 s | 29.5 s |
| examples copied 4x | 232 | 394.3 s | 109.3 s | 72.7 s |

A user edit (one verify row added to one function in `examples`, cache warm
from before the edit): main 61.0 s, spike 14.3 s, 49 of 51 variants from the
cache.

The negative control (`TRULIC_MUTATION_SCHEMA_CONTROL=1`) changes the report:
52 variants survive instead of 18. So the switch is what makes variants differ.

Every variant that reaches execution is spliced. The first round left 22% of
the `examples` variants to compile one by one: a mutated `check` also changes
the doc comment on its type, which the first round counted as a change outside
the method. Doc comments never reach the image, so the comparison now ignores
them, and a variant may change several methods.

## Where the time goes now (`src/Trulic.Compiler`, schema)

| Phase | Wall |
|---|---|
| baseline (`compile verify` of the project) | 6.5 s |
| analyze each variant | 7.4 s |
| emit each variant, find its methods | 6.5 s (0.4 s CPU per variant, almost all emit) |
| one schema compile | 1.4 s |
| run every variant's rows | 0.05 s |

The next levers are in the front end, not in Roslyn: emit only what a variant
can change, and skip analysis for a variant the cache can answer.

## Limits found

- On main, cost grows faster than the variant count (2x input: 2.1x time; 4x
  input: 6.5x time), but much slower than the quadratic the analysis
  estimated. With schema it grows at the same rate (2x input: 2.4x time; 4x
  input: 6.3x time), from a base 3.5 times lower. Each variant still analyzes
  and emits the whole project, so a larger project costs more per variant.
- The cache keeps the row states only. A cached variant has no messages or
  timings beyond what the report needs.

## How to run

```bash
dotnet build src/Trulic.Cli -c Release
MAIN_CLI=/path/to/main/src/Trulic.Cli/bin/Release/net10.0/trulic.dll \
  spikes/1201-mutation-schemata/mutbench.sh
cat /tmp/spike-1201-mut/mutruns/summary.txt
```
