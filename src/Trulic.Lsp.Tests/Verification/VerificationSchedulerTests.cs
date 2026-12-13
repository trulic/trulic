using System.Collections.Concurrent;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Lsp.Verification;
using Trulic.Testing;
using Trulic.Verification;
using Xunit;

namespace Trulic.Lsp.Tests.Verification;

/// <summary>
/// Tests for the LSP-side verification scheduler (ADR-0004 §Driver dumb,
/// scheduler smart). Covers tier batching, decoration publish order
/// (Running → Verified / Failed), the cancel-by-Logic-Hash-diff policy,
/// and the default worker-pool sizing.
/// </summary>
public class VerificationSchedulerTests
{
    [Fact]
    public void DefaultWorkerCount_ReservesOneProcessor_AndCapsAtEight()
    {
        var count = VerificationScheduler.DefaultWorkerCount;
        Assert.Equal(Math.Min(8, Math.Max(1, Environment.ProcessorCount - 1)), count);
    }

    [Fact]
    public async Task ExecuteAllAsync_PublishesRunningThenResolved_ForEveryEntry()
    {
        var module = Parse("""
            module Sched.Basic

            pure F(n: Integer): Integer
              verify "F basic" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """);
        var decorations = new ConcurrentQueue<LiveDecoration>();
        var results = new ConcurrentQueue<VerificationResult>();

        var driver = IncrementalDriver.Create(new[] { ("sched.trulic", module) }, configuredSeverities: null);
        using var scheduler = VerificationScheduler.Create(
            driver,
            publishDecoration: d => decorations.Enqueue(d),
            publishResult: r => results.Enqueue(r));

        await scheduler.ExecuteAllAsync();

        var verifyName = driver.ListEntries().Single(e => e.Kind == EntryKind.Verify).Name;
        var verifyDecorations = decorations.Where(d => d.EntryName == verifyName).ToList();
        Assert.Equal(2, verifyDecorations.Count);
        Assert.Equal(LiveDecorationState.Running, verifyDecorations[0].State);
        Assert.Equal(LiveDecorationState.Verified, verifyDecorations[1].State);

        var verifyResult = Assert.Single(results, r => r.EntryName == verifyName);
        Assert.Equal(VerificationState.Verified, verifyResult.State);
    }

    [Fact]
    public async Task ApplyEditAsync_OnUnchangedSemantics_PublishesNoNewVerifyDecorations()
    {
        var first = Parse("""
            module Sched.Unchanged

            pure F(n: Integer): Integer
              verify "F basic" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """);

        var driver = IncrementalDriver.Create(new[] { ("u.trulic", first) }, configuredSeverities: null);
        var decorations = new ConcurrentQueue<LiveDecoration>();
        using var scheduler = VerificationScheduler.Create(
            driver,
            publishDecoration: d => decorations.Enqueue(d));

        await scheduler.ExecuteAllAsync();
        decorations.Clear();

        // Comment-only re-parse: Logic Hash stable, no entries dirty.
        var sameSemantics = Parse("""
            module Sched.Unchanged

            // a new comment
            pure F(n: Integer): Integer
              verify "F basic" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """);
        await scheduler.ApplyEditAsync("u.trulic", sameSemantics);

        Assert.Empty(decorations);
    }

