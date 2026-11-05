# PR draft (held; implementation incomplete)

## Problem

The CLI rejects two leading report options before the compile command executes.

`trulic compile --report badkind=path --report badkind2=path` reports `Unknown command` and exits -1.

With equals syntax, the CLI drops the first report option. Unknown options can also pass without an error.

## Solution

The parent accepts strict rejection of unsupported options. Callers must correct or remove unsupported options; accepted spellings and command paths stay the same.

The one-line strict parser candidate fixes both report failures through Spectre's existing parser.

The candidate also discards branch help before supported options. `trulic compile --help --verbose --update-baseline` executes a build.

The implementation awaits a bounded repair decision for that help defect. No package upgrade or second parser is approved.

The candidate passes188of189focused cases. The original parser passes the13help controls, which confirm the regression.

The new unknown-option tests fail before the candidate change. Real row and proof execution validate whole report artifacts and consistent counters.

Full affected validation and independent review remain incomplete. The native help investigation also caused a build; all tracked generated effects are restored.

Reviewed locally: 0 rounds. Verdict: pending.
