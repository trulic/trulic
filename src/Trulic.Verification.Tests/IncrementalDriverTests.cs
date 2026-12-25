using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Tests for <see cref="IncrementalDriver"/> — the warm-state session
/// the LSP scheduler drives for live verification (ADR-0004). Coverage
/// includes oracle comparison against <see cref="VerifyRunner"/> (the
/// cold one-shot path), Logic-Hash diff tracking across edits, entry
/// enumeration for verify rows, and disposability.
/// </summary>
public class IncrementalDriverTests : IDisposable
{
    private readonly string _tempDir;

    public IncrementalDriverTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-driver-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void Create_OnEmptyWorkspace_HasNoEntries()
    {
        using var driver = IncrementalDriver.Create(Array.Empty<(string, SourceModule)>(), configuredSeverities: null);

        Assert.Empty(driver.ListEntries());
        Assert.Empty(driver.CurrentTargetHashes());
    }

    [Fact]
    public void ListEntries_EnumeratesVerifyRows_FromAst()
    {
        var module = Parse("""
            module Test.Single

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "Double value" {
                (2) == 4
              }
            }
            """);

        using var driver = IncrementalDriver.Create(
            new[] { ("test.trulic", module) }, configuredSeverities: null);
        var entries = driver.ListEntries();

        // The row, and the function's dead-outcome entry (#1276), which the
        // proof lane answers.
        Assert.Collection(entries,
            verifyRow =>
            {
                Assert.Equal(EntryKind.Verify, verifyRow.Kind);
                Assert.Equal(VcTier.Instant, verifyRow.Tier);
                Assert.Equal("Test.Single.Double", verifyRow.TargetFunction);
                Assert.Equal("test.trulic", verifyRow.SourceFile);
            },
            dead => Assert.Equal(
                ("dead_outcomes_Double", EntryKind.DeadOutcomes, VcTier.Fast, "Test.Single.Double", "test.trulic", 3, 1),
                (dead.Name, dead.Kind, dead.Tier, dead.TargetFunction, dead.SourceFile, dead.Line, dead.Column)));
    }

    [Fact]
    public void ListEntries_DistinguishesAliasAndFunctionWithTheSameTarget()
    {
        var module = Parse("""
            module Test.SharedOwner

            error Bad { Invalid }
            type Pick: Integer
              check value > 0 rejects Bad.Invalid
              verify "boundary" { (1) == 1 }

            pure Pick(value: Integer): Integer
            {
              return value

              verify "boundary" { (1) == 1 }
            }
            """);

        using var driver = IncrementalDriver.Create(new[] { ("shared.trulic", module) }, configuredSeverities: null);
        var entries = driver.ListEntries().Where(e => e.Kind == EntryKind.Verify).ToList();

        Assert.Equal(2, entries.Count);
        Assert.Equal(["Pick_boundary", "type_Pick_boundary"],
            entries.Select(e => e.Name).OrderBy(x => x, StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "Test.SharedOwner.Pick", "check:Test.SharedOwner.Pick" },
            entries.OrderBy(e => e.Name, StringComparer.Ordinal).Select(e => e.TargetFunction));
        var targets = new[] { "Test.SharedOwner.Pick", "check:Test.SharedOwner.Pick" };
        Assert.Equal(targets, driver.ListEntries().Where(e => e.Kind == EntryKind.DeadOutcomes)
            .Select(e => e.TargetFunction).OrderBy(target => target, StringComparer.Ordinal));
        for (var pass = 0; pass < 2; pass++)
        {
            var run = driver.ExecuteEntries(driver.ListEntries());
            Assert.Empty(run.Diagnostics);
            Assert.Equal(targets, run.Results.Where(Trulic.Verification.Coverage.RowOutcomes.Ran)
                .Select(row => row.TargetFunction).OrderBy(target => target, StringComparer.Ordinal));
            Assert.Equal(targets, run.DeadOutcomes.Select(report => report.TargetFunction).OrderBy(target => target, StringComparer.Ordinal));
            Assert.All(run.DeadOutcomes, report => {
                var row = Assert.Single(report.Rows);
                Assert.Equal(report.TargetFunction, row.Row.TargetFunction);
                Assert.Equal(VerificationState.Verified, row.Row.State);
                Assert.Equal(new[] { report.TargetFunction }, row.Row.Calls!.Select(call => call.Function).Distinct());
            });
        }
    }

