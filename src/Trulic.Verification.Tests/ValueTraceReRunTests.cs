using System.Collections.Generic;
using System.Threading;
using Trulic.Runtime.Verification;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// #344 — the executor re-runs a failed entry with binding capture enabled and
/// attaches the value-level execution trace, while the first (hot-path) run
/// stays capture-free. Passing entries are not re-run.
/// </summary>
public class ValueTraceReRunTests
{
    [Fact]
    public void FailedEntry_IsReRun_WithCapture_AndTraceAttached()
    {
        var entry = Entry("Pay_WrongAmount", ctx =>
        {
            // Emitted instrumentation records only when capturing; on the
            // first (non-capture) run these are no-ops.
            VerificationContext.RecordBinding(0, "amount", 90);
            VerificationContext.RecordBinding(1, "total", 100);
            ctx.RecordBranch(0, 0);
            ctx.Fail("90", "100", "Wrong amount");
        });

        var results = VerificationExecutor.Run(new[] { entry });
        var result = Assert.Single(results);

        Assert.Equal(VerificationState.Failed, result.State);
        Assert.NotNull(result.Trace);
        Assert.Collection(result.Trace!.Bindings,
            b => Assert.Equal(("amount", "90"), (b.Name, b.RenderedValue)),
            b => Assert.Equal(("total", "100"), (b.Name, b.RenderedValue)));
        Assert.Single(result.Trace.Branches);
        // The authoritative outcome is preserved from the first run.
        Assert.Equal("90", result.Actual);
        Assert.Equal("100", result.Expected);
    }

    [Fact]
    public void PassingEntry_IsNotReRun_AndHasNoTrace()
    {
        var runs = 0;
        var entry = Entry("Ok", ctx =>
        {
            runs++;
            VerificationContext.RecordBinding(0, "x", 1);
            ctx.Pass();
        });

        var result = Assert.Single(VerificationExecutor.Run(new[] { entry }));

        Assert.Equal(VerificationState.Verified, result.State);
        Assert.Null(result.Trace);
        Assert.Equal(1, runs); // no capture re-run for a passing entry
    }

    [Fact]
    public void FailedEntry_IsExecutedTwice_OnceHotOnceCapturing()
    {
        var runs = 0;
        var entry = Entry("Twice", ctx =>
        {
            runs++;
            ctx.Fail("a", "b");
        });

        VerificationExecutor.Run(new[] { entry });

        Assert.Equal(2, runs); // hot run + on-failure capture re-run
    }

    [Fact]
    public void Cancellation_Between_Runs_Skips_The_Capture_ReRun()
    {
        using var cts = new CancellationTokenSource();
        var runs = 0;
        var entry = Entry("CancelMid", ctx =>
        {
            runs++;
            cts.Cancel(); // cancellation arrives during the first (hot-path) run
            ctx.Fail("a", "b");
        });

        var result = Assert.Single(VerificationExecutor.Run(new[] { entry }, cts.Token));

        // The authoritative result is preserved, but the optional capture
        // re-run is skipped once cancellation is observed.
        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Equal(1, runs);
        Assert.Null(result.Trace);
    }

    /// <summary>
    /// Builds an entry whose Run delegate sets the ambient verification context
    /// (as emitted manifest delegates do) so the static RecordBinding helpers
    /// reach the capturing context.
    /// </summary>
    private static VerifyEntry Entry(string name, Action<IVerificationRunContext> body) =>
        new VerifyEntry(
            Name: name,
            SourceFile: "test.trulic",
            Line: 1,
            Column: 1,
            Block: name,
            LogicHash: 0UL,
            Run: ctx =>
            {
                VerificationContext.SetCurrent(ctx);
                try { body(ctx); }
                finally { VerificationContext.SetCurrent(null); }
            },
            TargetFunction: "Test.Fn");
}
