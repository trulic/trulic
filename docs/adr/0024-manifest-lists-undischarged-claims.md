---
status: accepted
date: 2026-08-13
---

# ADR-0024. Make claims visible even when the test runner skips them

A test runner can see the compiled assembly without access to the original Trulic source.
If the manifest listed only executable rows, an author could see every test pass while an entire universal claim remained invisible.

Include a description and source location for each authored universal claim.
The test surface can then show the claim as skipped ([ADR-0025](0025-test-surface-on-microsoft-testing-platform.md)).
A description costs space in the assembly, but needs no solver or second copy of the rule.

The build derives additional checks from the module ([ADR-0003](0003-whole-module-verification-conditions.md)).
Those checks have no corresponding authored row to select in Test Explorer.
Only the build can give the project verdict ([ADR-0016](0016-verification-channels-not-dotnet-build.md)).
