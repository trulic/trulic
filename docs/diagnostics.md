# Diagnostic Codes

> [Back to README](../README.md)

Every Trulic compiler diagnostic carries a stable code of the form `TRULICnnnn`.
Codes are the contract between the compiler and anything that filters
diagnostics — `trulic.json` severity overrides, `.editorconfig` rules, CI log
filters. This document defines that contract.

For a complete, generated index of every code by number and name, see the
[Diagnostic Code Reference](diagnostic-codes.md) (kept in lockstep with the
compiler by a snapshot test).

`trulic explain TRULIC3020` prints an explanation of the code: what it means, an
example that raises it, and the corrections. The editor links the code to the same
text. Not every code has one; for the others the command says so.

## Range contract

Codes are grouped by category into numeric ranges:

| Range         | Category       | Covers |
|---------------|----------------|--------|
| `0xxx`        | Tool-internal  | Generated-code compile failures — the C# the compiler emitted did not compile; a compiler defect surfaced to the user, not a domain error. Routed as tool-internal by the LSP alongside `8xxx`. |
| `1xxx`        | Syntax         | Lexer, parser, structural token-stream errors |
| `2xxx`        | Semantic       | Name resolution, type checking, analysis (incl. transitions, decision tables, units, entity identity) |
| `3xxx`        | Contract       | Verification obligations — `verify` coverage, `verify … forall` outcomes (Z3 refusals, sampled claims, sampler refusals) |
| `4xxx`        | Config         | `trulic.json` parse and validation errors |
| `5xxx`        | Refactoring    | LSP refactoring refusals — rename / move / extract operations the engine declines to apply (never partial-applied) |
| `6xxx`        | Refactoring suggestions | Advisory lints that point existing code at a cleaner form (e.g. `if`-reject → `check` precondition, #209). They do not gate the build by default: default severity is at most `warning`. Every code is overridable via `trulic.json`, so a project can silence one, or raise it to `error`, which then fails the build. |
| `7xxx`        | *(reserved)*   | Unallocated. |
| `8xxx`        | Tool-internal  | Encoder failures and other tool bugs; not user-actionable (see ADR-0003). |
| `9xxx`        | Formatter / tooling | Canonical-formatting enforcement and lint-style suggestions (`trulic compile fix`, #220). |

A range listed as *reserved* has no codes assigned yet. Nothing may claim a
reserved range until it is allocated here **and** added to the
`AllocatedRanges` list in `DiagnosticCodeContractTests`.

## Stability rules

1. **Codes are append-only.** A code number is stable from the release that
   introduced it. New codes are added at the end of their range.
2. **Codes are never renumbered.** A user who writes `"TRULIC2030": "error"`
   in `trulic.json` must get the same rule across releases.
3. **Codes are never reused.** When a diagnostic is removed, its number is
   retired — not recycled for an unrelated rule. Gaps in the numbering are
   expected and fine.
4. **Message wording is not contract.** Only the code is stable; messages may
   be clarified, reworded, or translated freely.

These rules are enforced by
`src/Trulic.Compiler.Tests/Diagnostics/DiagnosticCodeContractTests.cs`:

- every code matches `TRULIC` followed by a four-digit number in an allocated
  range;
- the full `code → constant-name` list is snapshotted in
  `DiagnosticCodes.Snapshot.txt`. Any add, rename, or renumber produces a diff
  the author must accept deliberately by re-running with `UPDATE_GOLDENS=1`.

## Adding a diagnostic

1. Pick the next unused number **within the appropriate range** in
   `src/Trulic.Compiler/Diagnostics/DiagnosticCodes.cs`.
2. Never reuse a retired number or renumber an existing code.
3. Run the tests once with `UPDATE_GOLDENS=1` to refresh the snapshot, then
   review the one-line diff.

When a message and its help line are not enough to choose a correction, add
`docs/explanations/<CODE>.md`: one block flagged ` ```trulic fails <CODE> `, and one
` ```trulic emit ` block for each correction. The documentation tests build them.

The authoritative list of live codes is `DiagnosticCodes.cs` itself.

## Message quality rules

Codes are contract; messages are product. Every diagnostic the compiler emits
follows these rules — they are the sibling of the stability rules above, and
they are what makes hitting an error feel like guidance instead of rejection.

1. **Point at the cause, not the symptom.** Two statements on one line without a
   `;` are reported one column past the first statement, not at the
   statement that follows. Error recovery continues the parse, so
   every independent mistake gets its own diagnostic.
2. **Name the construct.** Messages say what the parser was building
   (`expected ':' after the field name 'Id'`), never just what token failed.
   When a name is available (field, function, shape, union), the message
   includes it so users can locate the issue without the snippet.
3. **Suggest the fix when it is mechanically derivable.** Diagnostics carry an
   optional `Help` ("put the next statement on its own line, or separate statements on one line with `;`", "did you mean `shape`?",
   "write the condition in parentheses: `if (condition)`") rendered as a
   trailing `help:` line. Keyword typos get Damerau-Levenshtein suggestions.
4. **Carry structured data.** Diagnostics expose `Expected` (token/construct
   names), `Found` (offending text), `Label` (caret annotation), and `Length`
   (caret width) separately from the rendered English message — the hook for
   structured/localized payloads (#69) and for tooling.

### Rendering

`DiagnosticRenderer` renders diagnostics rustc-style:

```
error[TRULIC1001]: expected a line break or `;` after the `let` binding, found `return`
  --> stmt-same-line-without-separator.trulic:5:16
  |
5 |   let y = x + 1 return y
  |                ^ expected a line break or `;` here
  |
help: put the next statement on its own line, or separate statements on one line with `;`
```

- **Color**: ANSI color when stdout is a terminal, plain when piped or
  redirected, always plain when `NO_COLOR` is set.
- **Width**: snippets are pinned to 80 visible columns; longer lines are
  windowed around the caret with `...` markers.
- **Tabs**: rendered as 4 spaces; the caret column accounts for the expansion.

### Snapshot discipline

Rendered messages are locked by golden files:

- `src/Trulic.Compiler.Tests/Diagnostics/MessageSnapshots/` — unit-level
  snapshots per representative diagnostic. **Any new diagnostic added to
  `DiagnosticCodes.cs` ships with a snapshot case here.**
- `samples/bad/expected/` — full rendered output for every file in the
  `samples/bad/` corpus of deliberately broken sources (≥30 files spanning
  the grammar).

Intentional message changes are accepted by re-running tests with
`UPDATE_GOLDENS=1` and reviewing the diff. Message drift without a reviewed
golden diff fails CI.