    [Fact]
    public void ListEntries_EnumeratesOneEntryPerVerifyRowAndForallClaim()
    {
        var module = Parse("""
            module Test.AllKinds

            pure AddOne(n: Integer): Integer
            {
              return n + 1

              verify "AddOne basic" {
                (1) == 2
              }
              verify "AddOne is one more" forall (n) {
                (n) == n + 1
              }
              verify "AddOne is positive for non-negative input" forall (n) where n >= 0 {
                (n) == n + 1
              }
            }
            """);

        using var driver = IncrementalDriver.Create(
            new[] { ("multi.trulic", module) }, configuredSeverities: null);
        var byKind = driver.ListEntries().GroupBy(e => e.Kind).ToDictionary(g => g.Key, g => g.Count());

        Assert.Equal(1, byKind[EntryKind.Verify]);
        Assert.Equal(2, byKind[EntryKind.Forall]);
        Assert.Equal(
            ["forall_AddOne_AddOne_is_one_more", "forall_AddOne_AddOne_is_positive_for_non_negative_input"],
            driver.ListEntries().Where(e => e.Kind == EntryKind.Forall).Select(e => e.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ListEntries_SplitsMultiAssertionVerifyBlock_WithCaseSuffix()
    {
        // ManifestEmitter emits one entry per assertion with a _CaseN suffix
        // when a block has >1 assertion; the driver must mirror that or the
        // scheduler requests a name that matches no manifest entry and the
        // extra assertions are silently skipped.
        var module = Parse("""
            module Test.Multi

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "two cases" {
                (2) == 4
                (3) == 6
              }
            }
            """);

        using var driver = IncrementalDriver.Create(new[] { ("multi.trulic", module) }, configuredSeverities: null);
        var verifyNames = driver.ListEntries()
            .Where(e => e.Kind == EntryKind.Verify)
            .Select(e => e.Name)
            .ToList();

        Assert.Equal(2, verifyNames.Count);
        Assert.Contains("Double_two_cases_Case1", verifyNames);
        Assert.Contains("Double_two_cases_Case2", verifyNames);
    }

    [Fact]
    public void ExecuteEntries_InstantOnlyRequest_SkipsProofConjectureDispatch()
    {
        // The Instant lane requests verify rows only; the cold conjecture
        // dispatcher must not run for it (tier split), so its result must
        // not appear. Requesting the conjecture itself does run it.
        var module = Parse("""
            module Test.Gate

            pure F(n: Integer): Integer
            {
              return n * 2

              verify "F basic" {
                (2) == 4
              }
              verify "F doubles" forall (n) where n >= 0 {
                (n) == n * 2
              }
            }
            """);

        using var driver = IncrementalDriver.Create(new[] { ("gate.trulic", module) }, configuredSeverities: null);
        var verifyEntry = driver.ListEntries().Single(e => e.Kind == EntryKind.Verify);
        var conjectureEntry = driver.ListEntries().Single(e => e.Kind == EntryKind.Forall);

        var instantRun = driver.ExecuteEntries(new[] { verifyEntry });
        Assert.Contains(instantRun.Results, r => r.EntryName == verifyEntry.Name);
        Assert.DoesNotContain(instantRun.Results, r => r.EntryName == conjectureEntry.Name);

        var asyncRun = driver.ExecuteEntries(new[] { conjectureEntry });
        Assert.Contains(asyncRun.Results, r => r.EntryName == conjectureEntry.Name);
    }

    [Fact]
    public void ExecuteEntries_AsyncLane_WitnessesRejectionFromUnrequestedVerifyRow()
    {
        // ADR-0010 witness-first on the incremental async lane. The Fast batch
        // requests the rejection VC descriptor, NOT the verify rows, but a
        // passing `(-5) rejects E.Bad` row must still witness Bad so the VC
        // discharges at the witness tier (Instant) — instead of degrading to the
        // symbolic solver (Fast) just because the row was not in this batch's
        // requested keys.
        var module = Parse("""
            module Test.Wit

            error E { Bad }

            pure F(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Bad
            {
              return n

              verify "happy" {
                (5) == 5
              }
              verify "bad witness" {
                (0 - 5) rejects E.Bad
              }
              verify "identity for non-negative" forall (n) where n >= 0 {
                (n) == n
              }
            }
            """);

        using var driver = IncrementalDriver.Create(new[] { ("wit.trulic", module) }, configuredSeverities: null);
        // The rejection VC descriptor for E.Bad is enumerated Fast (it has a
        // construction site); requesting it drives the async-lane witness path.
        var rejectionEntry = driver.ListEntries().Single(e =>
            e.Kind == EntryKind.ModuleVc
            && e.Claim == ModuleVcClaim.RejectionCompleteness
            && e.Name.Contains("Bad", StringComparison.Ordinal));
        Assert.Equal(VcTier.Fast, rejectionEntry.Tier);

        var run = driver.ExecuteEntries(new[] { rejectionEntry });
        var rejectionVc = run.Results.Single(r =>
            r.Claim == ModuleVcClaim.RejectionCompleteness
            && r.EntryName.Contains("Bad", StringComparison.Ordinal));

        Assert.Equal(VerificationState.Verified, rejectionVc.State);
        Assert.Contains("witness", rejectionVc.Message);
        Assert.Equal(VcTier.Instant, rejectionVc.Tier);
    }

    [Fact]
    public void ExecuteEntries_ProofDispatchUsesFullModuleContext_ForSharedCache()
    {
        // Phase D must build its cross-module member-type index from the full
        // workspace, even when only App was requested. If Lib is missing, the
        // imported Rate alias is not resolved to Decimal and this claim can be
        // cached under a key computed from the full target-hash context.
        var libSource = """
            module Lib

            type Rate: Decimal
            """;
        var appSource = """
            module App
            import Lib

            shape Order {
              Rate: Rate
            }

            pure TwiceRate(o: Order): Rational
            {
              return o.Rate * 2.0

              verify "sample" {
                (Order { Rate: 1.0 }) == 2.0
              }
              verify "not one" forall (o) {
                (o) != 1.0
              }
            }
            """;
        var libPath = Path.Combine(_tempDir, "lib.trulic");
        var appPath = Path.Combine(_tempDir, "app.trulic");
        File.WriteAllText(libPath, libSource);
        File.WriteAllText(appPath, appSource);
        var cacheRoot = Path.Combine(_tempDir, "cache");

        using var driver = IncrementalDriver.Create(
            new[] { (libPath, Parse(libSource)), (appPath, Parse(appSource)) },
            configuredSeverities: null, cacheRoot: cacheRoot);
        var proofEntry = driver.ListEntries().Single(e => e.Kind == EntryKind.Forall);

        var incremental = driver.ExecuteEntries(new[] { proofEntry });
        var incrementalProof = Assert.Single(incremental.Results, r =>
            r.EntryName == proofEntry.Name && r.TargetFunction == proofEntry.TargetFunction);
        Assert.Equal(VerificationState.Failed, incrementalProof.State);

        // The incremental run must have *persisted* the claim so the cold run
        // consumes it rather than recomputing. Without this the scenario would
        // still pass if cache writes silently broke (cold would just recompute
        // the same Failed) — leaving the poisoning contract untested. Assert the
        // entry was written under the full-workspace key with the correct Failed
        // outcome: a poisoned success/unknown would not be Failed here.
        var cachedProof = Assert.Single(
            ProofCache.LoadAllEntries(cacheRoot),
            e => e.Claim.EntryName == proofEntry.Name
                && e.Claim.TargetFunction == proofEntry.TargetFunction);
        Assert.Equal(VerificationState.Failed, cachedProof.Claim.State);

        var cold = VerifyRunner.RunFiles(new[] { libPath, appPath }, cacheRoot);
        var coldProof = Assert.Single(cold.Results, r =>
            r.EntryName == proofEntry.Name && r.TargetFunction == proofEntry.TargetFunction);
        Assert.Equal(VerificationState.Failed, coldProof.State);
    }

    [Fact]
    public void ExecuteEntries_ProofDispatch_DoesNotReportUnrequestedModules()
    {
        // Phase D receives the full workspace for context, but must discharge
        // and report only the requested modules. Requesting App's proof must
        // not surface Lib's proof — neither as a result nor as a diagnostic —
        // and must not pay Lib's discharge cost on the LSP background lane. Lib's
        // proof divides in its body, so it refuses and *would* emit a
        // TRULIC3006 diagnostic if it leaked; App's proof is a true claim.
        var libSource = """
            module Lib

            pure Half(x: Decimal): Decimal
            {
              return x

              verify "identity" {
                (4.0) == 4.0
              }
              verify "half" forall (x) {
                (x) == x / 2.0
              }
            }
            """;
        var appSource = """
            module App

            pure Twice(n: Integer): Integer
            {
              return n * 2

              verify "sample" {
                (2) == 4
              }
              verify "twice is plus self" forall (n) {
                (n) == n + n
              }
            }
            """;
        var libPath = Path.Combine(_tempDir, "lib.trulic");
        var appPath = Path.Combine(_tempDir, "app.trulic");
        File.WriteAllText(libPath, libSource);
        File.WriteAllText(appPath, appSource);

        using var driver = IncrementalDriver.Create(
            new[] { (libPath, Parse(libSource)), (appPath, Parse(appSource)) }, configuredSeverities: null);
        var appProof = driver.ListEntries().Single(e =>
            e.Kind == EntryKind.Forall && e.TargetFunction == "App.Twice");

        var run = driver.ExecuteEntries(new[] { appProof });

        // App's proof is reported...
        Assert.Contains(run.Results, r =>
            r.TargetFunction == "App.Twice" && r.EntryName == appProof.Name);
        // ...but Lib's refused proof leaks into neither results nor diagnostics.
        Assert.DoesNotContain(run.Results, r => r.TargetFunction == "Lib.Half");
        Assert.DoesNotContain(run.Diagnostics, d =>
            d.Message.Contains("Lib.Half", StringComparison.Ordinal));
    }

    [Fact]
    public void ExecuteEntries_PureClosure_RunsOnTheEvaluator_WithTheEvidenceOfTheEmittedCSharp()
    {
        // A closure with no extern module runs its rows on the Core-IR evaluator (ADR-0049); each row, passing or
        // failing, gives the evidence the compiled C# gives.
        var module = Parse("""
            module Test.Evaluated

            pure Classify(n: Integer): Integer
            {
              if (n > 100) { return 4 }
              if (n > 50)  { return 3 }
              if (n > 0)   { return 1 }
              return 0

              verify "classify" {
                (10) == 1
                (60) == 3
                (200) == 5
              }
            }
            """);

        using var driver = IncrementalDriver.Create(new[] { ("evaluated.trulic", module) }, configuredSeverities: null);
        var run = driver.ExecuteEntries(driver.ListEntries().Where(e => e.Kind == EntryKind.Verify));

        Assert.True(driver.RowsOnEvaluator);
        Assert.Null(driver.EvaluatorRefusal);
        var compiled = Trulic.Verification.Internal.ExecutionStage.Run(
            [module.Module], ["evaluated.trulic"], config: null, Trulic.Verification.Internal.VerificationPipeline.BuildReferences(), entryFilter: null,
            System.Threading.CancellationToken.None);
        Assert.Equal(3, run.Results.Count);
        Assert.Contains(run.Results, r => r.State == VerificationState.Failed);
        foreach (var result in run.Results)
        {
            var expected = Assert.Single(compiled.Results, r => r.EntryName == result.EntryName);
            Assert.Empty(Trulic.Verification.Internal.CoreEvaluatorParity.Differences(
                expected, compiled.BranchTables, result, run.BranchTables));
        }
    }

    [Fact]
    public void ExecuteEntries_RowTheEvaluatorRefuses_CompilesTheClosure_AndSaysWhy()
    {
        // The evaluator holds no case of a generic union, so it refuses the row, and the whole load compiles: one load
        // never mixes the evidence of two branch tables.
        var module = Parse("""
            module Test.Boxes

            union Box<T> { Full(Item: T), Empty }

            pure Size(n: Integer): Integer
            {
              let box: Box<Integer> = Box.Full(n)
              return match box {
                Box.Full(item) => item
                Box.Empty => 0
              }

              verify "size" {
                (3) == 3
              }
            }

            pure Twice(n: Integer): Integer
            {
              return n * 2

              verify "twice" {
                (2) == 4
              }
            }
            """);

        using var driver = IncrementalDriver.Create(new[] { ("boxes.trulic", module) }, configuredSeverities: null);
        var run = driver.ExecuteEntries(driver.ListEntries().Where(e => e.Kind == EntryKind.Verify));

        Assert.False(driver.RowsOnEvaluator);
        Assert.Contains("Test.Boxes.Size", driver.EvaluatorRefusal, StringComparison.Ordinal);
        Assert.Equal(2, run.Results.Count);
        Assert.All(run.Results, r => Assert.Equal(VerificationState.Verified, r.State));
    }

    /// <summary>
    /// The editor judges the outcome obligation (TRULIC3005, #302) from the
    /// dead-outcome reports, so a report carries the function's rows, run
    /// against the build that asked, with the outcomes each took by location,
    /// and that build's decisions. The driver itself reports no TRULIC3005: it
    /// holds only the rows a run asked for.
    /// </summary>
    [Fact]
    public void ExecuteEntries_DeadOutcomeReport_CarriesTheRowsAndTheOutcomesTheyTook()
    {
        var module = Parse("""
            module Test.Trace

            pure Classify(n: Integer): Integer
            {
              if (n > 100) { return 4 }
              if (n > 50)  { return 3 }
              if (n > 25)  { return 2 }
              if (n > 0)   { return 1 }
              return 0

              verify "row 1" {
                (10) == 1
              }
              verify "row 2" {
                (10) == 1
              }
            }
            """);

        using var driver = IncrementalDriver.Create(new[] { ("trace.trulic", module) }, configuredSeverities: null);
        var run = driver.ExecuteEntries(driver.ListEntries());

        Assert.DoesNotContain(run.Diagnostics, d => d.Code == "TRULIC3005");
        var report = Assert.Single(run.DeadOutcomes);
        static string Keys(IEnumerable<Trulic.Verification.Coverage.OutcomeKey> keys) =>
            string.Join(" ", keys.OrderBy(k => k.Line).Select(k => $"{k.Line}:{k.Column}:{k.Kind}#{k.OutcomeId}"));
        Assert.Equal(
            new[]
            {
                "Classify_row_1: 5:3:If#0 6:3:If#0 7:3:If#0 8:3:If#1",
                "Classify_row_2: 5:3:If#0 6:3:If#0 7:3:If#0 8:3:If#1",
            },
            report.Rows
                .Select(r => $"{r.Row.EntryName}: {Keys(r.Taken["Test.Trace.Classify"])}")
                .OrderBy(x => x, StringComparer.Ordinal));
        Assert.Equal(
            new[] { "5:3", "6:3", "7:3", "8:3" },
            report.Sites["Test.Trace.Classify"].Select(site => $"{site.Location.Line}:{site.Location.Column}"));
    }

    [Fact]
    public void EntryDescriptor_CombinesTargetLogicHash_WithSpecContentHash()
    {
        // The descriptor hash is Combine(function Logic Hash, spec content
        // hash) — not the bare function hash. Function hashes deliberately
        // exclude spec blocks, so a descriptor carrying only the function
        // hash would make spec-block edits invisible to the scheduler's
        // dirty detection (stale decorations for edited claims).
        var module = Parse("""
            module Test.Hash

            pure Increment(n: Integer): Integer
            {
              return n + 1

              verify "Increment basic" {
                (1) == 2
              }
            }
            """);

        using var driver = IncrementalDriver.Create(
            new[] { ("hash.trulic", module) }, configuredSeverities: null);
        var entry = driver.ListEntries()[0];
        var functionHash = driver.CurrentTargetHashes()["Test.Hash.Increment"];

        Assert.NotEqual(0UL, entry.LogicHash);
        // Derived from the function hash but not equal to it.
        Assert.NotEqual(functionHash, entry.LogicHash);
    }

    [Theory]
    [InlineData("Desk.Quote", """
        module Desk
        pure Quote(n: Integer): Boolean
        {
          return n < 20

          verify "example" { (20) == false }
          verify "law" forall (n) { (n) == (n <= 20) }
        }
        """)]
    [InlineData("Desk.Status", """
        module Desk
        union Status {
          Open
          Closed
          transitions {
            init Open
            Close(n: Integer) {
              Open => Closed when n < 20
            }
            verify "example" { Close(Open, (20)) rejects NotAllowed }
            verify "law" forall (n) { Close(Open, n) == Closed }
          }
        }
        """)]
    public void ExampleInputEditsInvalidateForallEvidenceWithoutChangingTheRule(string target, string source)
    {
        using var driver = IncrementalDriver.Create([("desk.trulic", Parse(source))], configuredSeverities: null);
        ulong Key() => Assert.Single(driver.ListEntries(), e => e.Kind == EntryKind.Forall).LogicHash;
        var before = Key();
        var logic = driver.CurrentTargetHashes()[target];
        driver.ApplyEdit("desk.trulic", Parse(source.Replace("(20)", "(21)", StringComparison.Ordinal)));
        Assert.NotEqual(before, Key());
        Assert.Equal(logic, driver.CurrentTargetHashes()[target]);
    }

    /// <summary>A row runs again after an edit of the example it names, or of the step that its history continues.</summary>
    [Theory]
    [InlineData("Total_reads", "Total: 4", "Total: 3", """
        module Desk

        shape Item { Total: Integer
          example Ex { Total: 4 } }

        pure Total(i: Item): Integer
        {
          return i.Total

          verify "reads" { (Item.Ex) == 4 }
        }
        """)]
    [InlineData("recover_Case3", "[Bad(0)]", "[Bad(1)]", """
        module Desk

        error Err { Invalid }
        union Event { Bad(N: Integer), Good }
        union State {
          Idle
          Done
          transitions {
            init Idle
            Event {
              Bad(n): _ => Done
                check n > 0 rejects Err.Invalid
              Good: _ => Done
            }
            verify "recover" {
              [Bad(1)] == Done
              [Bad(0)] rejects Err.Invalid
              then [Good] == Done
            }
          }
        }
        """)]
    public void AnEditOfWhatARowReads_MovesTheHashOfTheRow(string entry, string find, string replace, string source)
    {
        using var driver = IncrementalDriver.Create([("desk.trulic", Parse(source))], configuredSeverities: null);
        ulong Key() => Assert.Single(driver.ListEntries(), e => e.Kind == EntryKind.Verify && e.Name.EndsWith(entry, StringComparison.Ordinal)).LogicHash;
        var before = Key();

        driver.ApplyEdit("desk.trulic", Parse(source.Replace(find, replace, StringComparison.Ordinal)));

        Assert.NotEqual(before, Key());
    }

    /// <summary>The name of a decision's entry holds its line. An edit above can give that name to the next decision of the
    /// function, which must not take the answer of the first.</summary>
    [Fact]
    public void TwoDecisionsThatSwapALine_DoNotShareAHash()
    {
        static string Source(string above) => $$"""
            module Desk

            pure Fee(a: Integer, b: Boolean): Integer
            {
              {{above}}let one = match (a, b) { (< 20, _) => 5, (_, _) => 7 }
              let two = match (a, b) { (> 20, _) => 5, (_, _) => 7 }
              return one + two

              verify "fees" { (19, true) == 12 }
            }
            """;
        using var driver = IncrementalDriver.Create([("desk.trulic", Parse(Source("")))], configuredSeverities: null);
        Dictionary<string, ulong> OnLineSix() => driver.ListEntries()
            .Where(e => e.Kind == EntryKind.ModuleVc && e.Line == 6).ToDictionary(e => e.Name, e => e.LogicHash);
        var second = OnLineSix();

        driver.ApplyEdit("desk.trulic", Parse(Source("// a note\n  ")));

        var first = OnLineSix();
        Assert.NotEmpty(first);
        Assert.Equal(second.Keys, first.Keys);
        Assert.All(first, entry => Assert.NotEqual(second[entry.Key], entry.Value));
    }

    [Fact]
    public void ApplyEdit_VerifyRowOnlyEdit_ChangesThatEntryHash_AndNothingElse()
    {
        // Editing only a verify row's expectation must change that row's
        // descriptor hash (so the scheduler re-runs it) while leaving the
        // sibling row's hash AND the function's target hash unchanged (so
        // nothing else re-runs and execution caching stays intact).
        var before = Parse("""
            module Test.SpecEdit

            pure F(n: Integer): Integer
            {
              return n * 2

              verify "rows" {
                (1) == 2
                (2) == 4
              }
            }
            """);
        var after = Parse("""
            module Test.SpecEdit

            pure F(n: Integer): Integer
            {
              return n * 2

              verify "rows" {
                (1) == 2
                (2) == 5
              }
            }
            """);

        using var driver = IncrementalDriver.Create(new[] { ("spec.trulic", before) }, configuredSeverities: null);
        var targetHashBefore = driver.CurrentTargetHashes()["Test.SpecEdit.F"];
        var entriesBefore = driver.ListEntries().ToDictionary(e => e.Name, e => e.LogicHash);

        driver.ApplyEdit("spec.trulic", after);

        var targetHashAfter = driver.CurrentTargetHashes()["Test.SpecEdit.F"];
        var entriesAfter = driver.ListEntries().ToDictionary(e => e.Name, e => e.LogicHash);

        // Function logic unchanged → target hash unchanged (execution caching intact).
        Assert.Equal(targetHashBefore, targetHashAfter);

        // The edited row changed hash and its sibling did not. The function's
        // dead-outcome entry changed too: its rows decide which outcomes it
        // asks Z3 about (#1276).
        Assert.Equal(entriesBefore.Keys.ToHashSet(), entriesAfter.Keys.ToHashSet());
        Assert.Equal(3, entriesAfter.Count);
        var changed = entriesBefore.Keys.Where(k => entriesBefore[k] != entriesAfter[k]).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["F_rows_Case2", "dead_outcomes_F"], changed);
    }

    [Fact]
    public void ApplyEdit_ProofClaimOnlyEdit_ChangesProofEntryHash_NotVerifyOrTarget()
    {
        // Editing only a proof's claim must change the proof descriptor's
        // hash while the function target hash and the verify entry's hash
        // stay identical — the scheduler then re-discharges exactly the
        // edited claim.
        var before = Parse("""
            module Test.ProofEdit

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "basic" {
                (2) == 4
              }
              verify "doubles" forall (n) {
                (n) == n + n
              }
            }
            """);
        var after = Parse("""
            module Test.ProofEdit

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "basic" {
                (2) == 4
              }
              verify "doubles" forall (n) where n >= 0 {
                (n) >= n
              }
            }
            """);

        using var driver = IncrementalDriver.Create(new[] { ("proof.trulic", before) }, configuredSeverities: null);
        var targetHashBefore = driver.CurrentTargetHashes()["Test.ProofEdit.Double"];
        ulong VerifyHash() => driver.ListEntries().Single(e => e.Kind == EntryKind.Verify).LogicHash;
        ulong ProofHash() => driver.ListEntries().Single(e => e.Kind == EntryKind.Forall).LogicHash;
        var verifyBefore = VerifyHash();
        var proofBefore = ProofHash();

        driver.ApplyEdit("proof.trulic", after);

        Assert.Equal(targetHashBefore, driver.CurrentTargetHashes()["Test.ProofEdit.Double"]);
        Assert.Equal(verifyBefore, VerifyHash());
        Assert.NotEqual(proofBefore, ProofHash());
    }

    [Fact]
    public void ApplyEdit_ClaimOnlyHelperEdit_ChangesTheClaimHash_NotTarget()
    {
        // A helper referenced only inside a `verify … forall` claim is not
        // part of the target function's executable Logic Hash. The claim
        // descriptor still has to move when that helper's logic changes, or
        // the live scheduler keeps serving the previous claim result.
        var before = Parse("""
            module Test.ClaimHelper

            pure Spec(n: Integer): Integer { return n + n }

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "matches spec" forall (n) {
                (n) == Spec(n)
              }
              verify "matches spec sampled" forall (n) {
                (n) == Spec(n)
              }
            }
            """);
        var after = Parse("""
            module Test.ClaimHelper

            pure Spec(n: Integer): Integer { return n + n + 1 }

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "matches spec" forall (n) {
                (n) == Spec(n)
              }
              verify "matches spec sampled" forall (n) {
                (n) == Spec(n)
              }
            }
            """);

        using var driver = IncrementalDriver.Create(new[] { ("claim-helper.trulic", before) }, configuredSeverities: null);
        var targetHashBefore = driver.CurrentTargetHashes()["Test.ClaimHelper.Double"];
        var proofBefore = ClaimHash("forall_Double_matches_spec");
        var sampledBefore = ClaimHash("forall_Double_matches_spec_sampled");

        driver.ApplyEdit("claim-helper.trulic", after);

        Assert.Equal(targetHashBefore, driver.CurrentTargetHashes()["Test.ClaimHelper.Double"]);
        Assert.NotEqual(proofBefore, ClaimHash("forall_Double_matches_spec"));
        Assert.NotEqual(sampledBefore, ClaimHash("forall_Double_matches_spec_sampled"));

        ulong ClaimHash(string entryName) =>
            driver.ListEntries().Single(e => e.Kind == EntryKind.Forall && e.Name == entryName).LogicHash;
    }

    [Fact]
    public void ApplyEdit_VerifyOnlyHelperEdit_ChangesVerifyHash_NotTarget()
    {
        // Same class of staleness as the forall case, but for a
        // helper referenced only inside a verify assertion. Verify blocks are
        // excluded from the target's transitive Logic Hash, so editing that
        // helper must still move the verify descriptor's hash or the live
        // scheduler keeps decorating the row with a stale "Verified".
        var before = Parse("""
            module Test.VerifyHelper

            pure Spec(n: Integer): Integer { return n + n }

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "matches spec" {
                (3) == Spec(3)
              }
            }
            """);
        var after = Parse("""
            module Test.VerifyHelper

            pure Spec(n: Integer): Integer { return n + n + 1 }

            pure Double(n: Integer): Integer
            {
              return n * 2

              verify "matches spec" {
                (3) == Spec(3)
              }
            }
            """);

        using var driver = IncrementalDriver.Create(new[] { ("verify-helper.trulic", before) }, configuredSeverities: null);
        var targetHashBefore = driver.CurrentTargetHashes()["Test.VerifyHelper.Double"];
        var verifyBefore = driver.ListEntries().Single(e => e.Kind == EntryKind.Verify && e.TargetFunction == "Test.VerifyHelper.Double").LogicHash;

        driver.ApplyEdit("verify-helper.trulic", after);

        Assert.Equal(targetHashBefore, driver.CurrentTargetHashes()["Test.VerifyHelper.Double"]);
        Assert.NotEqual(verifyBefore, driver.ListEntries().Single(e => e.Kind == EntryKind.Verify && e.TargetFunction == "Test.VerifyHelper.Double").LogicHash);
    }

    [Fact]
    public void ApplyEdit_CommentOnlyEdit_LeavesEveryEntryHashUnchanged()
    {
        // Spec-content hashing must not regress the cache-hit guarantee:
        // comments and source positions are stripped before hashing, so a
        // comment edit (which shifts every location) changes no entry hash.
        var before = Parse("""
            module Test.CommentEdit

            pure F(n: Integer): Integer
            {
              return n * 2

              verify "rows" {
                (1) == 2
              }
              verify "identity bound" forall (n) where n >= 0 {
                (n) >= n
              }
            }
            """);
        var after = Parse("""
            module Test.CommentEdit

            // a comment that shifts every location below it
            pure F(n: Integer): Integer
            {
              return n * 2

              verify "rows" {
                (1) == 2
              }
              verify "identity bound" forall (n) where n >= 0 {
                (n) >= n
              }
            }
            """);

        using var driver = IncrementalDriver.Create(new[] { ("comment.trulic", before) }, configuredSeverities: null);
        var entriesBefore = driver.ListEntries().ToDictionary(e => e.Name, e => e.LogicHash);

        driver.ApplyEdit("comment.trulic", after);

        var entriesAfter = driver.ListEntries().ToDictionary(e => e.Name, e => e.LogicHash);
        // Every entry but the dead-outcome one: its findings name lines, so
        // its hash folds in every location of the function (#1276).
        Assert.Equal(
            entriesBefore.Where(kv => kv.Key != "dead_outcomes_F"),
            entriesAfter.Where(kv => kv.Key != "dead_outcomes_F"));
        Assert.NotEqual(entriesBefore["dead_outcomes_F"], entriesAfter["dead_outcomes_F"]);
    }

    [Fact]
    public void ApplyEdit_ChangesTargetHash_WhenFunctionBodyChanges()
    {
        var before = Parse("""
            module Test.Edit

            pure F(n: Integer): Integer
            {
              return n + 1

              verify "F basic" {
                (1) == 2
              }
            }
            """);

        using var driver = IncrementalDriver.Create(
            new[] { ("edit.trulic", before) }, configuredSeverities: null);
        var hashBefore = driver.CurrentTargetHashes()["Test.Edit.F"];

        var after = Parse("""
            module Test.Edit

            pure F(n: Integer): Integer
            {
              return n + 100

              verify "F basic" {
                (1) == 2
              }
            }
            """);
        driver.ApplyEdit("edit.trulic", after);

        var hashAfter = driver.CurrentTargetHashes()["Test.Edit.F"];
        Assert.NotEqual(hashBefore, hashAfter);
    }

    [Fact]
    public void ApplyEdit_PreservesTargetHash_WhenOnlyCommentsChange()
    {
        // Logic Hash strips comments and source locations from the AST hash,
        // so a comment-only edit must yield identical hashes — that's the
        // scheduler's cache-hit guarantee for harmless edits.
        var before = Parse("""
            module Test.Comment

            pure G(n: Integer): Integer
            {
              return n

              verify "G basic" {
                (1) == 2
              }
            }
            """);

        using var driver = IncrementalDriver.Create(
            new[] { ("c.trulic", before) }, configuredSeverities: null);
        var hashBefore = driver.CurrentTargetHashes()["Test.Comment.G"];

        var after = Parse("""
            module Test.Comment

            // a new comment on G
            pure G(n: Integer): Integer
            {
              // commentary
              return n

              verify "G basic" {
                (1) == 2
              }
            }
            """);
        driver.ApplyEdit("c.trulic", after);

        var hashAfter = driver.CurrentTargetHashes()["Test.Comment.G"];
        Assert.Equal(hashBefore, hashAfter);
    }

    [Fact]
    public void ApplyEdit_OnPreviouslyUnknownPath_AddsModule()
    {
        using var driver = IncrementalDriver.Create(Array.Empty<(string, SourceModule)>(), configuredSeverities: null);

        var module = Parse("""
            module Test.New

            pure H(n: Integer): Integer
            {
              return n

              verify "H basic" {
                (1) == 2
              }
            }
            """);
        driver.ApplyEdit("new.trulic", module);

        Assert.Equal(
            ["H_H_basic:Verify", "dead_outcomes_H:DeadOutcomes"],
            driver.ListEntries().Select(e => $"{e.Name}:{e.Kind}"));
        Assert.True(driver.CurrentTargetHashes().ContainsKey("Test.New.H"));
    }

    [Fact]
    public void RemoveModule_DropsItsEntries()
    {
        var module = Parse("""
            module Test.Drop

            pure I(n: Integer): Integer
            {
              return n

              verify "I basic" {
                (1) == 2
              }
            }
            """);

        using var driver = IncrementalDriver.Create(
            new[] { ("drop.trulic", module) }, configuredSeverities: null);
        Assert.Equal(2, driver.ListEntries().Count);

        driver.RemoveModule("drop.trulic");

        Assert.Empty(driver.ListEntries());
        Assert.False(driver.CurrentTargetHashes().ContainsKey("Test.Drop.I"));
    }

    [Fact]
    public void ExecuteEntries_OnVerifyDescriptor_ProducesMatchingResult()
    {
        var module = Parse("""
            module Test.Exec

            pure Triple(n: Integer): Integer
            {
              return n * 3

              verify "Triple basic" {
                (2) == 6
              }
            }
            """);

        using var driver = IncrementalDriver.Create(
            new[] { ("exec.trulic", module) }, configuredSeverities: null);
        var verifyEntry = driver.ListEntries().Single(e => e.Kind == EntryKind.Verify);
        var run = driver.ExecuteEntries(new[] { verifyEntry });

        var verifyResults = run.Results.Where(r => r.EntryName == verifyEntry.Name).ToList();
        var verified = Assert.Single(verifyResults);
        Assert.Equal(VerificationState.Verified, verified.State);
    }

    [Fact]
    public void ExecuteEntries_OnADeadOutcomeEntry_ReportsWhatTrulicCompileReports()
    {
        // Oracle: the cold runner's TRULIC3022 on the same source (#1276).
        var path = Path.Combine(_tempDir, "dead.trulic");
        File.WriteAllText(path, DeadOutcomeRuleTests.DeadElseSource);
        var cold = VerifyRunner.RunFiles([path], cacheRoot: null).Diagnostics
            .Where(d => d.Code == Trulic.Compiler.Diagnostics.DiagnosticCodes.UnreachableOutcome)
            .Select(d => $"{d.Location.Line}:{d.Location.Column} {d.Message}")
            .ToList();
        Assert.NotEmpty(cold);

        using var driver = IncrementalDriver.Create(new[] { (path, Parse(DeadOutcomeRuleTests.DeadElseSource)) }, configuredSeverities: null);
        var entry = driver.ListEntries().Single(e => e.Kind == EntryKind.DeadOutcomes);
        var run = driver.ExecuteEntries(new[] { entry });

        var report = Assert.Single(run.DeadOutcomes);
        Assert.Equal((entry.Name, "Test.Dead.Sign", path, entry.LogicHash),
            (report.EntryName, report.TargetFunction, report.SourceFile, report.LogicHash));
        Assert.Equal(cold, report.Findings.Select(f => $"{f.Diagnostic.Location.Line}:{f.Diagnostic.Location.Column} {f.Diagnostic.Message}"));
        // The entry produces no result: it is no obligation.
        Assert.Empty(run.Results);
    }

    /// <summary>
    /// A row that calls a helper only from its inputs runs other code once
    /// the helper changes, so the dead-outcome entry, whose report holds the
    /// rows the editor's obligation reads, changes with it, as the row's own
    /// entry does (Codex r4441000745). Its hash folded in the target and the
    /// rows' text only, so the report stayed current and kept the rows of
    /// the old helper.
    /// </summary>
    [Fact]
    public void ADeadOutcomeEntry_ChangesWithAHelperItsRowsCall()
    {
        const string source = """
            module Test.RowHelper

            pure Seed(): Integer
            {
              return 1
            }

            pure Sign(n: Integer): Integer
            {
              if (n > 0) {
                return 1
              }
              return 0

              verify "sign" {
                (Seed()) == 1
              }
            }
            """;
        (ulong Row, ulong Dead) Hashes(string text)
        {
            using var driver = IncrementalDriver.Create(new[] { ("row-helper.trulic", Parse(text)) }, configuredSeverities: null);
            var entries = driver.ListEntries().Where(e => e.TargetFunction == "Test.RowHelper.Sign").ToList();
            return (entries.Single(e => e.Kind == EntryKind.Verify).LogicHash,
                entries.Single(e => e.Kind == EntryKind.DeadOutcomes).LogicHash);
        }

        var before = Hashes(source);
        var after = Hashes(source.ReplaceLineEndings("\n").Replace("return 1\n}\n\npure Sign", "return -1\n}\n\npure Sign", StringComparison.Ordinal));

        Assert.NotEqual(before.Row, after.Row);
        Assert.NotEqual(before.Dead, after.Dead);
    }

    /// <summary>
    /// A function that shares its name with a union whose transitions carry
    /// rows shares the rows' target name with it (review B8): the two are one
    /// dead-outcome entry, whose hash covers both, so an edit of the helper
    /// the transition's guard calls retires the report. The block's entry
    /// was dropped for the function's, whose hash does not reach `Ok`, and
    /// the editor kept the guard row's report of the old `Ok`.
    /// </summary>
    [Fact]
    public void AFunctionNamedAsAUnion_SharesOneDeadOutcomeEntryWithItsTransitions()
    {
        const string source = """
            module Test.Named

            pure Ok(n: Integer): Boolean
            {
              if (n > 1) {
                return true
              }
              return false

              verify "ok" {
                (0) == false
              }
            }

            pure Door(n: Integer): Boolean
            {
              return n > 0

              verify "door" {
                (1) == true
              }
            }

            union Door {
              Closed
              Locked

              transitions {
                Lock(turns: Integer) {
                  Closed => Locked when Ok(turns)
                  Closed => unchanged
                }

                verify "locking" {
                  Lock(Closed, 2) == Door.Locked
                }
              }
            }
            """;
        (ulong Entry, ulong Map) Hashes(string text)
        {
            var module = Parse(text);
            using var driver = IncrementalDriver.Create(new[] { ("named.trulic", module) }, configuredSeverities: null);
            var entry = driver.ListEntries().Single(e => e.Kind == EntryKind.DeadOutcomes && e.TargetFunction == "Test.Named.Door");
            return (entry.LogicHash, IncrementalDriver.DeadOutcomeHashes([module.Module])["Test.Named.Door"]);
        }

        var before = Hashes(source);
        var after = Hashes(source.Replace("if (n > 1) {", "if (n > 2) {", StringComparison.Ordinal));

        Assert.Equal(before.Entry, before.Map);
        Assert.Equal(after.Entry, after.Map);
        Assert.NotEqual(before.Entry, after.Entry);
    }

    [Fact]
    public void ExecuteEntries_OnADeadOutcomeEntryWithNothingDead_ReportsNoFinding()
    {
        var source = DeadOutcomeRuleTests.DeadElseSource.Replace("if (n >= 0)", "if (n > 0)", StringComparison.Ordinal);
        using var driver = IncrementalDriver.Create(new[] { ("live.trulic", Parse(source)) }, configuredSeverities: null);
        var entry = driver.ListEntries().Single(e => e.Kind == EntryKind.DeadOutcomes);

        var report = Assert.Single(driver.ExecuteEntries(new[] { entry }).DeadOutcomes);

        Assert.Equal(("Test.Dead.Sign", 0), (report.TargetFunction, report.Findings.Count));
    }

    [Fact]
    public void ExecuteEntries_AcrossEdits_ReflectsBodyChange()
    {
        var passing = Parse("""
            module Test.Oracle

            pure F(n: Integer): Integer
            {
              return n + 2

              verify "F basic" {
                (2) == 4
              }
            }
            """);

        using var driver = IncrementalDriver.Create(
            new[] { ("o.trulic", passing) }, configuredSeverities: null);
        var entry = driver.ListEntries().Single(e => e.Kind == EntryKind.Verify);

        var firstRun = driver.ExecuteEntries(new[] { entry });
        var firstResult = firstRun.Results.Single(r => r.EntryName == entry.Name);
        Assert.Equal(VerificationState.Verified, firstResult.State);

        // Edit the body so the same verify now fails.
        var failing = Parse("""
            module Test.Oracle

            pure F(n: Integer): Integer
            {
              return n + 100

              verify "F basic" {
                (2) == 4
              }
            }
            """);
        driver.ApplyEdit("o.trulic", failing);

        var entryAfter = driver.ListEntries().Single(e => e.Kind == EntryKind.Verify);
        var secondRun = driver.ExecuteEntries(new[] { entryAfter });
        var secondResult = secondRun.Results.Single(r => r.EntryName == entryAfter.Name);
        Assert.Equal(VerificationState.Failed, secondResult.State);
    }

    [Fact]
    public void ExecuteEntries_AgreesWithVerifyRunnerOracle_OnSameSource()
    {
        var source = """
            module Test.Oracle.Match

            pure F(n: Integer): Integer
            {
              return n * 2

              verify "F basic" {
                (3) == 6
              }
            }
            """;

        // Oracle: cold VerifyRunner on the same source written to disk.
        var sourceFile = Path.Combine(_tempDir, "f.trulic");
        File.WriteAllText(sourceFile, source);
        var oracleRun = VerifyRunner.Run(_tempDir);

        // System under test: IncrementalDriver against the pre-parsed module.
        var module = Parse(source);
        using var driver = IncrementalDriver.Create(
            new[] { (sourceFile, module) }, configuredSeverities: null);
        var driverRun = driver.ExecuteEntries(driver.ListEntries());

        // The verify row's state must match across the two paths. Other
        // rows (module VCs, etc.) may differ in count because oracle runs
        // them globally and the driver does too — only the verify state
        // is the contract here.
        var oracleVerify = oracleRun.Results.Single(r => r.EntryName.StartsWith("F_", StringComparison.Ordinal));
        var driverVerify = driverRun.Results.Single(r => r.EntryName.StartsWith("F_", StringComparison.Ordinal));
        Assert.Equal(oracleVerify.State, driverVerify.State);
    }

    [Fact]
    public void ExecuteEntries_PhaseEModuleVcs_AreFilteredToRequestedTargets()
    {
        // Two functions in one module, each declaring a rejection variant that
        // synthesises a rejection-completeness module VC (target = the function).
        // Requesting only one function's claims must not surface the OTHER
        // function's module VC — Phase E is filtered to requested targets
        // exactly as Phase D is (#426).
        var module = Parse("""
            module Test.Scope

            error E {
              Bad
            }

            pure Covered(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Bad
            {
              return n + 1

              verify "ok" { (5) == 6 }
              verify "rejects negative" { (-1) rejects E.Bad }
              verify "c" forall (n) { (n) == n + 1 }
            }

            pure Unrelated(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Bad
            {
              return n + 1

              verify "ok" { (5) == 6 }
              verify "rejects negative" { (-1) rejects E.Bad }
            }
            """);
        using var driver = IncrementalDriver.Create(new[] { ("scope.trulic", module) }, configuredSeverities: null);

        // Request only Covered's claims — its conjecture is Fast-tier, so the
        // async phases (D forall, E module VCs) run for the module
        // (Instant-only batches skip them entirely).
        var requested = driver.ListEntries()
            .Where(e => e.TargetFunction == "Test.Scope.Covered")
            .ToList();
        Assert.NotEmpty(requested);

        var run = driver.ExecuteEntries(requested);

        Assert.True(run.Results.Count > 0,
            "no results; diagnostics: " + string.Join(" | ",
                run.Diagnostics.Select(d => $"{d.Code}:{d.Severity}:{d.Message}")));

        // No result row — verify or module VC — may target
        // a function the caller did not request: result keys ⊆ requested targets.
        var requestedTargets = requested
            .Select(e => e.TargetFunction)
            .ToHashSet(StringComparer.Ordinal);
        Assert.All(run.Results, r =>
            Assert.True(
                requestedTargets.Contains(r.TargetFunction)
                    || requestedTargets.Any(t => r.TargetFunction.StartsWith(t + ".", StringComparison.Ordinal)),
                $"leaked result for unrequested target {r.TargetFunction} ({r.EntryName})"));

        // The requested function's rejection-completeness VC is present; the
        // unrelated function's is not.
        Assert.Contains(run.Results, r =>
            r.Claim == ModuleVcClaim.RejectionCompleteness
                && r.TargetFunction == "Test.Scope.Covered");
        Assert.DoesNotContain(run.Results, r => r.TargetFunction == "Test.Scope.Unrelated");
    }

    [Fact]
    public void ListEntries_EnumeratesModuleVcDescriptors_MatchingDischargeExactly()
    {
        // #311: module VCs are first-class descriptors — Kind = ModuleVc with a
        // Claim family — and every descriptor's identity (name / location /
        // target / claim) equals the row its discharge produces.
        //
        // Tier is the one field that is a SCHEDULE, not an identity: a
        // rejection-completeness descriptor with a construction site is
        // scheduled Fast because the outcome depends on the solver, and a
        // passing verify row witnessing that variant closes it at Instant
        // instead (ADR-0010, and RejectionCompletenessGenerator says so at the
        // site). Since #859 every legal rejection contract carries such a row,
        // so the upgrade is the normal case rather than the exception — both
        // directions are asserted below with exact counts, so a descriptor that
        // stopped predicting the schedule fails just as loudly as one whose
        // witness stopped upgrading.
        var module = Parse("""
            module Test.MVc

            type PositiveInt: Integer check value > 0 rejects Inv("not positive")

            error E { Missing }

            pure Guard(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Missing
            {
              return n

              verify "ok" {
                (5) == 5
                (-1) rejects E.Missing
              }
            }
            """);
        using var driver = IncrementalDriver.Create(new[] { ("mvc.trulic", module) }, configuredSeverities: null);

        var vcEntries = driver.ListEntries().Where(e => e.Kind == EntryKind.ModuleVc).ToList();
        Assert.Contains(vcEntries, e =>
            e.Claim == ModuleVcClaim.CheckSatisfiability && e.TargetFunction == "Test.MVc.PositiveInt");
        Assert.Contains(vcEntries, e =>
            e.Claim == ModuleVcClaim.RejectionCompleteness && e.TargetFunction == "Test.MVc.Guard");

        var run = driver.ExecuteEntries(vcEntries);
        var witnessUpgrades = 0;
        var tiersAgreed = 0;
        foreach (var entry in vcEntries)
        {
            var row = run.Results.Single(r =>
                r.EntryName == entry.Name && r.TargetFunction == entry.TargetFunction);
            Assert.Equal(EntryKind.ModuleVc, entry.Kind);
            Assert.Equal(entry.Line, row.Line);
            Assert.Equal(entry.Column, row.Column);
            Assert.Equal(entry.Claim, row.Claim);
            Assert.NotEqual(0UL, entry.LogicHash);

            if (entry.Tier == row.Tier)
            {
                tiersAgreed++;
                continue;
            }

            Assert.Equal(ModuleVcClaim.RejectionCompleteness, entry.Claim);
            Assert.Equal(VcTier.Fast, entry.Tier);
            Assert.Equal(VcTier.Instant, row.Tier);
            witnessUpgrades++;
        }

        // `Guard` owes one variant and the verify block witnesses it; the alias
        // check-satisfiability VC has no witness channel at all.
        Assert.Equal(1, witnessUpgrades);
        Assert.Equal(vcEntries.Count - 1, tiersAgreed);
    }

    [Fact]
    public void ExecuteEntries_DischargesOnlyRequestedModuleVc_NotSiblingInSameModule()
    {
        // Per-descriptor filtering: two check-sat VCs live in one module;
        // requesting only A's must not discharge B's, even though synthesis is
        // whole-module for context.
        var module = Parse("""
            module Test.Filter

            type A: Integer check value > 0 rejects InvA("bad")
            type B: Integer check value > 0 rejects InvB("bad")
            """);
        using var driver = IncrementalDriver.Create(new[] { ("f.trulic", module) }, configuredSeverities: null);
        var vcA = driver.ListEntries().Single(e =>
            e.Kind == EntryKind.ModuleVc && e.TargetFunction == "Test.Filter.A");

        var run = driver.ExecuteEntries(new[] { vcA });

        Assert.Contains(run.Results, r =>
            r.Claim == ModuleVcClaim.CheckSatisfiability && r.TargetFunction == "Test.Filter.A");
        Assert.DoesNotContain(run.Results, r => r.TargetFunction == "Test.Filter.B");
    }

    [Fact]
    public void ExecuteEntries_InstantLane_DischargesDisjointInvariantVc_SolverFree()
    {
        // A disjoint invariant-preservation VC is enumerated Instant. Requesting
        // it alone forms an Instant-only batch (wantsAsync = false), yet Phase E
        // still discharges it — Verified at Instant, without invoking the solver.
        var module = Parse("""
            module Test.Inv

            union S { Pending, Active }

            shape Account {
              Balance: Integer
              Status: S

              transitions on Status {
                Activate: Pending => Active
              }

              check Balance >= 0 rejects Bad("neg")
            }
            """);
        using var driver = IncrementalDriver.Create(new[] { ("inv.trulic", module) }, configuredSeverities: null);
        var invVc = driver.ListEntries().Single(e =>
            e.Kind == EntryKind.ModuleVc && e.Claim == ModuleVcClaim.InvariantPreservation);
        Assert.Equal(VcTier.Instant, invVc.Tier);

        var run = driver.ExecuteEntries(new[] { invVc });

        var row = run.Results.Single(r => r.EntryName == invVc.Name);
        Assert.Equal(VerificationState.Verified, row.State);
        Assert.Equal(VcTier.Instant, row.Tier);
    }

    [Fact]
    public void ApplyEdit_MovesModuleVcDescriptorHash_WhenOwningShapeChanges()
    {
        // The invariant VC targets Module.Shape.Transformer, which is not itself
        // a target-hash key; its descriptor hash must still move when the owning
        // shape's logic changes, or the scheduler never re-dispatches it.
        var before = Parse("""
            module Test.InvEdit

            union S { Pending, Active }

            shape Account {
              Balance: Integer
              Status: S

              transitions on Status {
                Deposit(amount: Integer) {
                  Active => Active
                    with { Balance: Balance + amount }
                }
              }

              check Balance >= 0 rejects Bad("neg")
            }
            """);
        var after = Parse("""
            module Test.InvEdit

            union S { Pending, Active }

            shape Account {
              Balance: Integer
              Status: S

              transitions on Status {
                Deposit(amount: Integer) {
                  Active => Active
                    with { Balance: Balance - amount }
                }
              }

              check Balance >= 0 rejects Bad("neg")
            }
            """);
        using var driver = IncrementalDriver.Create(new[] { ("ie.trulic", before) }, configuredSeverities: null);
        ulong InvHash() => driver.ListEntries()
            .Single(e => e.Kind == EntryKind.ModuleVc && e.Claim == ModuleVcClaim.InvariantPreservation)
            .LogicHash;
        var hashBefore = InvHash();
        Assert.NotEqual(0UL, hashBefore);

        driver.ApplyEdit("ie.trulic", after);

        Assert.NotEqual(hashBefore, InvHash());
    }

    [Fact]
    public void ExecuteEntries_ModuleVcOnlyBatch_ScopesProofDischargeToOwningModule()
    {
        // For a module-VC-ONLY batch, phase D must scope to the
        // VC's REAL owning module so the index of proven claims holds the
        // module's claims (no discharge reads it yet, ADR-0003). The owning
        // module is resolved by source file — ModuleOf on a 3-segment
        // invariant target (Module.Shape.Transformer) yields a bogus
        // Module.Shape that scopes phase D to nothing. Observable
        // via the proof cache: the module's proof discharges even though only the
        // invariant VC was requested.
        var source = """
            module Test.ReqMod

            union S { Pending, Active }

            shape Account {
              Balance: Integer
              Status: S

              transitions on Status {
                Deposit(amount: Integer) {
                  Active => Active
                    with { Balance: Balance + amount }
                }

                verify "deposit adds" {
                  Deposit(Account { Balance: 5, Status: S.Active }, 3) is { Balance: 8 }
                }
              }

              check Balance >= 0 rejects Bad("neg")
            }

            pure Twice(n: Integer): Integer
            {
              return n * 2

              verify "sample" { (2) == 4 }
              verify "twice is plus self" forall (n) { (n) == n + n }
            }
            """;
        var path = Path.Combine(_tempDir, "reqmod.trulic");
        File.WriteAllText(path, source);
        var cacheRoot = Path.Combine(_tempDir, "cache");
        using var driver = IncrementalDriver.Create(new[] { (path, Parse(source)) }, configuredSeverities: null, cacheRoot: cacheRoot);

        var invVc = driver.ListEntries().Single(e =>
            e.Kind == EntryKind.ModuleVc && e.Claim == ModuleVcClaim.InvariantPreservation);
        // Overlapping (Deposit writes Balance, check reads Balance) → Background,
        // so the async lane runs phase D.
        Assert.Equal(VcTier.Background, invVc.Tier);

        driver.ExecuteEntries(new[] { invVc });

        var cached = ProofCache.LoadAllEntries(cacheRoot);
        Assert.Contains(cached, e => e.Claim.TargetFunction == "Test.ReqMod.Twice");
    }

    [Fact]
    public void ApplyEdit_MovesRejectionVcHash_WhenOnlyWitnessVerifyChanges()
    {
        // A rejection VC discharges witness-first — a passing
        // `(args) rejects E.V` verify row on the target function witnesses the
        // variant (Instant) vs the symbolic solver (Fast). Verify blocks are
        // excluded from the function's transitive Logic Hash, so editing only a
        // witness row (body unchanged) must still move the rejection VC's
        // descriptor hash, or the LSP keeps publishing the stale result.
        var before = Parse("""
            module Test.WitEdit

            error E { Bad }

            pure F(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Bad
            {
              return n

              verify "ok" { (5) == 5 }
              verify "bad witness" { (0 - 1) rejects E.Bad }
            }
            """);
        var after = Parse("""
            module Test.WitEdit

            error E { Bad }

            pure F(n: Integer): Integer
              rejects E
              check n >= 0 rejects E.Bad
            {
              return n

              verify "ok" { (5) == 5 }
              verify "bad witness" { (0 - 2) rejects E.Bad }
            }
            """);
        using var driver = IncrementalDriver.Create(new[] { ("we.trulic", before) }, configuredSeverities: null);
        ulong RejectHash() => driver.ListEntries()
            .Single(e => e.Kind == EntryKind.ModuleVc
                && e.Claim == ModuleVcClaim.RejectionCompleteness
                && e.Name.Contains("Bad", StringComparison.Ordinal))
            .LogicHash;
        var targetBefore = driver.CurrentTargetHashes()["Test.WitEdit.F"];
        var hashBefore = RejectHash();

        driver.ApplyEdit("we.trulic", after);

        // Function body logic is unchanged → target hash unchanged.
        Assert.Equal(targetBefore, driver.CurrentTargetHashes()["Test.WitEdit.F"]);
        // The witness verify changed → the rejection VC must be re-dirtied.
        Assert.NotEqual(hashBefore, RejectHash());
    }

    [Fact]
    public void ListEntries_MultiArrowInvariantEntry_ProducesDistinctEntryNames()
    {
        // #311 P1: an invariant transition entry with >1 arrow and ≥1 check
        // must yield one uniquely-named VC per (arrow, check). Without an arrow
        // discriminator both arrows collapsed to the same EntryName, and the
        // LSP's ToDictionary(e => e.Name) reconcile threw on the first edit.
        var module = Parse("""
            module Test.MultiArrow

            union S { Pending, Active, Closed }

            shape Account {
              Balance: Integer
              Status: S

              transitions on Status {
                Reopen {
                  Closed => Active
                  Pending => Active
                }
              }

              check Balance >= 0 rejects Bad("neg")
            }
            """);
        using var driver = IncrementalDriver.Create(new[] { ("ma.trulic", module) }, configuredSeverities: null);
        var invVcs = driver.ListEntries()
            .Where(e => e.Kind == EntryKind.ModuleVc && e.Claim == ModuleVcClaim.InvariantPreservation)
            .ToList();

        // Two arrows × one check = two invariant VCs, with distinct names.
        Assert.Equal(2, invVcs.Count);
        Assert.Equal(2, invVcs.Select(e => e.Name).Distinct(StringComparer.Ordinal).Count());
        // Reproduces the exact throwing operation from RepositionDecorationsLocked.
        var byName = invVcs.ToDictionary(e => e.Name, StringComparer.Ordinal);
        Assert.Equal(2, byName.Count);
    }

    [Fact]
    public void Dispose_UnloadsTheAssemblyLoadContext()
    {
        // The evaluator refuses a row over a generic union, so the closure compiles and loads an ALC.
        var module = Parse("""
            module Test.Disp

            union Box<T> { Full(Item: T), Empty }

            pure J(n: Integer): Boolean
            {
              let box: Box<Integer> = Box.Full(n)
              return box != Box.Empty

              verify "J basic" {
                (3) == true
              }
            }
            """);
        var driver = IncrementalDriver.Create(
            new[] { ("d.trulic", module) }, configuredSeverities: null);

        // Trigger one execution so the ALC is actually populated.
        driver.ExecuteEntries(driver.ListEntries());
        Assert.False(driver.RowsOnEvaluator);

        // Dispose must not throw; subsequent calls would re-emit and
        // reload, but we don't exercise that here.
        driver.Dispose();
    }

    private static SourceModule Parse(string source)
    {
        var (module, diagnostics) = SourceModule.TryParse(source);
        Assert.NotNull(module);
        Assert.DoesNotContain(diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        return module;
    }

    [Fact]
    public void ExecuteEntries_RecompilesAndReGates_WhenBoundImplFileChanges()
    {
        // ADR-0005: editing a bound impl `.cs` (no `.trulic` change) must
        // invalidate the warm assembly so the purity gate re-runs against it.
        var trulicPath = Path.Combine(_tempDir, "M.trulic");
        var implPath = Path.Combine(_tempDir, "M.impl.cs");
        File.WriteAllText(trulicPath,
            "extern module Test.Ext impl \"M.impl.cs\"\n\npublic extern Run(data: Bytes): Bytes\n");

        const string pureImpl =
            "using Trulic.Runtime; namespace Test.Ext; public static partial class ExtFunctions { private static partial TrulicBytes Run__Impl(TrulicBytes data) => data; }";
        const string impureImpl =
            "using System; using Trulic.Runtime; namespace Test.Ext; public static partial class ExtFunctions { private static partial TrulicBytes Run__Impl(TrulicBytes data) => TrulicBytes.From(BitConverter.GetBytes(System.DateTime.Now.Ticks)); }";

        File.WriteAllText(implPath, pureImpl);
        var module = Parse(File.ReadAllText(trulicPath));
        using var driver = IncrementalDriver.Create(new[] { (trulicPath, module) }, configuredSeverities: null);

        var first = driver.ExecuteEntries(driver.ListEntries());
        Assert.DoesNotContain(first.Diagnostics, d => d.Code == "TRULIC3011");
        // A closure with an extern module compiles: only the load gates its host code.
        Assert.False(driver.RowsOnEvaluator);
        Assert.Null(driver.EvaluatorRefusal);

        // Edit the impl to an impure body without touching the .trulic, and
        // bump the mtime so the staleness check fires deterministically.
        File.WriteAllText(implPath, impureImpl);
        File.SetLastWriteTimeUtc(implPath, System.DateTime.UtcNow.AddMinutes(1));

        var second = driver.ExecuteEntries(driver.ListEntries());
        Assert.Contains(second.Diagnostics, d => d.Code == "TRULIC3011");
    }

    [Fact]
    public void ExecuteEntries_RecompilesWithError_WhenBoundImplFileDeleted()
    {
        // Deleting a bound impl file must also invalidate the warm assembly
        // (the stamp goes to "missing"), so the next run recompiles and reports
        // the now-missing impl rather than serving stale results.
        var trulicPath = Path.Combine(_tempDir, "D.trulic");
        var implPath = Path.Combine(_tempDir, "D.impl.cs");
        File.WriteAllText(trulicPath,
            "extern module Test.Ext impl \"D.impl.cs\"\n\npublic extern Run(data: Bytes): Bytes\n");
        File.WriteAllText(implPath,
            "using Trulic.Runtime; namespace Test.Ext; public static partial class ExtFunctions { private static partial TrulicBytes Run__Impl(TrulicBytes data) => data; }");
        var module = Parse(File.ReadAllText(trulicPath));
        using var driver = IncrementalDriver.Create(new[] { (trulicPath, module) }, configuredSeverities: null);

        var first = driver.ExecuteEntries(driver.ListEntries());
        Assert.DoesNotContain(first.Diagnostics, d => d.Code == "TRULIC3012");

        File.Delete(implPath);
        var second = driver.ExecuteEntries(driver.ListEntries());
        Assert.Contains(second.Diagnostics, d => d.Code == "TRULIC3012");
    }

    // A function verified only by a claim (TRULIC3001) beside a wrong row.
    private const string LoweredErrorSource = """
        module Test.Lowered

        pure Same(n: Integer): Integer
        {
          return n

          verify "is itself" forall (n: Integer) {
            (n) == n
          }
        }

        pure Twice(n: Integer): Integer
        {
          return n * 2

          verify "doubles" {
            (2) == 5
          }
        }
        """;

    private static Trulic.Compiler.Config.TrulicProjectConfig Lowering(string code) => new(
        new Dictionary<string, string>(),
        new Dictionary<string, Trulic.Compiler.Config.ConfigSeverityOverride>
        {
            [code] = Trulic.Compiler.Config.ConfigSeverityOverride.Warning,
        });

    [Theory]
    [InlineData("TRULIC3001")]
    [InlineData("TRULIC9999")]
    public void ExecuteEntries_MissingSuccessRowStopsEvaluation(string code)
    {
        using var driver = IncrementalDriver.Create(
            [("lowered.trulic", Parse(LoweredErrorSource))],
            configuredSeverities: () => Lowering(code));

        var run = driver.ExecuteEntries(driver.ListEntries());

        Assert.Empty(run.Results);
        Assert.Equal(
            ["Error TRULIC3001"],
            run.Diagnostics.Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
                .Select(d => $"{d.Severity} {d.Code}"));
    }
}
