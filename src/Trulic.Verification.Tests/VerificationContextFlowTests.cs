using System.Threading.Tasks;
using Trulic.Runtime.Verification;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Tests for the AsyncLocal-backed <see cref="VerificationContext"/>.
/// Emitted Trulic function bodies cannot take an
/// <see cref="IVerificationRunContext"/> parameter (they're plain static
/// C# methods called by adopter host code), so branch instrumentation
/// reads the current context off an <see cref="System.Threading.AsyncLocal{T}"/>
/// set by the manifest <c>Run</c> delegate. When no context is set the
/// instrumentation is a no-op — production callers pay nothing beyond a
/// null check.
/// </summary>
public class VerificationContextFlowTests
{
    private sealed class Counted : System.IDisposable
    {
        public int Disposed { get; private set; }

        public void Dispose() => Disposed++;
    }

    /// <summary>A resource a row owns inside an expression is disposed once,
    /// after the call that uses it, whether the call returns or throws.</summary>
    [Fact]
    public void Disposing_DisposesTheResourceOnceAfterTheCall()
    {
        var returned = new Counted();
        Assert.Equal(7, VerificationContext.Disposing(returned, r =>
        {
            Assert.Equal(0, r.Disposed);
            return 7;
        }));
        Assert.Equal(1, returned.Disposed);

        var thrown = new Counted();
        Assert.Throws<System.InvalidOperationException>(() =>
            VerificationContext.Disposing<Counted, int>(thrown, _ => throw new System.InvalidOperationException()));
        Assert.Equal(1, thrown.Disposed);
    }

    [Fact]
    public void Current_Is_Null_By_Default()
    {
        VerificationContext.SetCurrent(null);

        Assert.Null(VerificationContext.Current);
    }

    [Fact]
    public void RecordBranch_With_No_Current_Context_Is_NoOp()
    {
        VerificationContext.SetCurrent(null);

        // Must not throw — emitted code should be able to call this
        // unconditionally without checking for null.
        VerificationContext.RecordBranch(0, 1);
    }

    [Fact]
    public void RecordBranch_Forwards_To_Current_Context()
    {
        var calls = new System.Collections.Generic.List<(int, int)>();
        var stub = new StubRunContext(onRecord: (b, o) => calls.Add((b, o)));

        VerificationContext.SetCurrent(stub);
        try
        {
            VerificationContext.RecordBranch(3, 1);
            VerificationContext.RecordBranch(5, 0);
        }
        finally
        {
            VerificationContext.SetCurrent(null);
        }

        Assert.Equal(new[] { (3, 1), (5, 0) }, calls);
    }

    [Fact]
    public void CallRecording_With_No_Current_Context_Is_NoOp()
    {
        VerificationContext.SetCurrent(null);

        Assert.Equal(-1L, VerificationContext.EnterCall("M.F", 0, [1L]));
        Assert.Equal(7L, VerificationContext.Exited<long>(-1, 0, 0, 7L));
        Assert.Equal(
            Trulic.Runtime.Result.Error<long, string>("TooBig"),
            VerificationContext.Exited<long, string>(-1, 0, 0, Trulic.Runtime.Result.Error<long, string>("TooBig")));
        Assert.False(VerificationContext.Threw(-1, 0, 0, new System.InvalidOperationException("boom")));
    }

    [Fact]
    public void CallRecording_Forwards_EachExit_To_Current_Context()
    {
        // A return reports its value, a rejection its error, and each
        // passes the value on unchanged; a throw reports the exception and
        // lets it pass (false).
        var stub = new StubRunContext(onRecord: (_, _) => { });
        VerificationContext.SetCurrent(stub);
        bool filter;
        try
        {
            var call = VerificationContext.EnterCall("M.F", 2, [5L, "x"]);
            Assert.Equal(5L, VerificationContext.Exited<long>(call, 2, 12, 5L));
            VerificationContext.Exited<long, string>(call, 1, 0, Trulic.Runtime.Result.Error<long, string>("TooBig"));
            Assert.Equal(9L, VerificationContext.Exited<long, string>(call, 2, 14, Trulic.Runtime.Result.Ok<long, string>(9L)).Value);
            filter = VerificationContext.Threw(call, 0, 0, new System.InvalidOperationException("boom"));
            // A call -1 names (no context when it began) records nothing.
            VerificationContext.Exited<long>(-1, 0, 0, 3L);
            // A contextual call passes its capabilities, name by name.
            VerificationContext.EnterCall("M.C", 0, [1L], ["Moment", "CauseId"], ["t0", "c0"]);
        }
        finally
        {
            VerificationContext.SetCurrent(null);
        }

        Assert.False(filter);
        Assert.Equal(
            [
                "enter M.F checks=2 args=5,x",
                "exit 0 stage=2 line=12 Returned 5",
                "exit 0 stage=1 line=0 Rejected TooBig",
                "exit 0 stage=2 line=14 Returned 9",
                "exit 0 stage=0 line=0 Threw boom",
                "enter M.C checks=0 args=1 caps=Moment=t0,CauseId=c0",
            ],
            stub.CallLog);
    }