    [Fact]
    public async Task ApplyEditAsync_OnBodyChange_RepublishesAffectedVerify()
    {
        var passing = Parse("""
            module Sched.Body

            pure F(n: Integer): Integer
              verify "F basic" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """);

        var driver = IncrementalDriver.Create(new[] { ("b.trulic", passing) }, configuredSeverities: null);
        var decorations = new ConcurrentQueue<LiveDecoration>();
        var results = new ConcurrentQueue<VerificationResult>();
        using var scheduler = VerificationScheduler.Create(
            driver,
            publishDecoration: d => decorations.Enqueue(d),
            publishResult: r => results.Enqueue(r));

        await scheduler.ExecuteAllAsync();
        decorations.Clear();
        results.Clear();

        var failing = Parse("""
            module Sched.Body

            pure F(n: Integer): Integer
              verify "F basic" {
                (2) == 4
              }
            {
              return n + 100;
            }
            """);
        await scheduler.ApplyEditAsync("b.trulic", failing);

        var verifyName = driver.ListEntries().Single(e => e.Kind == EntryKind.Verify).Name;
        var verifyDecorations = decorations.Where(d => d.EntryName == verifyName).ToList();
        Assert.Contains(verifyDecorations, d => d.State == LiveDecorationState.Running);
        Assert.Contains(verifyDecorations, d => d.State == LiveDecorationState.Failed);

        var verifyResult = Assert.Single(results, r => r.EntryName == verifyName);
        Assert.Equal(VerificationState.Failed, verifyResult.State);
    }

    [Fact]
    public async Task ApplyEditAsync_ProofClaimOnlyEdit_RedispatchesTheProof_NotTheVerify()
    {
        // Editing only a proof's claim leaves the function's Logic Hash
        // unchanged (spec blocks are excluded from it by design), so the
        // target-level diff sees nothing. The per-entry diff must catch it:
        // the edited proof re-discharges; the untouched verify does not
        // re-run. Without this, the user keeps seeing the previous claim's
        // outcome on a claim they just rewrote.
        var v1 = Parse("""
            module Sched.ClaimEdit

            pure Double(n: Integer): Integer
              verify "basic" {
                (2) == 4
              }
              verify "doubles" forall (n) {
                (n) == n + n
              }
            {
              return n * 2;
            }
            """);
        var v2 = Parse("""
            module Sched.ClaimEdit

            pure Double(n: Integer): Integer
              verify "basic" {
                (2) == 4
              }
              verify "doubles" forall (n) where n >= 0 {
                (n) >= n
              }
            {
              return n * 2;
            }
            """);

        var results = new ConcurrentQueue<VerificationResult>();
        var driver = IncrementalDriver.Create(new[] { ("claim.trulic", v1) }, configuredSeverities: null);
        using var scheduler = VerificationScheduler.Create(
            driver,
            publishResult: r => results.Enqueue(r));

        var verifyName = driver.ListEntries().Single(e => e.Kind == EntryKind.Verify).Name;
        var proofName = driver.ListEntries().Single(e => e.Kind == EntryKind.Forall).Name;

        // Settle the workspace: full run, wait for the async proof discharge.
        await scheduler.ExecuteAllAsync();
        await WaitUntilAsync(() => results.Any(r => r.EntryName == proofName));
        var verifyRunsBefore = results.Count(r => r.EntryName == verifyName);
        var proofRunsBefore = results.Count(r => r.EntryName == proofName);

        // Edit ONLY the proof claim.
        await scheduler.ApplyEditAsync("claim.trulic", v2);

        // The edited proof re-discharges (a second proof result lands)…
        await WaitUntilAsync(() => results.Count(r => r.EntryName == proofName) > proofRunsBefore);

        // …and the untouched verify did not re-run.
        Assert.Equal(verifyRunsBefore, results.Count(r => r.EntryName == verifyName));
    }

    [Fact]
    public async Task ApplyEditAsync_DuplicateVerifyBlockNames_DoesNotCrashTheEditLane()
    {
        // Two same-named verify blocks on one function produce duplicate
        // entry names (VerifyEntryNaming has no cross-block disambiguator).
        // That's a routine editing intermediate state — copy-paste a block to
        // write a new one — and the LSP path runs on un-analyzed parses, so
        // the scheduler must tolerate it. The crash site is the second edit:
        // the per-entry dirty diff indexes the previous (duplicate-keyed)
        // entry list.
        var withDuplicates = Parse("""
            module Sched.Dup

            pure F(n: Integer): Integer
              verify "basic" {
                (2) == 4
              }
              verify "basic" {
                (3) == 6
              }
            {
              return n * 2;
            }
            """);

        var driver = IncrementalDriver.Create(new[] { ("dup.trulic", withDuplicates) }, configuredSeverities: null);
        using var scheduler = VerificationScheduler.Create(driver);

        // First edit stores the duplicate-keyed snapshot; the second diffs
        // against it.
        await scheduler.ApplyEditAsync("dup.trulic", withDuplicates);
        var results = await scheduler.ApplyEditAsync("dup.trulic", withDuplicates);

        // Reaching here without ArgumentException is the contract; the
        // duplicate-named rows both exist in the driver's entry list.
        Assert.NotNull(results);
        Assert.Equal(2, driver.ListEntries().Count(e => e.Name == "F_basic"));
    }

