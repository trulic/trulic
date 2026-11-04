---
status: accepted
date: 2026-08-13
---

# The test surface is a Microsoft.Testing.Platform test framework

ADR-0002's amendment dropped xUnit emission and deferred Test Explorer
integration to its own follow-up. This ADR is that follow-up. It adds a third
surface where `verify` rows appear: Visual Studio Test Explorer, `dotnet test`,
and Rider. It adds nothing to `dotnet build`, so ADR-0016 stands.

VSTest is the obvious default. It auto-loads any `*.TestAdapter.dll` beside the
test assembly, which needs no entry point and coexists with other frameworks.
We chose Microsoft.Testing.Platform (MTP) instead.

## Decision

`Trulic.Testing` is an MTP `ITestFramework`. It depends only on
`Trulic.Verification.Execution` (ADR-0023).

MTP wins on the two things that decide this feature:

1. **`TestFileLocationProperty(FilePath, LinePositionSpan)`** maps
   `VerifyEntry.SourceFile` / `Line` / `Column` directly. Navigation is a
   first-class property, not a message the location has to be smuggled into.
2. **Six outcome states, not three.** The four-state model of ADR-0002 maps
   onto MTP without loss:

   | State | MTP property |
   | --- | --- |
   | `Verified` | `PassedTestNodeStateProperty` |
   | `Failed` | `FailedTestNodeStateProperty` |
   | `Unverified` | `ErrorTestNodeStateProperty` |
   | `Refused` | `SkippedTestNodeStateProperty` |

   TRX collapses `Unverified` onto `Failed` because TRX has nowhere better.
   MTP does have somewhere better. `Unverified` is a defect or a timeout, not a
   broken assertion. A new verified `TestNodeOutcome(state)` in
   `VerificationPolicy.trulic` holds this mapping beside `TrxOutcome` and
   `JUnitOutcome`, so the framework inherits a proved mapping. `Error` still
   fails the run, so nothing turns green that was not green before.

Supporting decisions:

- **Generated entry point.** MTP test applications need a `Main` that calls
  `RegisterTestFramework`. `Trulic.Testing` ships MSBuild targets that set
  `OutputType=Exe` and generate it. The adopter's project holds one
  `PackageReference` and no source file.
- **A dedicated project.** MTP registers exactly one test framework per test
  application, so Trulic rows cannot share a project with xUnit or MSTest. A
  csproj is configuration, not code, and the documentation says so plainly
  rather than implying otherwise.
- **Stable identity.** `TestNodeUid` is `{TargetFunction}:{Name}`, falling back
  to `Name` when `TargetFunction` is empty. `TargetFunction` is
  an outcome-owner key under the [language reference](../language-reference.md#outcome-owners-and-entry-domains),
  so it resolves the collision that `VerifyEntry.Name` alone allows. The Logic Hash is never folded in — it changes on every logic edit,
  which would orphan a row's history.
- **The tree groups by module, then declaration.**
  `TestMethodIdentifierProperty` gives the IDE the namespace and the type it
  groups rows by. Without it Visual Studio invents `<Empty Namespace>` and
  `<Empty Class>` levels. The adapter removes the outcome-owner tag before
  it splits the module and declaration at the last dot. The UID retains the tag. A row that
  names no module groups under `Trulic.Testing`. The property does not move
  navigation: the platform serializes it to `location.type` and
  `location.method`, beside the file location's own `location.file` and
  `location.line-start`.
- **Failure detail is a string, not an exception.** A synthesized exception
  carries a C# stack that points away from the `.trulic` file. A failed row
  renders file, line, column, block title, expected, actual, and the trace. An
  `Unverified` row passes the captured `ex.ToString()`, which is a real stack.
- **The framework calls `VerificationExecutor.Run` with a single-entry list**,
  not `RunSingle`. `RunSingle` skips the #344 on-failure re-run, so it would
  lose the value-level trace on exactly the rows where it helps most.

## Considered options

- **VSTest.** Rejected. Its outcome set forces the same collapse TRX forces,
  and its location model is weaker. MSTest, xUnit v3, and NUnit are all moving
  to MTP.
- **Both, via `Microsoft.Testing.Extensions.VSTestBridge`.** Rejected for now.
  The documentation calls the bridge a transitional step and recommends a
  native implementation.

## Consequences

- **Discovery must fail loudly.** `ManifestLoader` compares a field value
  against `IEnumerable<VerifyEntry>`. A domain assembly bound to a different
  `Trulic.Runtime` fails that comparison, and discovery returns an empty list.
  A zero-test run then looks like a passing run. `DiscoverEntries` therefore
  returns load problems alongside entries, the framework reports each as an
  `Error` node, and a session that finds no manifest-bearing assembly fails.
- **The framework must hide the assemblies it brings itself, or the rule above
  cannot fire.** `Trulic.Verification.Execution` carries its own dogfooded
  manifest — the verify rows of `VerificationPolicy.trulic` — and the framework
  depends on it, so it lands in every adopter's output. Two things follow. An
  adopter's Test Explorer would fill with Trulic's own policy rows. And the
  "no manifest-bearing assembly" condition could never hold, because one is
  always present. The framework therefore excludes its own dependencies from
  the probe, identifying them from types it already references rather than
  from a name list that could drift.
- **This repository cannot dogfood through `dotnet test`.** MTP mode needs a
  `test` section in `global.json`, and this repository pins `xunit` 2.9.3 and
  `Microsoft.NET.Test.Sdk` 17.12, which are VSTest. An MTP test application is
  an ordinary executable, so CI runs it directly. The legacy
  `TestingPlatformDotnetTestSupport` bridge is documented as removed in MTP v2
  on the .NET 10 SDK, so it is a dead end. Migrating this repository to
  xUnit v3 is worthwhile and is its own issue.
- **The dogfood gate diffs, it does not smoke-test.** The framework runs over
  `examples/` and its per-row outcomes are compared against
  `trulic compile` for the same corpus, on row name, state, file, line,
  and column. A corpus with a known failing row must fail identically on both
  sides. "Exits zero" would also be satisfied by the silent-zero failure above.
- **Agreement is scoped to row outcomes.** `TRULIC3005` is an analyzer over a
  whole run, not a claim with a location, so it is not reproduced and not shown
  as a skipped row. The proof and conjecture boundary is shown, through the
  descriptors of ADR-0024.
