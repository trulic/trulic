using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Corpus tests for the #268 refusal predicate. The predicate is the soundness
/// gate before any Z3 dispatch; these tests pin its accept/refuse boundary.
/// </summary>
public class ProofRefusalPredicateTests
{
    private static (ProofBlock, FunctionDecl, ModuleDecl) Parse(string source)
    {
        var module = TrulicParser.Parse(source);
        var fn = module.Declarations.OfType<FunctionDecl>().Single(f => f.ProofBlocks.Count > 0);
        return (fn.ProofBlocks[0], fn, module);
    }

    private static ProofRefusalPredicate.Refusal? Check(string source)
    {
        var (p, fn, m) = Parse(source);
        return ProofRefusalPredicate.Check(p.Where, p.Assertions, fn, m);
    }

    // ----------------------------------------------------------------------
    // Should-discharge corpus: linear arithmetic, identities, bounds.
    // ----------------------------------------------------------------------

    [Fact]
    public void Accepts_LinearIntegerArithmetic()
    {
        var r = Check(@"
module Test.Accept

pure Double(n: Integer): Integer
  proof ""double is plus self"" forall (n) {
    (n) == n + n
  }
{
  return n * 2;
}
");
        Assert.Null(r);
    }

    [Fact]
    public void Accepts_BoundLaw_OverInteger()
    {
        var r = Check(@"
module Test.Accept

pure Clamp(x: Integer): Integer
  proof ""clamp is non-negative"" forall (x) {
    (x) >= 0
  }
{
  if (x < 0) { return 0; } else { return x; }
}
");
        Assert.Null(r);
    }

    [Fact]
    public void Accepts_IdentityLaw_WithDecimalArithmetic_NoDivision()
    {
        var r = Check(@"
module Test.Accept

pure Scale(x: Decimal, factor: Decimal): Decimal
  proof ""scaling by one is identity"" forall (x) {
    (x, 1.0) == x
  }
{
  return x * factor;
}
");
        Assert.Null(r);
    }

    [Fact]
    public void Accepts_DivisionByLiteralOne()
    {
        var r = Check(@"
module Test.Accept

pure DivByOne(x: Decimal): Decimal
  proof ""x over one"" forall (x) {
    (x) == x
  }
{
  return x / 1.0;
}
");
        Assert.Null(r);
    }

    [Fact]
    public void Accepts_BooleanLaw()
    {
        var r = Check(@"
module Test.Accept

pure IsPositive(n: Integer): Boolean
  proof ""positive iff greater than zero"" forall (n) {
    (n) == n > 0
  }
{
  return n > 0;
}
");
        Assert.Null(r);
    }

    // ----------------------------------------------------------------------
    // Should-refuse corpus: non-exact division, rounded ops, transitive
    // exposure through callees and through the enclosing function body.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_DivisionInProofBody()
    {
        var r = Check(@"
module Test.Refuse

pure Half(x: Decimal): Decimal
  proof ""half"" forall (x) {
    (x) == x / 2.0
  }
{
  return x;
}
");
        Assert.NotNull(r);
        Assert.Contains("/", r!.Reason);
    }

    [Fact]
    public void Refuses_DivisionInEnclosingFunctionBody()
    {
        var r = Check(@"
module Test.Refuse

pure Split(total: Decimal, n: Decimal): Decimal
  proof ""splits are non-negative"" forall (total) {
    (total, 2.0) >= 0
  }
{
  return total / n;
}
");
        Assert.NotNull(r);
        Assert.Contains("/", r!.Reason);
    }

    [Fact]
    public void Refuses_RoundedDivisionInBody()
    {
        var r = Check(@"
module Test.Refuse

pure Split(total: Decimal, n: Decimal): Decimal
  proof ""splits are non-negative"" forall (total) {
    (total, 2.0) >= 0
  }
{
  return total / n rounded HalfUp to 2;
}
");
        Assert.NotNull(r);
        Assert.Contains("rounded HalfUp", r!.Reason);
    }

    [Fact]
    public void Refuses_RoundedDivisionInsideExpectation()
    {
        var r = Check(@"
module Test.Refuse

pure Identity(x: Decimal): Decimal
  proof ""rounded comparison"" forall (x) {
    (x) == x / 3.0 rounded Floor to 2
  }
{
  return x;
}
");
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    [Fact]
    public void Refuses_TransitiveCallee_WithRoundedOp()
    {
        var r = Check(@"
module Test.Refuse

pure Round2(x: Decimal): Decimal
{
  return x / 3.0 rounded HalfUp to 2;
}

pure Outer(x: Decimal): Decimal
  proof ""outer is identity"" forall (x) {
    (x) == x
  }
{
  return Round2(x);
}
");
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    [Fact]
    public void Refuses_CallToFunctionNotInModule()
    {
        // Extern call (unresolvable inside the module) must be refused
        // because the walker cannot prove exactness without seeing the body.
        var r = Check(@"
module Test.Refuse

extern Hash(x: Integer): Integer

pure Echo(n: Integer): Integer
  proof ""echo"" forall (n) {
    (n) == n
  }
{
  return Hash(n);
}
");
        Assert.NotNull(r);
        Assert.Contains("not visible", r!.Reason);
    }
}
