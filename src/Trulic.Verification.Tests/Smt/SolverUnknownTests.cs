using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The Z3 <c>reason-unknown</c> classifier (#482): a resource / time / cancel
/// abort is a transient <see cref="VerificationFailureReason.TimeoutInDischarge"/>
/// a retry may clear; anything else is a genuine
/// <see cref="VerificationFailureReason.SolverIncomplete"/>. Both were
/// previously flattened onto a hard-coded timeout label.
/// </summary>
public class SolverUnknownTests
{
    [Theory]
    [InlineData("timeout")]
    [InlineData("TIMEOUT")]
    [InlineData("canceled")]
    [InlineData("cancelled")]
    [InlineData("(resource limits reached)")]
    [InlineData("max. resource limit exceeded")]
    public void TransientReasons_ClassifyAsTimeout(string reason)
    {
        Assert.True(SolverUnknown.IsTransient(reason));
        Assert.Equal(VerificationFailureReason.TimeoutInDischarge, SolverUnknown.Classify(reason));
    }

    [Theory]
    [InlineData("smt tactic failed to show goal to be sat/unsat")]
    [InlineData("incomplete")]
    [InlineData("unknown")]
    [InlineData("(incomplete quantifiers)")]
    public void GenuineReasons_ClassifyAsIncomplete(string reason)
    {
        Assert.False(SolverUnknown.IsTransient(reason));
        Assert.Equal(VerificationFailureReason.SolverIncomplete, SolverUnknown.Classify(reason));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void MissingReason_IsNotTransient_ClassifiesAsIncomplete(string? reason)
    {
        // An absent reason is not evidence of a transient abort, so it must not
        // be excused as a retriable timeout — treat it as genuine incompleteness.
        Assert.False(SolverUnknown.IsTransient(reason));
        Assert.Equal(VerificationFailureReason.SolverIncomplete, SolverUnknown.Classify(reason));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Describe_MissingReason_IsEmpty_NoBareParentheses(string? reason)
    {
        // A "solver returned unknown" message must not render a bare "()" when
        // Z3 supplied no reason string.
        Assert.Equal(string.Empty, SolverUnknown.Describe(reason));
    }

    [Fact]
    public void Describe_PresentReason_IsParenthesised()
    {
        Assert.Equal(" (timeout)", SolverUnknown.Describe("timeout"));
    }
}
