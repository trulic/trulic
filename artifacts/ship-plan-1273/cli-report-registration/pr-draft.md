## Problem

Repeated report options can fail before compilation or lose the first report value.

```text
trulic compile --report junit=rows.xml --report trx=rows.trx
```

Strict parsing alone can fabricate a missing value or execute compilation after a help request.

## Solution

Use strict parsing and build the corrected Spectre0.55 source in this repository.

The parser selects the registered default command from the original tokens. The executor preserves help requests from ancestor commands.

Unknown options now fail before command execution. Callers must correct or remove unsupported options. Existing root help and version shortcuts remain.

Keep the command routes, settings and Console/Testing versions unchanged. Preserve the upstream license, source identity and separate two-file patch.

The source adds147 upstream files. This cost avoids source downloads during builds and a new package feed.

The CLI dependency-maintenance role owns updates. Remove vendoring after a released package passes the regression checks.

The original Release checks cover full CLI registration, upstream behavior, documentation, citations, bootstrap output, native reports and package contents.

Merge official main18e0 before the first review. Retake affected telemetry, harness and CLI checks. Keep older results with their original source attribution.

CI checks the complete source population, original source identity, patch reversal, symbols and runtime package closure.

The report checks compare whole artifacts and exact counters. The native checks use isolated systems and preserve source files.

Earlier failed candidates remain in the evidence. A transient proof-test cleanup failure remains recorded beside its successful recheck.

Local independent review:0 rounds. Correction allowance:unused. Parent review must cover the complete source, build, test and documentation change.

The full E2E run finds three gate failures. Archive live historical fixtures outside source discovery and qualify two .NET timestamp calls.

Retake the affected gates. Preserve the failed run and attribute unchanged results to their actual source.

Merge pinned main ec102008 before the first review. Preserve its numeric and CC behavior.

Update the report expectations for source CC and current mutation wording. Keep the parser assertions and whole report comparisons.
