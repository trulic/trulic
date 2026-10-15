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
| src/Trulic.Cli | 10 | 7.5 s | 5.9 s | 4.9 s |
| src/Trulic.Lsp | 19 | 7.6 s | 5.1 s | 3.6 s |
| src/Trulic.Verification.Execution | 21 | 14.2 s | 7.3 s | 5.6 s |
| src/Trulic.Verification | 58 | 39.7 s | 11.5 s | 8.5 s |
| src/Trulic.Compiler | 61 | 67.5 s | 23.4 s | 15.7 s |
| dogfood gate total (5 rows above) | 169 | 136.5 s | 53.4 s | 38.3 s |
| examples | 58 | 61.9 s | 28.6 s | 15.0 s |
| examples copied 2x | 116 | 127.0 s | 68.9 s | 29.3 s |
| examples copied 4x | 232 | 399.8 s | 204.6 s | 78.3 s |

A user edit (one verify row added to one function in `examples`, cache warm
from before the edit): main 60.3 s, spike 16.5 s, 49 of 51 variants from the
cache.

The negative control turns the report red, so the switch is what makes
variants differ.

## Limits found

- 22% of the `examples` variants are not spliced: their emitted C# differs in
  3 methods. They fall back to one compilation each, and they are most of what
  is left of the time.
- Cost grows faster than the variant count on main (2x input: 2.1x time; 4x
  input: 6.5x time), but much slower than the quadratic the analysis
  estimated.
- The cache keeps the row states only. A cached variant has no messages or
  timings beyond what the report needs.

## How to run

```bash
dotnet build src/Trulic.Cli -c Release
MAIN_CLI=/path/to/main/src/Trulic.Cli/bin/Release/net10.0/trulic.dll \
  spikes/1201-mutation-schemata/mutbench.sh
cat /tmp/spike-1201-mut/mutruns/summary.txt
```
