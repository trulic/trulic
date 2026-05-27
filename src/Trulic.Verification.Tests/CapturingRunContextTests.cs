using System.Threading;
using Trulic.Runtime.Verification;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Tests the runtime's implementation of <see cref="IVerificationRunContext"/>
/// that captures Pass/Fail/Unverified/Refused calls into a
/// <see cref="VerificationResult"/>. The capturing context is the runtime's
/// private implementation; we exercise it through the
/// <see cref="VerificationExecutor"/>'s helper for direct invocation.
/// </summary>
public class CapturingRunContextTests
{
    [Fact]
    public void Pass_Sets_State_To_Verified()
    {
        var result = VerificationExecutor.RunSingle(
            entry: CreateEntry("Pass_Test", ctx => ctx.Pass()));

        Assert.Equal(VerificationState.Verified, result.State);
        Assert.Null(result.Actual);
        Assert.Null(result.Expected);
    }

    [Fact]
    public void Fail_Sets_State_To_Failed_With_Actual_And_Expected()
    {
        var result = VerificationExecutor.RunSingle(
            entry: CreateEntry("Fail_Test", ctx => ctx.Fail("3", "4", "block-title")));

        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Equal("3", result.Actual);
        Assert.Equal("4", result.Expected);
        Assert.Equal("block-title", result.Message);
    }

    [Fact]
    public void Unverified_Sets_State_To_Unverified_With_Reason()
    {
        var result = VerificationExecutor.RunSingle(
            entry: CreateEntry("Unverified_Test", ctx => ctx.Unverified("timeout exceeded")));

        Assert.Equal(VerificationState.Unverified, result.State);
        Assert.Equal("timeout exceeded", result.Message);
    }

    [Fact]
    public void Refused_Sets_State_To_Refused_With_Reason()
    {
        var result = VerificationExecutor.RunSingle(
            entry: CreateEntry("Refused_Test", ctx => ctx.Refused("decimal rounding refused")));

        Assert.Equal(VerificationState.Refused, result.State);
        Assert.Equal("decimal rounding refused", result.Message);
    }

    [Fact]
    public void Run_That_Never_Reports_An_Outcome_Yields_Unverified()
    {
        var result = VerificationExecutor.RunSingle(
            entry: CreateEntry("Silent_Test", ctx => { /* no call */ }));

        Assert.Equal(VerificationState.Unverified, result.State);
    }

    [Fact]
    public void Run_That_Throws_Yields_Unverified_With_Exception_Message()
    {
        var result = VerificationExecutor.RunSingle(
            entry: CreateEntry("Throws_Test", ctx => throw new InvalidOperationException("nope")));

        Assert.Equal(VerificationState.Unverified, result.State);
        Assert.Contains("nope", result.Message);
    }

    [Fact]
    public void RecordBranch_Calls_Are_Hashed_Into_Trace()
    {
        var result = VerificationExecutor.RunSingle(
            entry: CreateEntry("Trace_Test", ctx =>
            {
                ctx.RecordBranch(0, 1);
                ctx.RecordBranch(1, 0);
                ctx.Pass();
            }));

        Assert.NotNull(result.TraceHashes);
        Assert.Single(result.TraceHashes);
        Assert.NotEqual(0UL, result.TraceHashes![0]);
    }

    [Fact]
    public void Same_Branch_Sequence_Produces_Same_Trace_Hash()
    {
        var a = VerificationExecutor.RunSingle(CreateEntry("A", ctx =>
        {
            ctx.RecordBranch(0, 1);
            ctx.RecordBranch(1, 0);
            ctx.Pass();
        }));
        var b = VerificationExecutor.RunSingle(CreateEntry("B", ctx =>
        {
            ctx.RecordBranch(0, 1);
            ctx.RecordBranch(1, 0);
            ctx.Pass();
        }));

        Assert.Equal(a.TraceHashes![0], b.TraceHashes![0]);
    }

    [Fact]
    public void Different_Branch_Sequence_Produces_Different_Trace_Hash()
    {
        var a = VerificationExecutor.RunSingle(CreateEntry("A", ctx =>
        {
            ctx.RecordBranch(0, 1);
            ctx.Pass();
        }));
        var b = VerificationExecutor.RunSingle(CreateEntry("B", ctx =>
        {
            ctx.RecordBranch(0, 0);
            ctx.Pass();
        }));

        Assert.NotEqual(a.TraceHashes![0], b.TraceHashes![0]);
    }

    [Fact]
    public void Capability_Defaults_Are_Available_To_Run_Delegate()
    {
        DateTimeOffset observedNow = default;
        Guid observedCauseId = default;
        ulong observedSeed = 0;
        var result = VerificationExecutor.RunSingle(
            entry: CreateEntry("Cap_Test", ctx =>
            {
                observedNow = ctx.Now;
                observedCauseId = ctx.CauseId;
                observedSeed = ctx.Seed;
                ctx.Pass();
            }));

        Assert.Equal(VerificationState.Verified, result.State);
        Assert.Equal(CapabilityDefaults.Moment, observedNow);
        Assert.Equal(CapabilityDefaults.CauseId, observedCauseId);
        Assert.Equal(CapabilityDefaults.Seed, observedSeed);
    }

    [Fact]
    public void CancellationToken_Is_Forwarded_To_Run_Delegate()
    {
        using var cts = new CancellationTokenSource();
        CancellationToken observed = default;
        var result = VerificationExecutor.RunSingle(
            entry: CreateEntry("Ct_Test", ctx =>
            {
                observed = ctx.CancellationToken;
                ctx.Pass();
            }),
            cancellationToken: cts.Token);

        Assert.Equal(VerificationState.Verified, result.State);
        Assert.Equal(cts.Token, observed);
    }

    private static VerifyEntry CreateEntry(string name, Action<IVerificationRunContext> run) =>
        new VerifyEntry(
            Name: name,
            SourceFile: "test.trulic",
            Line: 1,
            Column: 1,
            Block: "test block",
            LogicHash: 0UL,
            Run: run);
}