    [Fact]
    public async Task ApplyEditAsync_VerifyRowOnlyEdit_ReexecutesThatRow_WithTheNewExpectation()
    {
        // Editing a verify row's expected value (body unchanged) must
        // re-execute that row against the new expectation — here turning a
        // passing row into a failing one. Before the per-entry diff, this
        // edit dispatched nothing and the stale Verified state survived.
        var passing = Parse("""
            module Sched.RowEdit

            pure Double(n: Integer): Integer
              verify "basic" {
                (2) == 4
              }
            {
              return n * 2;
            }
            """);
        var failingExpectation = Parse("""
            module Sched.RowEdit

            pure Double(n: Integer): Integer
              verify "basic" {
                (2) == 5
              }
            {
              return n * 2;
            }
            """);

        var results = new ConcurrentQueue<VerificationResult>();
        var driver = IncrementalDriver.Create(new[] { ("row.trulic", passing) }, configuredSeverities: null);
        using var scheduler = VerificationScheduler.Create(
            driver,
            publishResult: r => results.Enqueue(r));

        var verifyName = driver.ListEntries().Single(e => e.Kind == EntryKind.Verify).Name;

        await scheduler.ExecuteAllAsync();
        var first = Assert.Single(results, r => r.EntryName == verifyName);
        Assert.Equal(VerificationState.Verified, first.State);

        // Edit ONLY the row's expectation; the Instant tier resolves synchronously.
        var returned = await scheduler.ApplyEditAsync("row.trulic", failingExpectation);

        var rerun = Assert.Single(returned, r => r.EntryName == verifyName);
        Assert.Equal(VerificationState.Failed, rerun.State);
    }

    [Fact]
    public async Task ExecuteAllAsync_ReturnsInstantTierOnly_FastTierPublishesAsynchronously()
    {
        // The verify row is Instant-tier; the conjecture is Fast-tier. The
        // synchronous return must carry the Instant result only — the
        // Fast-tier discharge continues on the worker pool and surfaces
        // through publishResult (ADR-0004 "returns after Instant tier").
        var module = Parse("""
            module Sched.Tiers

            pure F(n: Integer): Integer
              verify "F basic" {
                (2) == 4
              }
              verify "F doubles" forall (n) where n >= 0 {
                (n) == n * 2
              }
            {
              return n * 2;
            }
            """);

        var results = new ConcurrentQueue<VerificationResult>();
        var driver = IncrementalDriver.Create(new[] { ("tiers.trulic", module) }, configuredSeverities: null);
        using var scheduler = VerificationScheduler.Create(
            driver,
            publishResult: r => results.Enqueue(r));

        var verifyName = driver.ListEntries().Single(e => e.Kind == EntryKind.Verify).Name;
        var conjectureName = driver.ListEntries().Single(e => e.Kind == EntryKind.Forall).Name;

        var returned = await scheduler.ExecuteAllAsync();

        // Instant verify resolved synchronously; Fast conjecture did not.
        Assert.Contains(returned, r => r.EntryName == verifyName);
        Assert.DoesNotContain(returned, r => r.EntryName == conjectureName);

        // The conjecture still lands — asynchronously — through publishResult.
        await WaitUntilAsync(() => results.Any(r => r.EntryName == conjectureName));
        Assert.Contains(results, r => r.EntryName == conjectureName);
    }

