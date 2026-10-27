using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// End-to-end corpus for the proof discharge pipeline. Each test runs a real
/// Z3 invocation; the should-discharge group asserts the proof closes with
/// outcome <see cref="ProofDischargeEngine.Outcome.Verified"/>, the
/// should-refuse group asserts <see cref="ProofDischargeEngine.Outcome.Refused"/>.
/// </summary>
public class ProofDischargeEngineTests
{
    private static ProofDischargeEngine.Result Discharge(string source)
    {
        var module = TrulicParser.Parse(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ForallBlocks.Count > 0);
        return ProofDischargeEngine.Discharge(fn.ForallBlocks[0], fn, module);
    }

    // ----------------------------------------------------------------------
    // Should-discharge under the Decimal→Real / Integer→Int encoding (#268).
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_LinearIntegerIdentity()
    {
        var r = Discharge(@"
module Test.Discharge

pure Double(n: Integer): Integer
  verify ""double is plus self"" forall (n) where n >= -1000000000 && n <= 1000000000 {
    (n) == n + n
  }
{
  return n * 2;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_BoundsLaw_Integer()
    {
        var r = Discharge(@"
module Test.Discharge

pure NonNeg(n: Integer): Integer
  verify ""non-negative output"" forall (n) where n >= 0 {
    (n) >= 0
  }
{
  return n;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_DecimalScalingByOne_IsIdentity()
    {
        var r = Discharge(@"
module Test.Discharge

pure Scale(x: Decimal, factor: Decimal): Decimal
  verify ""scaling by one is identity"" forall (x) {
    (x, 1.0) == x
  }
{
  return x * factor;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void DecimalAdditionCommutes_IsRefused_WhereTheSumCanRound()
    {
        // `a + b` over two inputs can need more digits than a Decimal holds,
        // and the host rounds it there. The solver states the exact sum, so
        // even a law the rounded sum keeps is refused rather than proved over
        // values the host never computes; the sampler answers it instead.
        var r = Discharge(@"
module Test.Discharge

pure Sum(a: Decimal, b: Decimal): Decimal
  verify ""sum commutes"" forall (a, b) where a >= -1000.0 && a <= 1000.0 && b >= -1000.0 && b <= 1000.0 {
    (a, b) == b + a
  }
{
  return a + b;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.Equal(VerificationFailureReason.RefusedOperator, r.Reason);
        Assert.Contains("more digits than a Decimal holds", r.Detail, StringComparison.Ordinal);
    }

    // ----------------------------------------------------------------------
    // Counter-example path: a claim that is genuinely false should come back
    // as Failed, not Unverified — i.e. the encoder must close on the negation
    // and Z3 must produce a model.
    // ----------------------------------------------------------------------

    [Fact]
    public void Fails_OnFalseClaim_WithCounterExample()
    {
        var r = Discharge(@"
module Test.Discharge

pure Square(n: Integer): Integer
  verify ""square equals double"" forall (n) {
    (n) == n + n
  }
{
  return n * n;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, r.Outcome);
        Assert.NotNull(r.Detail);
    }

    // ----------------------------------------------------------------------
    // Should-refuse: the SMT tier declines before any Z3 call.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_DivisionInBody()
    {
        var r = Discharge(@"
module Test.Refuse

pure Half(x: Decimal, n: Decimal): Decimal
  verify ""half"" forall (x) {
    (x, 2.0) >= 0
  }
{
  return x / n;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
        Assert.NotNull(r.RefusedAt);
    }

    [Fact]
    public void Refuses_RoundedDivision()
    {
        var r = Discharge(@"
module Test.Refuse

pure Round2(x: Decimal): Decimal
  verify ""rounded identity"" forall (x) {
    (x) == x
  }
{
  return x / 3.0 rounded HalfUp to 2;
}
");
        Assert.Equal(ProofDischargeEngine.Outcome.Refused, r.Outcome);
    }
}