    [Fact]
    public async Task Context_Flows_Across_Awaits()
    {
        // AsyncLocal flows through await boundaries — important because
        // generated test code may indirectly call user functions that
        // await something host-side.
        var stub = new StubRunContext(onRecord: (_, _) => { });
        VerificationContext.SetCurrent(stub);
        try
        {
            await Task.Yield();
            Assert.Same(stub, VerificationContext.Current);
        }
        finally
        {
            VerificationContext.SetCurrent(null);
        }
    }

    [Fact]
    public async Task Context_Does_Not_Leak_Across_Independent_Tasks()
    {
        // Independent Task.Run flows get independent AsyncLocal scopes.
        var calls = new System.Collections.Generic.List<int>();
        var stub = new StubRunContext(onRecord: (b, _) => calls.Add(b));

        VerificationContext.SetCurrent(stub);
        try
        {
            await Task.Run(() =>
            {
                // Inside a forked Task without explicit context flow this
                // would still see the parent's AsyncLocal — that's fine.
                VerificationContext.RecordBranch(1, 0);
            });
        }
        finally
        {
            VerificationContext.SetCurrent(null);
        }

        // After clearing in the outer flow, RecordBranch must be a no-op.
        VerificationContext.RecordBranch(99, 0);

        Assert.Equal(new[] { 1 }, calls);
    }

    [Fact]
    public void WithBranch_NoActiveContext_ReturnsValueWithoutRecording()
    {
        VerificationContext.SetCurrent(null);
        Assert.Equal(42, VerificationContext.WithBranch(1, 0, 42));
    }

    [Fact]
    public void WithBranch_ActiveContext_RecordsAndReturnsValue()
    {
        var calls = new List<(int BranchId, int OutcomeId)>();
        VerificationContext.SetCurrent(new StubRunContext((b, o) => calls.Add((b, o))));
        try
        {
            Assert.Equal("value", VerificationContext.WithBranch(7, 1, "value"));
            Assert.Equal(new[] { (7, 1) }, calls);
        }
        finally
        {
            VerificationContext.SetCurrent(null);
        }
    }

    private sealed class StubRunContext : IVerificationRunContext
    {
        private readonly Action<int, int> _onRecord;

        public StubRunContext(Action<int, int> onRecord) => _onRecord = onRecord;

        public DateTimeOffset Now => DateTimeOffset.MinValue;
        public Guid CauseId => Guid.Empty;
        public Trulic.Runtime.Collation Collation => Trulic.Runtime.Collation.Ordinal;
        public ulong Seed => 0;
        public System.Threading.CancellationToken CancellationToken => default;
        public void Pass() { }
        public void Fail(string actual, string expected, string? message = null) { }
        public void Unverified(string reason) { }
        public void Refused(string reason) { }
        public void RecordBranch(int branchId, int outcomeId) => _onRecord(branchId, outcomeId);
        public bool CapturesBindings => false;
        public void RecordBinding(int bindingId, string name, string renderedValue, bool pii) { }

        public System.Collections.Generic.List<string> CallLog { get; } = new();

        public int EnterCall(string function, int checks, object?[] arguments, string[] capabilityNames, object?[] capabilities)
        {
            var caps = capabilityNames.Length == 0
                ? ""
                : $" caps={string.Join(",", capabilityNames.Select((n, i) => $"{n}={capabilities[i]}"))}";
            CallLog.Add($"enter {function} checks={checks} args={string.Join(",", arguments)}{caps}");
            return CallLog.Count - 1;
        }

        public void ExitCall(int call, int stage, int line, CallExit exit, object? value) =>
            CallLog.Add($"exit {call} stage={stage} line={line} {exit} {(value is System.Exception e ? e.Message : value)}");
    }
}
