# Diagnostic Codes

> [Back to README](../README.md)

Every Trulic compiler diagnostic carries a stable code of the form `TRULICnnnn`.
Codes are the contract between the compiler and anything that filters
diagnostics — `trulic.json` severity overrides, `.editorconfig` rules, CI log
filters. This document defines that contract.

## Range contract

Codes are grouped by category into numeric ranges:

| Range         | Category       | Covers |
|---------------|----------------|--------|
| `1xxx`        | Syntax         | Lexer, parser, structural token-stream errors |
| `2xxx`        | Semantic       | Name resolution, type checking, analysis (incl. transitions, decision tables, units, entity identity) |
| `3xxx`        | Contract       | Verification obligations — `verify` coverage, `proof` discharge outcomes, `conjecture` domain refusals |
| `4xxx`        | Config         | `trulic.json` parse and validation errors |
| `5xxx`        | Refactoring    | LSP refactoring refusals — rename / move / extract operations the engine declines to apply (never partial-applied) |
| `6xxx`-`7xxx` | *(reserved)*   | Unallocated. Held for future categories. |
| `8xxx`        | Tool-internal  | Encoder failures and other tool bugs; not user-actionable (see ADR-0003). |
| `9xxx`        | *(reserved)*   | Held for formatter / lint-style suggestions (see #220). |

A range listed as *reserved* has no codes assigned yet. Nothing may claim a
reserved range until it is allocated here **and** added to the
`AllocatedRanges` list in `DiagnosticCodeContractTests`.

## Stability rules

1. **Codes are append-only.** A code number is stable from the release that
   introduced it. New codes are added at the end of their range.
2. **Codes are never renumbered.** A user who writes `"TRULIC2047": "warning"`
   in `trulic.json` must keep getting the same rule on every future release.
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

The authoritative list of live codes is `DiagnosticCodes.cs` itself.