    [Fact]
    public async Task ApplyEditAsync_EditingOneFunction_SalvagesInFlightWorkForAnother()
    {
        // Two functions, each with a Fast-tier conjecture, in one file. A full
        // run dispatches both as background cycles. Editing only F's body must
        // cancel the file's in-flight work (to free the lock for the edit) yet
        // salvage and still resolve G's conjecture — it wasn't affected.
        var v1 = Parse("""
            module Sched.Salvage

            pure F(n: Integer): Integer
              verify "F id" forall (n) where n >= 0 {
                (n) == n
              }
            {
              return n;
            }

            pure G(n: Integer): Integer
              verify "G id" forall (n) where n >= 0 {
                (n) == n
              }
            {
              return n;
            }
            """);

        var driver = IncrementalDriver.Create(new[] { ("salv.trulic", v1) }, configuredSeverities: null);
        var results = new ConcurrentQueue<VerificationResult>();
        using var scheduler = VerificationScheduler.Create(
            driver,
            publishResult: r => results.Enqueue(r));

        await scheduler.ExecuteAllAsync();
        var gConjecture = driver.ListEntries().Single(e => e.TargetFunction.EndsWith(".G", StringComparison.Ordinal)
            && e.Kind == EntryKind.Forall).Name;
        // Do NOT wait for the background cycle to finish: editing while it is
        // still registered is what exercises the pre-lock cancel + salvage. The
        // cycle is registered synchronously by ExecuteAllAsync, so the edit
        // deterministically finds and preempts it.

        // Edit only F's body — G is unaffected, so it must be salvaged from the
        // preempted cycle and re-dispatched rather than dropped.
        var v2 = Parse("""
            module Sched.Salvage

            pure F(n: Integer): Integer
              verify "F id" forall (n) where n >= 0 {
                (n) == n
              }
            {
              return n + 0;
            }

            pure G(n: Integer): Integer
              verify "G id" forall (n) where n >= 0 {
                (n) == n
              }
            {
              return n;
            }
            """);
        await scheduler.ApplyEditAsync("salv.trulic", v2);

        // G's conjecture is re-dispatched (salvaged) and resolves again even
        // though only F changed.
        await WaitUntilAsync(() => results.Any(r => r.EntryName == gConjecture));
        Assert.Contains(results, r => r.EntryName == gConjecture);
    }

    [Fact]
    public async Task Dispose_WithBackgroundCycleInFlight_DrainsWithoutThrowing()
    {
        // A conjecture is Fast-tier, so ExecuteAllAsync registers a background
        // cycle (synchronously) and returns. Disposing while it is in flight
        // must cancel and drain the worker task before tearing down the lock /
        // pool / driver — not throw ObjectDisposedException from a racing task.
        var module = Parse("""
            module Sched.Dispose

            pure F(n: Integer): Integer
              verify "F id" forall (n) where n >= 0 {
                (n) == n
              }
            {
              return n;
            }
            """);
        var driver = IncrementalDriver.Create(new[] { ("disp.trulic", module) }, configuredSeverities: null);
        var scheduler = VerificationScheduler.Create(driver);

        await scheduler.ExecuteAllAsync();

        // Should complete (bounded drain) without throwing.
        scheduler.Dispose();
    }

    [Fact]
    public async Task RemoveModuleAsync_WithBackgroundCycleInFlight_DropsTheFilesEntries()
    {
        // A conjecture is Fast-tier, so ExecuteAllAsync leaves a background
        // cycle in flight. RemoveModuleAsync must cancel that cycle before
        // awaiting the driver lock (so it can't republish for the removed file)
        // and the file's entries must be gone afterwards.
        var module = Parse("""
            module Sched.Remove

            pure F(n: Integer): Integer
              verify "F id" forall (n) where n >= 0 {
                (n) == n
              }
            {
              return n;
            }
            """);
        var driver = IncrementalDriver.Create(new[] { ("rem.trulic", module) }, configuredSeverities: null);
        using var scheduler = VerificationScheduler.Create(driver);

        await scheduler.ExecuteAllAsync();
        await scheduler.RemoveModuleAsync("rem.trulic");

        Assert.Empty(driver.ListEntries());
        Assert.Empty(scheduler.CurrentEntries);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = System.DateTime.UtcNow + HangGuard.Bound;
        while (!condition() && System.DateTime.UtcNow < deadline)
            await Task.Delay(25);
        Assert.True(condition(), "condition not met before timeout");
    }

