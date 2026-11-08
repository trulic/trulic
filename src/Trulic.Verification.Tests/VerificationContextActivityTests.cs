using System.Threading;
using System.Threading.Tasks;
using Trulic.Runtime.Verification;
using Trulic.Testing;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// The process-wide flag the emitted frame reads before it builds a call's
/// record (#1281, reviews N2 and N8): <see cref="VerificationContext.IsActive"/>
/// is true while code of some flow that has a context runs, and false once no
/// thread runs with one. The flag is process-wide, so these tests run alone,
/// after the parallel ones.
/// </summary>
[Collection(VerificationContextActivityGroup.Name)]
public class VerificationContextActivityTests
{
    /// <summary>No thread runs with a context. The flag counts the threads
    /// that run with one, and a thread that ran a flow's continuation
    /// un-counts itself when it leaves that flow, on its own schedule, so the
    /// flag settles to false rather than turning false at once.</summary>
    private static void AssertSettlesInactive() =>
        Assert.True(
            SpinWait.SpinUntil(() => !VerificationContext.IsActive, HangGuard.Bound),
            "VerificationContext.IsActive should settle to false once no flow has a context.");

    [Fact]
    public async Task IsActive_HoldsWhileAnyFlowHasAContext()
    {
        var parent = new Internal.CapturingRunContext(
            System.DateTimeOffset.UnixEpoch, System.Guid.Empty, seed: 0, CancellationToken.None);
        var other = new Internal.CapturingRunContext(
            System.DateTimeOffset.UnixEpoch, System.Guid.Empty, seed: 0, CancellationToken.None);
        AssertSettlesInactive();

        VerificationContext.SetCurrent(parent);
        try
        {
            Assert.True(VerificationContext.IsActive);

            // A flow of its own (no inherited context) sets and clears one;
            // the parent's still counts.
            Task child;
            using (ExecutionContext.SuppressFlow())
            {
                child = Task.Run(() =>
                {
                    Assert.Null(VerificationContext.Current);
                    VerificationContext.SetCurrent(other);
                    VerificationContext.SetCurrent(null);
                });
            }
            await child;
            Assert.True(VerificationContext.IsActive);
            Assert.Same(parent, VerificationContext.Current);

            // Replacing a context with another counts the flow once.
            VerificationContext.SetCurrent(other);
            Assert.True(VerificationContext.IsActive);
        }
        finally
        {
            VerificationContext.SetCurrent(null);
        }

        AssertSettlesInactive();
        // With no flow verifying, a call records nothing.
        Assert.Equal(-1L, VerificationContext.EnterCall("M.F", 0, [1L]));
    }

    [Fact]
    public async Task IsActive_Holds_WhenAFlowReplacesTheContextItInheritedAndClearsIt()
    {
        // Review N8 (Copilot r4438406458): a flow that inherits the parent's
        // context, sets its own over it and clears it to none must not stop
        // the parent's recording, nor leave the flag on for no flow.
        var parent = new Internal.CapturingRunContext(
            System.DateTimeOffset.UnixEpoch, System.Guid.Empty, seed: 0, CancellationToken.None);
        var nested = new Internal.CapturingRunContext(
            System.DateTimeOffset.UnixEpoch, System.Guid.Empty, seed: 0, CancellationToken.None);
        AssertSettlesInactive();

        VerificationContext.SetCurrent(parent);
        try
        {
            await Task.Run(() =>
            {
                Assert.Same(parent, VerificationContext.Current);
                VerificationContext.SetCurrent(nested);
                VerificationContext.RecordBranch(1, 0);
                VerificationContext.SetCurrent(null);
            });
            Assert.True(VerificationContext.IsActive);
            await Task.Run(() =>
            {
                VerificationContext.SetCurrent(nested);
                VerificationContext.SetCurrent(null);
            });

            Assert.True(VerificationContext.IsActive);
            Assert.Same(parent, VerificationContext.Current);
            VerificationContext.RecordBranch(2, 0);
        }
        finally
        {
            VerificationContext.SetCurrent(null);
        }

        AssertSettlesInactive();
        var entry = new VerifyEntry("Inherited", "test.trulic", 1, 1, "block", 0UL, _ => { });
        Assert.Equal([new BranchStep(2, 0)], parent.ToResult(entry, exceptionMessage: null).BranchPath!);
        Assert.Equal([new BranchStep(1, 0)], nested.ToResult(entry, exceptionMessage: null).BranchPath!);
    }
}

/// <summary>Runs the <see cref="VerificationContext.IsActive"/> tests alone.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class VerificationContextActivityGroup
{
    public const string Name = "VerificationContext activity";
}
