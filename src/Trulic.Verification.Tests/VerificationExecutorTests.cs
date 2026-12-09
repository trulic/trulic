using System;
using System.Threading;
using Trulic.Runtime.Internal.Verification;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Smoke tests for <see cref="VerificationExecutor"/>. Detailed coverage
/// lives in <see cref="CapturingRunContextTests"/> (state mapping, trace
/// hashing, capability defaults) and <see cref="ManifestLoaderTests"/>
/// (assembly loading + end-to-end discover→execute).
/// </summary>
public class VerificationExecutorTests
{
    [Fact]
    public void Run_Returns_Empty_For_Empty_Input()
    {
        var results = VerificationExecutor.Run(System.Array.Empty<Trulic.Runtime.Internal.Verification.VerifyEntry>());

        Assert.Empty(results);
    }

    [Fact]
    public void Run_Preserves_Entry_Order_In_Results()
    {
        var entries = new[]
        {
            new Trulic.Runtime.Internal.Verification.VerifyEntry(
                "First", "f.trulic", 1, 1, "blk", 0UL, ctx => ctx.Pass()),
            new Trulic.Runtime.Internal.Verification.VerifyEntry(
                "Second", "f.trulic", 2, 1, "blk", 0UL, ctx => ctx.Pass()),
            new Trulic.Runtime.Internal.Verification.VerifyEntry(
                "Third", "f.trulic", 3, 1, "blk", 0UL, ctx => ctx.Pass()),
        };

        var results = VerificationExecutor.Run(entries);

        Assert.Equal(3, results.Count);
        Assert.Equal("First", results[0].EntryName);
        Assert.Equal("Second", results[1].EntryName);
        Assert.Equal("Third", results[2].EntryName);
    }

    // #482: in-flight cancellation must propagate, never be recorded as a
    // real Unverified row carrying the OperationCanceledException.

    [Fact]
    public void Run_Propagates_OurCancellation_WithoutRecordingUnverifiedRow()
    {
        using var cts = new CancellationTokenSource();
        var entry = new VerifyEntry("E", "f.trulic", 1, 1, "blk", 0UL, ctx =>
        {
            cts.Cancel();
            ctx.CancellationToken.ThrowIfCancellationRequested();
        });

        // The cancelled entry unwinds the whole Run — no Unverified result is
        // returned for it, because a cancelled discharge is aborted work, not
        // an outcome.
        Assert.Throws<OperationCanceledException>(
            () => VerificationExecutor.Run(new[] { entry }, cts.Token));
    }

    [Fact]
    public void Run_Cancellation_StopsBeforeLaterEntries()
    {
        using var cts = new CancellationTokenSource();
        var secondRan = false;
        var entries = new[]
        {
            new VerifyEntry("First", "f.trulic", 1, 1, "blk", 0UL, ctx =>
            {
                cts.Cancel();
                ctx.CancellationToken.ThrowIfCancellationRequested();
            }),
            new VerifyEntry("Second", "f.trulic", 2, 1, "blk", 0UL, _ => secondRan = true),
        };

        Assert.Throws<OperationCanceledException>(
            () => VerificationExecutor.Run(entries, cts.Token));
        Assert.False(secondRan);
    }

    [Fact]
    public void RunSingle_Propagates_OurCancellation()
    {
        using var cts = new CancellationTokenSource();
        var entry = new VerifyEntry("E", "f.trulic", 1, 1, "blk", 0UL, ctx =>
        {
            cts.Cancel();
            ctx.CancellationToken.ThrowIfCancellationRequested();
        });

        Assert.Throws<OperationCanceledException>(
            () => VerificationExecutor.RunSingle(entry, cts.Token));
    }

    [Fact]
    public void Run_ForeignOperationCanceled_StillRecordedAsUnverified()
    {
        // An OperationCanceledException raised by user code with a token that is
        // NOT ours is a genuine failure of the Run delegate, not our
        // cancellation — it must still be captured as an Unverified row so the
        // defect is visible, never silently swallowed as cancellation.
        var entry = new VerifyEntry("E", "f.trulic", 1, 1, "blk", 0UL,
            _ => throw new OperationCanceledException("unrelated"));

        var results = VerificationExecutor.Run(new[] { entry }); // token never cancelled

        var row = Assert.Single(results);
        Assert.Equal(VerificationState.Unverified, row.State);
        Assert.Contains("unrelated", row.Message);
    }
}
