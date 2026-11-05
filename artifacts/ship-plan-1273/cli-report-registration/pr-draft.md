# PR draft (held; no complete implementation)

## Problem

Repeated report options fail before compile executes. Unknown options can also pass without an error.

Spectre's strict fallback can discard branch help. It can also supply a missing required option value and execute a command.

## Solution

The parent accepts strict rejection of unsupported options. Callers must correct or remove unsupported options; accepted spellings and command paths remain required.

A public root-default invocation preserves help, but cannot prevent the library from supplying missing values.

The implementation therefore awaits a dependency repair decision. No package upgrade, fork, second parser or private marker workaround is adopted.

All690help cases pass in the public invocation experiment. Two missing-value no-op controls execute instead of refusing; their regression tests fail.

Whole report artifacts and all prior failed experiments remain recorded with their source inputs. Attempted product and documentation changes are reverted.

Full affected validation and independent review remain incomplete.

Reviewed locally: 0 rounds. Verdict: pending.
