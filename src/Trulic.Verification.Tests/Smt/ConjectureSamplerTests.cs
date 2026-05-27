using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Conjecture sampler corpus. The sampler is intentionally lower-rigor than
/// the SMT tier — a verified conjecture is never "proven", just "sampled N
/// cases with no counter-example".
/// </summary>
public class ConjectureSamplerTests
{
    private static ConjectureSampler.Result Sample(string source, ulong seed = 0xC0FFEE)
    {
        var module = TrulicParser.Parse(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ConjectureBlocks.Count > 0);
        return ConjectureSampler.Sample(fn.ConjectureBlocks[0], fn, module, seed, caseCount: 50);
    }

    [Fact]
    public void Verifies_TrueClaim_OverInteger()
    {
        var r = Sample(@"
module Test.Conj

pure Double(n: Integer): Integer
  conjecture ""double is plus self"" forall (n) {
    (n) == n + n
  }
{
  return n * 2;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        Assert.Equal(50, r.CasesRun);
    }

    [Fact]
    public void Fails_OnFalseClaim_WithCounterExample()
    {
        var r = Sample(@"
module Test.Conj

pure Square(n: Integer): Integer
  conjecture ""square equals double"" forall (n) {
    (n) == n + n
  }
{
  return n * n;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains("counter-example", r.Detail);
    }

    [Fact]
    public void WhereFilter_NarrowsSampleSpace()
    {
        // The conjecture is true when restricted to n >= 0 but false in the
        // general case — the where clause should let it pass.
        var r = Sample(@"
module Test.Conj

pure Abs(n: Integer): Integer
  conjecture ""non-negative input passes through"" forall (n) where n >= 0 {
    (n) == n
  }
{
  if (n < 0) { return 0 - n; } else { return n; }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Refuses_RawString_PerDay1Scope()
    {
        var r = Sample(@"
module Test.Conj

pure Echo(s: String): String
  conjecture ""identity"" forall (s) {
    (s) == s
  }
{
  return s;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Refused, r.Outcome);
        Assert.Contains("String", r.Detail);
    }

    [Fact]
    public void Seed_Is_Reproducible()
    {
        // Two runs with the same seed should produce identical sample
        // streams; if the conjecture fails, the same case index should
        // surface the same witness both times.
        var src = @"
module Test.Conj

pure Square(n: Integer): Integer
  conjecture ""square equals double"" forall (n) {
    (n) == n + n
  }
{
  return n * n;
}
";
        var a = Sample(src, seed: 0xABCD);
        var b = Sample(src, seed: 0xABCD);
        Assert.Equal(a.Outcome, b.Outcome);
        Assert.Equal(a.Detail, b.Detail);
        Assert.Equal(a.CasesRun, b.CasesRun);
    }
}
