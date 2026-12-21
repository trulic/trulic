---
status: accepted
date: 2026-08-13
---

# ADR-0025. Show verification rows in .NET test tools

An author who selects a failed row needs the Trulic source and the actual difference.
A fabricated C# exception would point to generated code.
A binary result would also lose the distinction between an assertion failure, an execution error and a skipped claim.

Use Microsoft.Testing.Platform for Test Explorer, Rider and `dotnet test`.
It can attach the source location directly and report each [verification state](0002-unified-verification-runtime.md#four-state-model) distinctly.
Run concrete rows through the shared executor ([ADR-0023](0023-verification-execution-package-split.md)). Show universal claims as skipped ([ADR-0024](0024-manifest-lists-undischarged-claims.md)).

Use the declaration and entry name to identify a row.
A label alone can collide across declarations. A Logic Hash would discard the row's history on every rule edit.
Group rows by module and declaration so authors can locate the rule.

The cost is a dedicated test project. The framework supplies its entry point.
The project can run these examples independently, but CI still needs the build ([ADR-0016](0016-verification-channels-not-dotnet-build.md)).
