using Trulic.Runtime.Verification;
using Xunit;

namespace Trulic.Verification.Tests;

public sealed class PrivateRejectionEvidenceTests
{
    [Fact]
    public void Evidence_RequiresVerifiedSubjectCallOfExactFunctionKindAndRejectedExit()
    {
        var count = 0;
        var credited = 0;
        foreach (var state in Enum.GetValues<VerificationState>())
        foreach (var position in new[] { 0, 1, 2 })
        foreach (var identity in new[] { "exact", "other function", "other kind" })
        foreach (var exit in new CallExit?[] { null, CallExit.Returned, CallExit.Rejected, CallExit.Threw })
        {
            var call = new CallRecord(identity == "other function" ? "Other.Helper" : "Lib.Helper",
                [], [], 1, false, 0, exit, "Bad", 0, 0)
            {
                RejectionType = identity == "other kind" ? "Other.Fault+Variants+Bad" : "Lib.Fault+Variants+Bad",
            };
            var calls = new[] { call, call, call };
            calls[position] = call;
            for (var i = 0; i < calls.Length; i++)
                if (i != position) calls[i] = call with { Exit = CallExit.Returned };
            var row = new VerificationResult("caller", "Caller.trulic", 1, 1, state,
                Calls: calls, Subject: new CallSpan(1, 2));
            var expected = state == VerificationState.Verified && position == 1
                && identity == "exact" && exit == CallExit.Rejected;
            var actual = OutcomeObligationRule.HasRejectionEvidence(row, "Lib.Helper", "Lib.Fault+Variants+Bad");
            Assert.Equal(expected, actual);
            count++;
            if (actual) credited++;
        }
        Assert.Equal(144, count);
        Assert.Equal(1, credited);
    }
}
