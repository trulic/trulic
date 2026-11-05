# PR draft (held; no approved implementation)

## Problem

The shared CLI rejects two report options before the compile command executes.

`trulic compile --report badkind=path --report badkind2=path` reports `Unknown command` and exits -1.

With equals syntax, the CLI drops the first report option and reports the second invalid kind.

## Solution

The implementation awaits a parser policy decision. The strict parser candidate fixes both report failures but also rejects unknown options.

The candidate passes 16 regression cases and nine existing help checks. These results apply only to the local candidate.

The permanent grid, valid report outputs, focused native checks and independent review remain incomplete.

Reviewed locally: 0 rounds. Verdict: pending.
