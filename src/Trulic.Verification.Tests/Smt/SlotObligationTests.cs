using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// #838 — a written term must be able to carry the obligations of the slot it is
/// bound into. A term that is not integer-sorted, written into a slot whose SMT
/// sort family is <c>IntSort</c>, erases every ADR-0009 overflow obligation the
/// slot's body would otherwise raise, and the proof discharges a false
/// <c>Verified</c>.
/// </summary>
public class SlotObligationTests
{
    private static ProofDischargeEngine.Result Discharge(string source)
    {
        var module = TrulicParser.Parse(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ProofBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ProofBlocks[0], fn, module);
    }

    private const string Contradict = @"
module Probe.Contradict

pure Twice(n: Integer): Integer
  proof ""twice is at or above n"" forall (n: Integer) where n >= 0 {
    ({0}) >= n
  }
{
  return n + n;
}
";

    [Fact]
    public void TupleInput_RealSortedTerm_InIntegerSlot_IsRefused()
    {
        var r = Discharge(Contradict.Replace("{0}", "n / 1", System.StringComparison.Ordinal));

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
    }

    [Fact]
    public void TupleInput_TheTwoSpellings_Agree()
    {
        var bare = Discharge(Contradict.Replace("{0}", "n", System.StringComparison.Ordinal));
        var divided = Discharge(Contradict.Replace("{0}", "n / 1", System.StringComparison.Ordinal));

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, bare.Outcome);
        Assert.Equal(bare.Outcome, divided.Outcome);
        Assert.Equal(bare.Reason, divided.Reason);
    }

    private const string CalleeArg = @"
module Probe.Contradict

pure Twice(n: Integer): Integer
{
  return n + n;
}

pure Caller(m: Integer): Integer
  proof ""caller is at or above m"" forall (m: Integer) where (m >= 0 && Twice({0}) >= m) {
    (m) == m
  }
{
  return m;
}
";

    [Fact]
    public void CalleeArgument_RealSortedTerm_InIntegerSlot_IsRefused()
    {
        var r = Discharge(CalleeArg.Replace("{0}", "m / 1", System.StringComparison.Ordinal));

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, r.Reason);
    }

    [Fact]
    public void CalleeArgument_TheTwoSpellings_Agree()
    {
        var bare = Discharge(CalleeArg.Replace("{0}", "m", System.StringComparison.Ordinal));
        var divided = Discharge(CalleeArg.Replace("{0}", "m / 1", System.StringComparison.Ordinal));

        Assert.Equal(ProofDischargeEngine.Outcome.Refused, bare.Outcome);
        Assert.Equal(bare.Outcome, divided.Outcome);
        Assert.Equal(bare.Reason, divided.Reason);
    }
}
