using System.Collections.Concurrent;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Lsp.Verification;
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
    public void DefaultWorkerCount_IsAtLeastOne_AndAtMostEight()
    {
        var count = VerificationScheduler.DefaultWorkerCount;
        Assert.InRange(count, 1, 8);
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

        var driver = IncrementalDriver.Create(new[] { ("sched.trulic", module) });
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

        var driver = IncrementalDriver.Create(new[] { ("u.trulic", first) });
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

        var driver = IncrementalDriver.Create(new[] { ("b.trulic", passing) });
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
              conjecture "F doubles" forall (n) where n >= 0 {
                (n) == n * 2
              }
            {
              return n * 2;
            }
            """);

        var results = new ConcurrentQueue<VerificationResult>();
        var driver = IncrementalDriver.Create(new[] { ("tiers.trulic", module) });
        using var scheduler = VerificationScheduler.Create(
            driver,
            publishResult: r => results.Enqueue(r));

        var verifyName = driver.ListEntries().Single(e => e.Kind == EntryKind.Verify).Name;
        var conjectureName = driver.ListEntries().Single(e => e.Kind == EntryKind.Conjecture).Name;

        var returned = await scheduler.ExecuteAllAsync();

        // Instant verify resolved synchronously; Fast conjecture did not.
        Assert.Contains(returned, r => r.EntryName == verifyName);
        Assert.DoesNotContain(returned, r => r.EntryName == conjectureName);

        // The conjecture still lands — asynchronously — through publishResult.
        await WaitUntilAsync(() => results.Any(r => r.EntryName == conjectureName));
        Assert.Contains(results, r => r.EntryName == conjectureName);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(25);
        Assert.True(condition(), "condition not met before timeout");
    }

    [Fact]
    public void Create_RejectsNonPositiveWorkerCount()
    {
        var driver = IncrementalDriver.Create(Array.Empty<(string, ModuleDecl)>());
        Assert.Throws<ArgumentOutOfRangeException>(
            () => VerificationScheduler.Create(driver, maxParallelSmt: 0));
    }

    [Fact]
    public async Task ApplyEditAsync_OnUnknownFile_AddsModule()
    {
        var driver = IncrementalDriver.Create(Array.Empty<(string, ModuleDecl)>());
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

        Assert.Single(driver.ListEntries());
    }

    private static ModuleDecl Parse(string source)
    {
        var (module, diagnostics) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        Assert.DoesNotContain(diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        return module;
    }
}
