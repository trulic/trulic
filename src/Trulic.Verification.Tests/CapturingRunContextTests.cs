using System.Threading;
using Trulic.Runtime.Internal.Verification;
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

    [Fact]
    public void Default_Run_Does_Not_Capture_A_Value_Trace()
    {
        // Normal (non-capturing) run: emitted RecordBinding calls are no-ops
        // and no ExecutionTrace is attached.
        var result = VerificationExecutor.RunSingle(
            entry: CreateEntry("NoCapture", ctx =>
            {
                VerificationContext.RecordBinding(0, "x", 41);
                ctx.RecordBranch(0, 1);
                ctx.Fail("41", "42");
            }));

        Assert.Equal(VerificationState.Failed, result.State);
        Assert.Null(result.Trace);
    }

    [Fact]
    public void Capture_Mode_Retains_Branch_Path_And_Binding_Values()
    {
        var ctx = new Internal.CapturingRunContext(
            DateTimeOffset.UnixEpoch, Guid.Empty, seed: 0, CancellationToken.None,
            captureBindings: true);

        VerificationContext.SetCurrent(ctx);
        try
        {
            VerificationContext.RecordBinding(0, "amount", 100);
            ctx.RecordBranch(0, 0);
            VerificationContext.RecordBinding(1, "discount", 0);
            ctx.Fail("90", "100", "Wrong amount");
        }
        finally
        {
            VerificationContext.SetCurrent(null);
        }

        var result = ctx.ToResult(CreateEntry("Cap", _ => { }), exceptionMessage: null);

        Assert.NotNull(result.Trace);
        Assert.Collection(result.Trace!.Bindings,
            b => { Assert.Equal("amount", b.Name); Assert.Equal("100", b.RenderedValue); Assert.Empty(b.Tags); },
            b => { Assert.Equal("discount", b.Name); Assert.Equal("0", b.RenderedValue); Assert.Empty(b.Tags); });
        Assert.Single(result.Trace.Branches);
        Assert.Equal(new BranchStep(0, 0), result.Trace.Branches[0]);
        // The #42 trace hash is still produced alongside the captured path.
        Assert.NotNull(result.TraceHashes);
    }

    [Fact]
    public void TracePreservesDeclaredTags()
    {
        var ctx = new Internal.CapturingRunContext(
            DateTimeOffset.UnixEpoch, Guid.Empty, seed: 0, CancellationToken.None,
            captureBindings: true);

        VerificationContext.SetCurrent(ctx);
        try
        {
            VerificationContext.RecordBinding(0, "email", "ada@example.com", ["Contact", "Owner"]);
            ctx.Pass();
        }
        finally
        {
            VerificationContext.SetCurrent(null);
        }

        var result = ctx.ToResult(CreateEntry("Pii", _ => { }), exceptionMessage: null);

        var binding = Assert.Single(result.Trace!.Bindings);
        Assert.Equal("email", binding.Name);
        Assert.Equal(["Contact", "Owner"], binding.Tags);
        // Verify inputs are synthetic, so the value is shown in clear.
        Assert.Equal("ada@example.com", binding.RenderedValue);
    }

    [Fact]
    public void Captured_Values_Use_Invariant_Formatting_Regardless_Of_Locale()
    {
        var prev = System.Threading.Thread.CurrentThread.CurrentCulture;
        // de-DE renders a decimal with a comma; the trace must stay invariant.
        System.Threading.Thread.CurrentThread.CurrentCulture =
            new System.Globalization.CultureInfo("de-DE");
        try
        {
            var ctx = new Internal.CapturingRunContext(
                DateTimeOffset.UnixEpoch, Guid.Empty, seed: 0, CancellationToken.None,
                captureBindings: true);
            VerificationContext.SetCurrent(ctx);
            try
            {
                VerificationContext.RecordBinding(0, "price", 100.5m);
                ctx.Pass();
            }
            finally
            {
                VerificationContext.SetCurrent(null);
            }

            var result = ctx.ToResult(CreateEntry("Inv", _ => { }), exceptionMessage: null);
            Assert.Equal("100.5", Assert.Single(result.Trace!.Bindings).RenderedValue);
        }
        finally
        {
            System.Threading.Thread.CurrentThread.CurrentCulture = prev;
        }
    }

    [Fact]
    public void Each_Call_Records_Its_Own_Span_Of_The_Branch_Path()
    {
        // Review B1: a call's outcomes are the steps it recorded, callees'
        // included; a call no exit names runs to the path's end.
        var ctx = new Internal.CapturingRunContext(
            DateTimeOffset.UnixEpoch, Guid.Empty, seed: 0, CancellationToken.None);
        ctx.RecordBranch(9, 0);
        var first = ctx.EnterCall("M.F", 0, [1L], [], []);
        ctx.RecordBranch(0, 1);
        var callee = ctx.EnterCall("M.G", 0, [], [], []);
        ctx.RecordBranch(5, 0);
        ctx.ExitCall(callee, 0, 3, Trulic.Runtime.Internal.Verification.CallExit.Returned, 0L);
        ctx.ExitCall(first, 0, 4, Trulic.Runtime.Internal.Verification.CallExit.Returned, 1L);
        ctx.EnterCall("M.F", 0, [7L], [], []);
        ctx.RecordBranch(0, 0);
        ctx.Pass();

        var result = ctx.ToResult(CreateEntry("Spans", _ => { }), exceptionMessage: null);

        Assert.Equal(
            [("M.F", 1, 3), ("M.G", 2, 3), ("M.F", 3, 4)],
            result.Calls!.Select(c => (c.Function, c.PathFrom, c.PathTo)));
    }

    [Fact]
    public void A_Call_No_Exit_Names_Records_No_Exit_Not_A_Throw()
    {
        // Review N7: a call still open when the run ended has no exit and no
        // result; it is not a throw at its first stage whose message reads
        // "none", and it claims no clause or line it was not seen to reach.
        var ctx = new Internal.CapturingRunContext(
            DateTimeOffset.UnixEpoch, Guid.Empty, seed: 0, CancellationToken.None);
        ctx.EnterCall("M.F", 1, [1L], [], []);
        var thrown = ctx.EnterCall("M.G", 0, [], [], []);
        ctx.ExitCall(thrown, 0, 0, Trulic.Runtime.Internal.Verification.CallExit.Threw, new InvalidOperationException("none"));
        ctx.Pass();

        var result = ctx.ToResult(CreateEntry("Open", _ => { }), exceptionMessage: null);

        Assert.Equal(
            ["M.F checks=0 body=False line=0 exit=<no exit> result=<null>",
             "M.G checks=0 body=True line=0 exit=Threw result=none"],
            result.Calls!.Select(c =>
                $"{c.Function} checks={c.ChecksReached} body={c.BodyEntered} line={c.LastLine} " +
                $"exit={(c.Exit is { } exit ? exit.ToString() : "<no exit>")} result={c.Result ?? "<null>"}"));
    }

    [Fact]
    public void A_Call_Renders_Its_Values_Once_When_The_Result_Is_Built()
    {
        // Reviews N5 and B3: a call renders nothing while the run goes on; the
        // result renders each value once and keeps only the text, so a kept
        // result holds no value of the run.
        var ctx = new Internal.CapturingRunContext(
            DateTimeOffset.UnixEpoch, Guid.Empty, seed: 0, CancellationToken.None);
        var argument = new CountedRender("arg");
        var moment = new CountedRender("now");
        var value = new CountedRender("out");
        var call = ctx.EnterCall("M.F", 0, [argument], ["Moment"], [moment]);
        ctx.ExitCall(call, 0, 3, Trulic.Runtime.Internal.Verification.CallExit.Returned, value);
        ctx.Pass();
        Assert.Equal((0, 0, 0), (argument.Renders, moment.Renders, value.Renders));

        var record = Assert.Single(ctx.ToResult(CreateEntry("Once", _ => { }), exceptionMessage: null).Calls!);

        Assert.Equal((1, 1, 1), (argument.Renders, moment.Renders, value.Renders));
        Assert.Equal(["arg"], record.Arguments);
        Assert.Equal([new CallCapability("Moment", "now")], record.Capabilities);
        Assert.Equal("out", record.Result);
        Assert.Equal((1, 1, 1), (argument.Renders, moment.Renders, value.Renders));
    }

    [Fact]
    public void A_Run_That_Records_No_Calls_Renders_Nothing()
    {
        // Review N5: a run whose records have no reader (a mutation
        // variant's) keeps no call and renders no value.
        var ctx = new Internal.CapturingRunContext(
            DateTimeOffset.UnixEpoch, Guid.Empty, seed: 0, CancellationToken.None, recordCalls: false);
        var argument = new CountedRender("arg");
        var value = new CountedRender("out");
        var call = ctx.EnterCall("M.F", 0, [argument], [], []);
        ctx.ExitCall(call, 0, 3, Trulic.Runtime.Internal.Verification.CallExit.Returned, value);
        ctx.RecordBranch(0, 1);
        ctx.Pass();

        var result = ctx.ToResult(CreateEntry("Unread", _ => { }), exceptionMessage: null);

        Assert.Equal(-1, call);
        Assert.Null(result.Calls);
        Assert.Equal([new BranchStep(0, 1)], result.BranchPath!);
        Assert.Equal((0, 0), (argument.Renders, value.Renders));
    }

    [Fact]
    public void A_Value_That_Cannot_Be_Rendered_Leaves_The_Row_And_The_Next_Row_As_They_Ran()
    {
        // Copilot r4439655037: the record is rendered after the run, outside
        // the run's own failure handling, so a host value whose rendering
        // throws must not abort the executor: the row keeps its outcome, the
        // next row still runs, and the record names the failure's type.
        var unrenderable = VerificationExecutor.Run(
        [
            CreateEntry("Passes", ctx =>
            {
                var returned = ctx.EnterCall("M.F", 0, [new ThrowingRender()], ["Moment"], [new ThrowingRender()]);
                ctx.ExitCall(returned, 0, 3, Trulic.Runtime.Internal.Verification.CallExit.Returned, new ThrowingRender());
                var threw = ctx.EnterCall("M.G", 0, [], [], []);
                ctx.ExitCall(threw, 0, 4, Trulic.Runtime.Internal.Verification.CallExit.Threw, new ThrowingMessage());
                ctx.Pass();
            }),
            CreateEntry("Next", ctx => ctx.Pass()),
        ]);

        var failure = Internal.CapturingRunContext.Unrenderable(typeof(InvalidOperationException));
        Assert.Contains(nameof(InvalidOperationException), failure, StringComparison.Ordinal);
        Assert.Equal(
            [$"Passes Verified M.F({failure}) Moment={failure} Returned {failure}; M.G() Threw {failure}", "Next Verified "],
            unrenderable.Select(r => $"{r.EntryName} {r.State} " + string.Join("; ", (r.Calls ?? []).Select(c =>
                $"{c.Function}({string.Join(", ", c.Arguments)}){string.Concat(c.Capabilities.Select(k => $" {k.Name}={k.Value}"))} {c.Exit} {c.Result}"))));
    }

    [Fact]
    public void A_Failed_Row_Keeps_The_First_Runs_Calls_With_The_Re_Runs_Trace()
    {
        // Review N10: the executor re-runs a failed row to capture its trace
        // and takes only the trace from that run; the re-run records no calls,
        // so the argument renders once, for the first run's record.
        var argument = new CountedRender("arg");
        var failed = Assert.Single(VerificationExecutor.Run(
        [
            CreateEntry("Fails", ctx =>
            {
                var call = ctx.EnterCall("M.F", 0, [argument], [], []);
                ctx.RecordBranch(0, 1);
                ctx.RecordBinding(0, "n", "7", tags: []);
                ctx.ExitCall(call, 0, 3, Trulic.Runtime.Internal.Verification.CallExit.Returned, 7L);
                ctx.Fail("7", "8");
            }),
        ]));

        Assert.Equal(VerificationState.Failed, failed.State);
        Assert.Equal(["M.F(arg) Returned 7"], failed.Calls!.Select(c => $"{c.Function}({string.Join(", ", c.Arguments)}) {c.Exit} {c.Result}"));
        Assert.Equal([new BindingValue(0, "n", "7", [])], failed.Trace!.Bindings);
        Assert.Equal([new BranchStep(0, 1)], failed.Trace.Branches);
        Assert.Equal(1, argument.Renders);
    }

    /// <summary>A value whose rendering throws.</summary>
    private sealed class ThrowingRender
    {
        public override string ToString() => throw new InvalidOperationException("no text");
    }

    /// <summary>An exception whose message throws.</summary>
    private sealed class ThrowingMessage : Exception
    {
        public override string Message => throw new InvalidOperationException("no message");
    }

    /// <summary>A value that counts how often it is rendered.</summary>
    private sealed class CountedRender(string text)
    {
        public int Renders { get; private set; }

        public override string ToString()
        {
            Renders++;
            return text;
        }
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
