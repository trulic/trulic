using System.Collections.Generic;
using Trulic.Lsp.Verification;
using Trulic.Verification;
using Xunit;

namespace Trulic.Lsp.Tests.Verification;

/// <summary>
/// #344 — a failed result's value-level trace is projected onto the live
/// decoration so the editor can expand it under the failing row.
/// </summary>
public class LiveDecorationTraceTests
{
    [Fact]
    public void FromResult_Projects_Rendered_Trace_For_A_Failed_Row()
    {
        var trace = new ExecutionTrace(
            new[]
            {
                new BindingValue(0, "amount", "90", Pii: false),
                new BindingValue(1, "total", "100", Pii: false),
            },
            new List<BranchStep>());
        var result = new VerificationResult(
            EntryName: "Pay_exact",
            SourceFile: "pay.trulic",
            Line: 5,
            Column: 5,
            State: VerificationState.Failed,
            Actual: "90",
            Expected: "100",
            Trace: trace);

        var decoration = LiveDecoration.FromResult(result);

        Assert.Equal(LiveDecorationState.Failed, decoration.State);
        Assert.NotNull(decoration.Trace);
        Assert.Contains("  amount = 90", decoration.Trace!);
        Assert.Contains("  total = 100", decoration.Trace!);
    }

    [Fact]
    public void FromResult_Has_No_Trace_When_None_Captured()
    {
        var result = new VerificationResult(
            EntryName: "Ok",
            SourceFile: "ok.trulic",
            Line: 1,
            Column: 1,
            State: VerificationState.Verified);

        var decoration = LiveDecoration.FromResult(result);

        Assert.Null(decoration.Trace);
    }
}
