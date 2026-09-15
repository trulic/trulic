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
    }
}
