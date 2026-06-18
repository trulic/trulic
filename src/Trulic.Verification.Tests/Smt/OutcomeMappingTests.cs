using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Pins the full N→M mapping from each discharge tier's <c>Outcome</c> onto the
/// four-state <see cref="VerificationState"/> model (#423). The previous
/// <c>_ =&gt; Unverified</c> catch-all meant a newly-added outcome would be
/// silently misreported as <c>Unverified</c> with no diagnostic and no test
/// failure; these tests assert every input maps explicitly, with exact bucket
/// counts, and that an out-of-range value throws rather than vanishing.
/// </summary>
public class OutcomeMappingTests
{
    [Fact]
    public void ProofOutcome_FullMapping_WithExactCounts()
    {
        var mapped = Enum.GetValues<ProofDischargeEngine.Outcome>()
            .ToDictionary(o => o, ProofConjectureDispatcher.MapProofOutcome);

        Assert.Equal(VerificationState.Verified, mapped[ProofDischargeEngine.Outcome.Verified]);
        Assert.Equal(VerificationState.Failed, mapped[ProofDischargeEngine.Outcome.Failed]);
        Assert.Equal(VerificationState.Refused, mapped[ProofDischargeEngine.Outcome.Refused]);
        Assert.Equal(VerificationState.Unverified, mapped[ProofDischargeEngine.Outcome.Unverified]);
        // Extern taint is a permanent can't-discharge: documented Unverified.
        Assert.Equal(VerificationState.Unverified, mapped[ProofDischargeEngine.Outcome.ExternTainted]);

        var byState = mapped.Values.GroupBy(s => s).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(1, byState[VerificationState.Verified]);
        Assert.Equal(1, byState[VerificationState.Failed]);
        Assert.Equal(1, byState[VerificationState.Refused]);
        Assert.Equal(2, byState[VerificationState.Unverified]);
    }

    [Fact]
    public void ConjectureOutcome_FullMapping_WithExactCounts()
    {
        var mapped = Enum.GetValues<ConjectureSampler.Outcome>()
            .ToDictionary(o => o, ProofConjectureDispatcher.MapConjectureOutcome);

        Assert.Equal(VerificationState.Verified, mapped[ConjectureSampler.Outcome.Verified]);
        Assert.Equal(VerificationState.Failed, mapped[ConjectureSampler.Outcome.Failed]);
        Assert.Equal(VerificationState.Refused, mapped[ConjectureSampler.Outcome.Refused]);
        Assert.Equal(VerificationState.Unverified, mapped[ConjectureSampler.Outcome.Unverified]);

        var byState = mapped.Values.GroupBy(s => s).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(1, byState[VerificationState.Verified]);
        Assert.Equal(1, byState[VerificationState.Failed]);
        Assert.Equal(1, byState[VerificationState.Refused]);
        Assert.Equal(1, byState[VerificationState.Unverified]);
    }

    [Fact]
    public void ProofOutcome_UnknownValue_Throws()
    {
        // An out-of-range cast simulates a future Outcome member added without
        // a corresponding arm: it must throw, not silently bucket.
        var bogus = (ProofDischargeEngine.Outcome)999;
        Assert.Throws<ArgumentOutOfRangeException>(() => ProofConjectureDispatcher.MapProofOutcome(bogus));
    }

    [Fact]
    public void ConjectureOutcome_UnknownValue_Throws()
    {
        var bogus = (ConjectureSampler.Outcome)999;
        Assert.Throws<ArgumentOutOfRangeException>(() => ProofConjectureDispatcher.MapConjectureOutcome(bogus));
    }

    [Theory]
    [InlineData(VerificationState.Verified, true)]
    [InlineData(VerificationState.Failed, true)]
    [InlineData(VerificationState.Refused, true)]
    [InlineData(VerificationState.Unverified, false)]
    public void IsCacheable_OnlyStableOutcomes(VerificationState state, bool expected)
    {
        // #392: Unverified can be a transient Z3 timeout; caching it under the
        // logic-hash key would stop an idle machine ever retrying. Only the
        // stable three outcomes are cacheable.
        Assert.Equal(expected, ProofConjectureDispatcher.IsCacheable(state));
    }
}