    [Fact]
    public void Create_RejectsNonPositiveWorkerCount()
    {
        var driver = IncrementalDriver.Create(Array.Empty<(string, SourceModule)>(), configuredSeverities: null);
        Assert.Throws<ArgumentOutOfRangeException>(
            () => VerificationScheduler.Create(driver, maxParallelSmt: 0));
    }

    [Fact]
    public async Task ApplyEditAsync_OnUnknownFile_AddsModule()
    {
        var driver = IncrementalDriver.Create(Array.Empty<(string, SourceModule)>(), configuredSeverities: null);
        using var scheduler = VerificationScheduler.Create(driver);

        var module = Parse("""
            module Sched.New

            pure G(n: Integer): Integer
              verify "G basic" {
                (1) == 1
              }
            {
              return n;
            }
            """);
        await scheduler.ApplyEditAsync("new.trulic", module);

        // The row, and G's dead-outcome entry (#1276).
        Assert.Equal(
            ["G_G_basic:Verify", "dead_outcomes_G:DeadOutcomes"],
            driver.ListEntries().Select(e => $"{e.Name}:{e.Kind}"));
    }

    [Fact]
    public async Task RunDiagnostics_HaveShardWideOwnership_AcrossBothLanesAndExecuteAll()
    {
        var lib = Parse("""
            module Sched.Lib

            pure Helper(n: Integer): Integer
            {
              return n + 1;
            }
            """);
        var app = Parse("""
            module Sched.App
            import Sched.Lib

            pure Run(n: Integer): Integer
              verify "row" { (1) == 2 }
              verify "proof" forall (n) where n >= 0 && n <= 10 { (n) == n + 1 }
            {
              return Helper(n);
            }
            """);
        var published = new ConcurrentQueue<IReadOnlyList<string>>();
        var driver = IncrementalDriver.Create(
            [("lib.trulic", lib), ("app.trulic", app)], configuredSeverities: null);
        using var scheduler = VerificationScheduler.Create(
            driver,
            publishRunDiagnostics: (files, _) => published.Enqueue(files.OrderBy(f => f, StringComparer.Ordinal).ToList()),
            shardFiles: ["lib.trulic", "app.trulic"]);

        await scheduler.ExecuteAllAsync();
        await scheduler.WorkIdle.WaitAsync(HangGuard.Bound);

        // Both instant and async lanes in ExecuteAllAsync publish for the whole shard.
        var allRuns = published.ToArray();
        Assert.True(allRuns.Length >= 2);
        Assert.All(allRuns, files => Assert.Equal(["app.trulic", "lib.trulic"], files));

        published.Clear();
        var editedLib = Parse("""
            module Sched.Lib

            pure Helper(n: Integer): Integer
            {
              return n + 2;
            }
            """);
        await scheduler.ApplyEditAsync("lib.trulic", editedLib);
        await scheduler.WorkIdle.WaitAsync(HangGuard.Bound);

        // Editing one shard file publishes shard-wide diagnostics from both lanes.
        var editRuns = published.ToArray();
        Assert.True(editRuns.Length >= 2);
        Assert.All(editRuns, files => Assert.Equal(["app.trulic", "lib.trulic"], files));
    }

    private static SourceModule Parse(string source)
    {
        var (module, diagnostics, _) = SourceModule.TryParse(source);
        Assert.NotNull(module);
        Assert.DoesNotContain(diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        return module;
    }
}
