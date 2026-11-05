## Problem

Repeated report options can fail before compilation or lose the first report value.

```text
trulic compile --report junit=rows.xml --report trx=rows.trx
```

Strict parsing alone can fabricate a missing value or execute compilation after a help request.

## Solution

Use strict parsing and build the corrected Spectre 0.55 source in this repository.

The parser selects the registered default command from the original tokens. The executor preserves help requests from ancestor commands.

Unknown options fail before command execution. Callers must correct or remove unsupported options. Existing root help and version shortcuts remain.

Keep the command routes, settings, Console and Testing versions unchanged. Preserve the upstream license, source identity and separate two-file patch.

The project adds 147 upstream files. This cost avoids source downloads during builds and a new package feed.

The CLI dependency-maintenance role owns updates. Remove vendoring after a released package passes the regression checks.

Source Link identifies the actual Trulic build source. Separate assembly metadata identifies the original upstream commit.

The runtime outputs include the corrected assembly and required notices. CI checks source identity, patch reversal, symbols and package contents.

The tests use full shipped registration and compare whole diagnostics, help pages and report artifacts. The report checks assert exact redundant counters.

The native checks use external temporary systems. Historical fixtures remain in exact archives and cannot affect repository source discovery.

The current-main integration preserves its runtime, schema, generated documentation and mutation baseline. Report expectations use its source CC and mutation wording.

The validation record preserves original failures and their source attribution. It distinguishes fresh combined-input runs from retained earlier results.

Local independent review:pending first full review. Correction allowance:unused. The review covers the complete source, build, parser, test and documentation change.

The fresh validation passes 1,140 CLI tests, 48,218 E2E tests and 474 upstream tests. Bootstrap and native/package checks also pass.
