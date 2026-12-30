---
status: accepted
date: 2026-07-15
---

# ADR-0016. Run verification separately from the .NET build

A host developer needs a quick compile after a C# edit.
A mandatory solver run would charge every host build for a domain check.
An optional run would give the same command two meanings and let CI skip verification by accident.

Use `trulic compile` as the [enforcement point](../guide/getting-started/README.md#ci-reports).
A project must run it explicitly. A successful `dotnet build` establishes no verification result.

The editor gives feedback as the author works ([ADR-0004](0004-live-verification-lsp-integration.md)).
Test Explorer and `dotnet test` run concrete rows and show which claims they skip ([ADR-0025](0025-test-surface-on-microsoft-testing-platform.md)).
Neither can replace the build, which also checks the evidence that the whole project owes.
