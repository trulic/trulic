## Problem

The compile branch can reject repeated report options or lose their first value.

```text
trulic compile --report junit=rows.xml --report trx=rows.trx
```

Strict parsing alone can fabricate a missing value or run compilation after a help request.

## Solution

Use strict parsing and build the corrected Spectre 0.55 source in this repository.

The parser selects the registered default from the original tokens. The executor preserves help requests from ancestor commands.

Unknown options now fail before command execution. Callers must correct or remove unsupported options. Existing root help and version shortcuts remain.

Keep all command routes, settings, Console and Testing versions unchanged. Preserve the upstream license, source identity and separate two-file patch.

The project adds 147 upstream files. This cost avoids source-archive downloads during builds and a new package feed.

The CLI dependency-maintenance role owns updates. Remove vendoring only after a released package passes the regression checks.

Source Link identifies the actual patched Trulic source. Separate assembly metadata identifies the original upstream commit.

The tests use full shipped registration. They compare whole diagnostics, help pages and report artifacts with exact redundant counters.

The native Windows gate passes 67,520 tests from seven complete C# projects. This includes 1,140 CLI tests and 48,218 E2E tests.

Both fresh coverage merges agree: 97.70% line coverage and 90.86% branch coverage. The thresholds and coverage population stay unchanged.

The unchanged upstream suite retains 474 passes at its recorded source. Source checksums and complete fixtures support retention.

The extension passes 463 tests, lint and bundling. Benchmark smoke runs all 182 methods from 39 classes.

Two explicit builds produce equal DLL and PDB hashes. The test, normal, publish and tool outputs contain the same corrected assembly.

The package checks compare 37 managed assemblies and 48 selected files. External negative controls reject source drift and an original-package shadow.

Guarded cold and warm root builds preserve all 43 original inputs. They compare all 611 whole variants and complete report outputs.

The normal solution build reports no warnings or errors. The local SDK reports NU1903 in the unchanged main comparator helper.

The validation record separates that SDK warning from the CLI dependency graph. No suppression, SDK update or audit-policy change occurs.

Historical failures keep their actual source and status. Evidence commits change no compiled source or public policy.

Reviewed locally: 1 round (gpt-6.1-sol, high). The correction allowance remains unused. The review covers the complete vendor and integration change.

Mandatory Copilot review and full published CI have not run. Other-OS and real Linux process paths require published CI.
