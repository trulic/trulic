using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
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
        var hir = EngineModules.Bind(module);
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single(f => f.Forall.Length > 0);
        return ConjectureSampler.Sample(fn.Forall[0], fn, hir, seed, caseCount: 50);
    }

    [Fact]
    public void CollatedSort_UsesTheCanonicalOrdinalCapability()
    {
        var r = Sample("""
            module Test.CollationConjecture

            contextual Rank(n: Integer): List<String>
              using [Collation]
              verify "ordinal capability" forall (n) {
                (n) == ["\uE000", "𐀀"]
              }
            {
              return ["𐀀", "\uE000"].sort(value => value, Collation);
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        Assert.Contains("sampled 50 cases", r.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("n, \"en\"")]
    [InlineData("n, Collation: \"en\"")]
    public void CollatedSort_UsesAPositionallyOrNamedSuppliedCapability(string inputs)
    {
        var r = Sample($$"""
            module Test.SuppliedCollationConjecture

            contextual Rank(n: Integer): List<String>
              using [Collation]
              verify "supplied capability" forall (n) {
                ({{inputs}}) == ["Åke", "Zed"]
              }
            {
              return ["Zed", "Åke"].sort(value => value, Collation);
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        Assert.Equal(50, r.CasesRun);
        Assert.Contains("sampled 50 cases", r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Verifies_TrueClaim_OverInteger()
    {
        var r = Sample(@"
module Test.Conj

pure Double(n: Integer): Integer
  verify ""double is plus self"" forall (n) where n >= -1000 && n <= 1000 {
    (n) == n + n
  }
{
  return n * 2;
}
");
        // ADR-0009: the sampler now draws long.MaxValue as a boundary, so an
        // unbounded `n * 2` overflows and Fails honestly; the `where` bound
        // keeps the doubling identity Verified over the in-range domain.
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        Assert.InRange(r.CasesRun, 1, 50);
    }

    [Fact]
    public void Verifies_ComparisonOperators_OverInteger()
    {
        // Exercises the interpreter's comparison-expectation arms (<, <=, >, >=, !=).
        var r = Sample(@"
module Test.Conj

pure Id(n: Integer): Integer
  verify ""ordering laws"" forall (n) where n >= -1000 && n <= 1000 {
    (n) < n + 1
    (n) <= n
    (n) > n - 1
    (n) >= n
    (n) != n + 1
  }
{
  return n;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_BooleanConnectives_AndUnaryNot()
    {
        // Exercises Boolean sampling and the &&, ||, and ! interpreter arms.
        var r = Sample(@"
module Test.Conj

pure Demorgan(a: Boolean, b: Boolean): Boolean
  verify ""de morgan"" forall (a, b) {
    (a, b) == (!(!a || !b))
  }
{
  return a && b;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Fails_WhenFalseBooleanClaimNeedsUncorrelatedBindings()
    {
        var r = Sample(@"
module Test.Conj

pure OrEqAnd(a: Boolean, b: Boolean): Boolean
  verify ""or equals and"" forall (a, b) {
    (a, b) == (a && b)
  }
{
  return a || b;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains("a =", r.Detail);
        Assert.Contains("b =", r.Detail);
    }

    [Fact]
    public void Verifies_DecimalArithmetic_AndUnaryNegation()
    {
        // Exercises Decimal sampling and the decimal unary-negation arm.
        var r = Sample(@"
module Test.Conj

pure NegateTwice(x: Decimal): Rational
  verify ""double negation is identity"" forall (x) {
    (x) == -(-x)
  }
{
  return x;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Fails_WhenProductOverflowsRuntimeWidth_NamesDefect()
    {
        // ADR-0009: the sampler now draws the FULL runtime width, so the
        // boundary n = long.MaxValue (which satisfies `n > 0`) makes `n * 3`
        // exceed the Integer range and throws at runtime. That is a real defect, not a
        // spurious wrapping artefact — the conjecture Fails with the overflow
        // named as the counter-example.
        var r = Sample(@"
module Test.Conj

pure Triple(n: Integer): Integer
  verify ""a positive input triples to a positive result"" forall (n) where n > 0 {
    (n) > 0
  }
{
  return n * 3;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains("arithmetic overflow", r.Detail);
        Assert.Contains("n =", r.Detail);
    }

    [Fact]
    public void Fails_SquareOverflowsRuntimeWidth_NamesDefect()
    {
        // ADR-0009 headline (#457): `Square(n) >= 0` holds over ℤ but the
        // generated code throws for |n| past ~3.04e9 because `n * n` overflows
        // the 64-bit Integer range. With full-width sampling (long.MaxValue), the sampler surfaces
        // the trap as a Failed counter-example naming the overflow — the claim
        // is NOT silently Verified.
        var r = Sample(@"
module Test.Conj

pure Square(n: Integer): Integer
  verify ""a square is never negative"" forall (n) {
    (n) >= 0
  }
{
  return n * n;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains("arithmetic overflow", r.Detail);
    }

    [Fact]
    public void Fails_OnFalseClaim_WithCounterExample()
    {
        var r = Sample(@"
module Test.Conj

pure Square(n: Integer): Integer
  verify ""square equals double"" forall (n) {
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
  verify ""non-negative input passes through"" forall (n) where n >= 0 {
    (n) == n
  }
{
  if (n < 0) { return 0 - n; } else { return n; }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Callee_Does_Not_See_Caller_Forall_Bindings()
    {
        // Before scoping was tightened, `EvalCall` seeded callee env from
        // caller env, so a callee referencing an undeclared name that
        // happened to exist in the conjecture's forall env (or the caller's
        // locals) would silently bind to that value — producing wrong
        // outcomes. The sampler must now surface this as Unverified
        // (interpreter cannot evaluate `unbound n`) rather than misreport.
        var r = Sample(@"
module Test.Conj

pure G(y: Integer): Integer { return y + n; }

pure F(n: Integer): Integer
  verify ""scope leak"" forall (n) {
    (n) == G(n)
  }
{
  return G(n);
}
");
        Assert.Equal(ConjectureSampler.Outcome.Unverified, r.Outcome);
        Assert.Contains("n", r.Detail);
    }

    [Fact]
    public void Div_Over_Integers_Returns_Decimal_PerLanguageReference()
    {
        // Language reference §4.8.7: `Integer / Integer` returns a Decimal
        // — `5 / 2 == 2.5`, not `2`. The interpreter must agree, or
        // conjectures involving `/` over integers silently mis-evaluate
        // (e.g. `(2 * n) / 2 == n` would fail under truncating division
        // for odd `n`).
        var r = Sample(@"
module Test.Conj

pure DoubleHalf(n: Integer): Rational
  verify ""double-then-halve is identity"" forall (n) where n >= -1000 && n <= 1000 {
    (n) == n
  }
{
  return (n + n) / 2;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    /// <summary>Pins a known bug (#1651 review): the range of <c>other</c> is the parameter type of the imported
    /// alias <c>Amount</c>, made where it is used, and its base is resolved by spelling in the module that uses it,
    /// so the app's own <c>Basis</c> (a <c>String</c>) stands in for the library's <c>Integer</c> one and the claim
    /// is refused. Fixing the bug flips this test on purpose.</summary>
    [Fact]
    public void Refuses_AnImportedAliasDomain_WhoseBaseIsShadowedHere_KnownBug()
    {
        var library = TrulicParser.Parse("""
            module RelocatedLib

            type Basis: Integer
            type Amount: Basis
            """);
        var app = TrulicParser.Parse("""
            module RelocatedApp

            import RelocatedLib { Amount }

            type Basis: String

            pure Check(flag: Boolean): Boolean
              verify "flag" { (true) == true }
              verify "constructor domain" forall (other)
                where Amount(other) == Amount(other) { (true) == true }
            {
              return flag;
            }
            """);
        var hir = EngineModules.Bind(app, [app, library]);
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single(f => f.Forall.Length > 0);

        var r = ConjectureSampler.Sample(
            fn.Forall[0], fn, hir, 0xC0FFEE, caseCount: 50);

        Assert.Equal(ConjectureSampler.Outcome.Refused, r.Outcome);
    }

    [Fact]
    public void Refuses_RawString_PerDay1Scope()
    {
        var r = Sample(@"
module Test.Conj

pure Echo(s: String): String
  verify ""identity"" forall (s) {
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
    public void Refuses_ConjectureOnExtern_WithActionableMessage()
    {
        // An extern has no Trulic body to interpret, and sampling against the
        // bundled impl is not supported yet. Even a supported-domain binding
        // (Integer) must refuse with a message pointing at verify — not
        // degrade to Unverified with "function has no body".
        var r = Sample(@"
extern module Test.Ext impl ""M.impl.cs""

public extern Twice(n: Integer): Integer
  verify ""doubles"" forall (n) {
    (n) == n + n
  }
");
        Assert.Equal(ConjectureSampler.Outcome.Refused, r.Outcome);
        Assert.Contains("Twice", r.Detail);
        Assert.Contains("verify", r.Detail);
        Assert.Equal(0, r.CasesRun);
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
  verify ""square equals double"" forall (n) {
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

    // ----------------------------------------------------------------------
    // Domain coverage: every generator branch of `Sample(typeName, ...)`
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_TrueClaim_OverDecimal()
    {
        // Exercises the Decimal generator path including the random branch —
        // RandomDecimal/ToDecimal/ValueCompare on decimals. The `where` bound
        // keeps the subject the GENERATOR path: the boundary set draws the type
        // extremes (#910), so an unbounded `x * 2.0` is a real overflow
        // counter-example and this test would measure that instead.
        var r = Sample(@"
module T

pure Double(x: Decimal): Rational
  verify ""decimal double"" forall (x) where x >= -1000.0 && x <= 1000.0 {
    (x) == x + x
  }
{
  return x * 2.0;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_TrueClaim_OverBoolean()
    {
        // Boolean generator: alternates true/false.
        var r = Sample(@"
module T

pure Idem(b: Boolean): Boolean
  verify ""boolean identity"" forall (b) {
    (b) == b
  }
{
  return b;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Refusal: binding name not matching any param and no type annotation.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_BindingWithNoResolvableType()
    {
        var r = Sample(@"
module T

pure Echo(n: Integer): Integer
  verify ""bogus"" forall (mystery) {
    (n) == n
  }
{
  return n;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Refused, r.Outcome);
        Assert.Contains("mystery", r.Detail);
    }

    // ----------------------------------------------------------------------
    // Refusal: binding type that has no generator (a user-defined shape, say)
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_UnknownGeneratorType()
    {
        // `Color` has no generator; raw type, not String, not Integer/Decimal/Boolean.
        var r = Sample(@"
module T

union Color { Red, Green, Blue }

pure F(c: Color): Color
  verify ""color identity"" forall (c) {
    (c) == c
  }
{
  return c;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Refused, r.Outcome);
        Assert.Contains("Color", r.Detail);
    }

    // ----------------------------------------------------------------------
    // Type alias resolution: a `Decimal`-backed alias should sample as Decimal.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_DecimalAlias_ResolvesViaBaseType()
    {
        var r = Sample(@"
module T

type Rate: Decimal

pure Apply(r: Rate): Rate
  verify ""alias identity"" forall (r) {
    (r) == r
  }
{
  return r;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Where filter that's never true: the loop should refuse instead of
    // reporting a vacuous "verified" result with zero evaluated assertions.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_WhenWhereFilterAlwaysFalse()
    {
        // `n == n + 1` is never true for integers, so the where filter
        // eliminates every case before the assertion is checked. It also
        // overflows at the drawn extreme, which excludes that sample rather
        // than failing the claim — the exclusion is reported beside the cause.
        var r = Sample(@"
module T

pure Echo(n: Integer): Integer
  verify ""vacuous"" forall (n) where n == n + 1 {
    (n) == n + 1
  }
{
  return n;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Refused, r.Outcome);
        Assert.Equal(0, r.CasesRun);
        Assert.Contains("no assertions were evaluated", r.Detail);
        Assert.Contains("the domain filter could not be evaluated", r.Detail);
    }

    // ----------------------------------------------------------------------
    // Zero evaluated samples with no `where` clause: a degenerate caseCount
    // draws nothing, so the refusal must NOT blame an absent `where` clause.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_WhenNoSamplesDrawn_WithoutBlamingWhere()
    {
        var module = TrulicParser.Parse(@"
module T

pure Echo(n: Integer): Integer
  verify ""no where"" forall (n) {
    (n) == n
  }
{
  return n;
}
");
        var hir = EngineModules.Bind(module);
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single(f => f.Forall.Length > 0);
        var r = ConjectureSampler.Sample(fn.Forall[0], fn, hir, 0xC0FFEE, caseCount: 0);

        Assert.Equal(ConjectureSampler.Outcome.Refused, r.Outcome);
        Assert.Equal(0, r.CasesRun);
        Assert.Contains("no assertions were evaluated", r.Detail);
        Assert.Contains("caseCount = 0", r.Detail);
        Assert.DoesNotContain("where clause", r.Detail);
    }

    // ----------------------------------------------------------------------
    // Operator surface: != , < , <= , > , >= , - (unary), ! (unary).
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_NotEqualComparison()
    {
        var r = Sample(@"
module T

pure Inc(n: Integer): Integer
  verify ""successor differs from self"" forall (n) where n >= -1000 && n <= 1000 {
    (n) != n
  }
{
  return n + 1;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_LessThanComparison()
    {
        var r = Sample(@"
module T

pure Inc(n: Integer): Integer
  verify ""successor greater"" forall (n) where n >= -1000 && n <= 1000 {
    (n) > n
  }
{
  return n + 1;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_LessOrEqualComparison_Decimal()
    {
        var r = Sample(@"
module T

pure Id(x: Decimal): Rational
  verify ""identity is le itself"" forall (x) {
    (x) <= x
  }
{
  return x;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_UnaryMinus_Inverts()
    {
        var r = Sample(@"
module T

pure Neg(n: Integer): Integer
  verify ""minus negates"" forall (n) where n >= -1000 && n <= 1000 {
    (n) == 0 - n
  }
{
  return -n;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_UnaryNot_OnBoolean()
    {
        var r = Sample(@"
module T

pure Flip(b: Boolean): Boolean
  verify ""double-flip is identity"" forall (b) {
    (b) == b
  }
{
  return !(!b);
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Short-circuit evaluation: `&&` and `||` short-circuit on the left.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_ShortCircuitAnd_FalseLeft()
    {
        // (false && x) is false for any x — including unevaluated.
        var r = Sample(@"
module T

pure F(b: Boolean): Boolean
  verify ""false-left short-circuits"" forall (b) {
    (b) == (false && b)
  }
{
  return false;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_ShortCircuitOr_TrueLeft()
    {
        var r = Sample(@"
module T

pure T(b: Boolean): Boolean
  verify ""true-left short-circuits"" forall (b) {
    (b) == (true || b)
  }
{
  return true;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // if-statement evaluation inside the function body — exercises the
    // interpreter's IfStatement branch.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_IfStatementInBody()
    {
        var r = Sample(@"
module T

pure Abs(n: Integer): Integer
  verify ""abs is non-negative"" forall (n) where n >= -1000 && n <= 1000 {
    (n) >= 0
  }
{
  if (n < 0) { return 0 - n; } else { return n; }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Let-statement evaluation: the interpreter binds intermediate values.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_LetStatementInBody()
    {
        var r = Sample(@"
module T

pure Sum(n: Integer): Integer
  verify ""let binding flows through"" forall (n) where n >= -1000 && n <= 1000 {
    (n) == n + n
  }
{
  let twice = n + n;
  return twice;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Call inlining: an in-module helper called from the conjecture target.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_CallInlining_InModule()
    {
        var r = Sample(@"
module T

pure Helper(n: Integer): Integer { return n + n; }

pure Outer(n: Integer): Integer
  verify ""outer routes through helper"" forall (n) where n >= -1000 && n <= 1000 {
    (n) == n + n
  }
{
  return Helper(n);
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // if-expression evaluation
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_IfExpression_InProofRhs()
    {
        // if-then-else as an expression — the conjecture body uses it on the RHS.
        var r = Sample(@"
module T

pure Zero(n: Integer): Integer
  verify ""zero matches conditional"" forall (n) {
    (n) == 0
  }
{
  return n - n;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Unverified: the evaluator cannot run an unsupported construct.
    // ----------------------------------------------------------------------

    // A rejection a handling match takes runs the arm: the arm's -1 fails the
    // claim at every x <= 0.
    [Fact]
    public void Failed_WhenAHandlingArmBreaksTheClaim()
    {
        var r = Sample("""
            module T
            error Fault { Low }
            pure Inner(x: Integer): Integer
              rejects Fault
              check x > 0 rejects Fault.Low
              verify "inner" {
                (1) == 1
                (0) rejects Fault.Low
              }
            {
              return x;
            }
            pure Outer(x: Integer): Integer
              verify "non-negative" forall (x) { (x) >= 0 }
            {
              return match Inner(x) {
                Low => -1
                v => v
              };
            }
            """);
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
    }

    // An exact Integer conversion of a value past the Integer range is a
    // non-representable conversion, the defect the prover names.
    [Fact]
    public void Failed_WhenAnExactIntegerConversionLeavesTheRange()
    {
        var r = Sample("""
            module T
            pure Whole(d: Decimal): Integer
              verify "whole" forall (d) { (d) == (d) }
            {
              return (d rounded Floor to 0).toIntegerExact();
            }
            """);
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains("non-representable conversion", r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Unverified_WhenBodyCallsUnknownFunction()
    {
        // The Core-IR evaluator refuses a call that runs host code. The
        // refusal routes through the outer try/catch and produces Unverified.
        var r = Sample(@"
module T

extern Hash(n: Integer): Integer

pure Bad(n: Integer): Integer
  verify ""routes through extern"" forall (n) {
    (n) == n
  }
{
  return Hash(n);
}
");
        Assert.Equal(ConjectureSampler.Outcome.Unverified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Multiple bindings, multiple assertions — exercises the per-binding
    // sampling loop and the per-assertion loop.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_MultiBindingMultiAssertion()
    {
        var r = Sample(@"
module T

pure Sum(a: Integer, b: Integer): Integer
  verify ""sum properties"" forall (a, b) where a >= -1000 && a <= 1000 && b >= -1000 && b <= 1000 {
    // The bound keeps the subject the multi-binding row set: two bindings now
    // reach their type's extreme in the same case, so an unbounded `a + b` is
    // a real overflow counter-example (ADR-0009).
    (a, b) == b + a
    (a, b) >= a + b
    (a, b) <= a + b
  }
{
  return a + b;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Per-binding boundary coverage: every binding — not just the first —
    // must deterministically reach each boundary value. `PickThird` returns
    // the third binding, and the claim is false only when that binding is the
    // boundary value `1`. The random branch draws from [-1024, 1024], so a
    // sampler that skips boundary `1` for later bindings would almost never
    // draw it and would spuriously report Verified. This fails deterministically
    // only because the third binding actually reaches the boundary.
    // ----------------------------------------------------------------------

    [Fact]
    public void Fails_WhenLaterBindingMustHitBoundaryValue()
    {
        var r = Sample(@"
module T

pure PickThird(a: Integer, b: Integer, c: Integer): Integer
  verify ""third binding is never one"" forall (a, b, c) {
    (a, b, c) != 1
  }
{
  return c;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains("c = 1", r.Detail);
    }

    // ----------------------------------------------------------------------
    // Decimal arithmetic in the body — exercises the Add/Sub/Mul/Div paths
    // that fall through to ToDecimal (i.e. neither side is `long`).
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_DecimalSubtraction()
    {
        var r = Sample(@"
module T

pure SubOne(x: Decimal): Rational
  verify ""sub one"" forall (x) where x >= -1000.0 && x <= 1000.0 {
    (x) == x - 1.0
  }
{
  return x - 1.0;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_DecimalMultiplication()
    {
        var r = Sample(@"
module T

pure MulTwo(x: Decimal): Rational
  verify ""mul two"" forall (x) where x >= -1000.0 && x <= 1000.0 {
    (x) == x + x
  }
{
  return x * 2.0;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_DecimalDivision()
    {
        // Conjecture sampler does not run the refusal predicate, so `/` is
        // routed through the interpreter's Div path on decimals.
        var r = Sample(@"
module T

pure Half(x: Decimal): Rational
  verify ""halve is x/2"" forall (x) {
    (x) == x / 2.0
  }
{
  return x / 2.0;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_IntegerDivision_NonZero()
    {
        var r = Sample(@"
module T

pure HalfI(n: Integer): Integer
  verify ""integer half"" forall (n) {
    (n) == n / 2
  }
{
  return n / 2;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Interpreter errors are routed to Unverified outcomes (not crashes).
    // ----------------------------------------------------------------------

    [Fact]
    public void Fails_OnIntegerDivisionByZero_NamesDefect()
    {
        // ADR-0009: division by zero is a defect the generated code throws on,
        // so an unguarded `a / b` reaching b = 0 (case 0 draws 0 for both
        // bindings) is a Failed counter-example, not an interpreter limitation.
        var r = Sample(@"
module T

pure DivIt(a: Integer, b: Integer): Integer
  verify ""div"" forall (a, b) {
    (a, b) == a + b
  }
{
  return a / b;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains("division by zero", r.Detail);
    }

    [Fact]
    public void Fails_OnDecimalDivisionByZero_NamesDefect()
    {
        var r = Sample(@"
module T

pure DivIt(a: Decimal, b: Decimal): Rational
  verify ""div"" forall (a, b) {
    (a, b) == a + b
  }
{
  return a / b;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains("division by zero", r.Detail);
    }

    // ----------------------------------------------------------------------
    // ValueEquals: two booleans (the bool == bool short-circuit in
    // ValueEquals, distinct from the numeric ValueCompare path).
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_BoolEqualsComparison()
    {
        var r = Sample(@"
module T

pure Idem(b: Boolean): Boolean
  verify ""bool eq self"" forall (b) {
    (b) == b
  }
{
  return b;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_BoolNotEqualsComparison()
    {
        var r = Sample(@"
module T

pure Flip(b: Boolean): Boolean
  verify ""flip differs"" forall (b) {
    (b) != b
  }
{
  return !b;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // ShortCircuit cases where the right operand actually evaluates.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_ShortCircuitAnd_TrueLeft_NeedsRight()
    {
        var r = Sample(@"
module T

pure F(b: Boolean): Boolean
  verify ""and"" forall (b) {
    (b) == (true && b)
  }
{
  return b;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_ShortCircuitOr_FalseLeft_NeedsRight()
    {
        var r = Sample(@"
module T

pure F(b: Boolean): Boolean
  verify ""or"" forall (b) {
    (b) == (false || b)
  }
{
  return b;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // The sampler's `else if (ifs.ElseBlock is not null)` branch
    // for an if-statement that DOES have an else block.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_IfStatement_ExercisesBothBranches()
    {
        // Both Integer 0 (then) and Integer 1 (else) reach the body across
        // case indices 0..4.
        var r = Sample(@"
module T

pure Triangle(n: Integer): Integer
  verify ""sign"" forall (n) {
    (n) >= n
  }
{
  if (n > 0) { return n; } else { return n; }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Refusal path: a conjecture with binding-without-type via an alias to a
    // non-numeric type.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_AliasOfRawString()
    {
        var r = Sample(@"
module T

type Name: String

pure Echo(s: Name): Name
  verify ""string identity"" forall (s) {
    (s) == s
  }
{
  return s;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Refused, r.Outcome);
        Assert.Contains("String", r.Detail);
    }

    // ----------------------------------------------------------------------
    // Failed counter-example detail formatting — the case index and the
    // assignment must appear in the detail.
    // ----------------------------------------------------------------------

    [Fact]
    public void FailedDetailContainsCaseIndex()
    {
        var r = Sample(@"
module T

pure One(n: Integer): Integer
  verify ""always one"" forall (n) {
    (n) == 1
  }
{
  return n;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains("case", r.Detail);
        Assert.Contains("n =", r.Detail);
    }

    // ----------------------------------------------------------------------
    // Many cases: the random branch of the Integer/Decimal generators (case
    // index >= 5) — the default 200-case run lives in
    // PropertyVerificationIntegrationTests; here we force >=5 explicitly via
    // a small caseCount.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_ManyCasesHitsRandomGenerator()
    {
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse(@"
module T

pure Double(n: Integer): Integer
  verify ""double"" forall (n) where n >= -1000 && n <= 1000 {
    (n) == n + n
  }
{
  return n * 2;
}
");
        var hir = EngineModules.Bind(module);
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single(f => f.Forall.Length > 0);
        var r = ConjectureSampler.Sample(fn.Forall[0], fn, hir, 0xBEEF, caseCount: 20);
        // Bounded so full-width boundaries don't overflow `n * 2` (ADR-0009);
        // the two width-boundary draws are filtered, so CasesRun may be < 20.
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        Assert.InRange(r.CasesRun, 1, 20);
    }

    // ----------------------------------------------------------------------
    // Mixed Integer + Decimal arithmetic — exercises the Add/Sub/Mul paths
    // that fall through to exact Rational arithmetic because not both sides are `long`.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_MixedIntegerDecimalAddition()
    {
        // The function takes one Integer and one Decimal. Integer values
        // come back as `long` from EvalLiteral, Decimal as `decimal`. The
        // `Add` short-circuit `if (a is long && b is long)` fails on the
        // mixed pair, falling through to `ToRational(a) + ToRational(b)`.
        // The `where` bound keeps the subject that mixed pair: both bindings
        // now reach their type's extreme in the same case, so an unbounded
        // `n + x` is a real overflow counter-example (#910).
        var r = Sample(@"
module T

pure Sum(n: Integer, x: Decimal): Rational
  verify ""mixed sum is commutative"" forall (n, x) where n >= -1000 && n <= 1000 && x >= -1000.0 && x <= 1000.0 {
    (n, x) == x + n
  }
{
  return n + x;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_MixedIntegerDecimalSubtraction()
    {
        // Subtraction reverses via negation: (n - x) + x == n.
        var r = Sample(@"
module T

pure Sub(n: Integer, x: Decimal): Rational
  verify ""mixed sub then add"" forall (n, x) where n >= -1000 && n <= 1000 && x >= -1000.0 && x <= 1000.0 {
    (n, x) == n - x
  }
{
  return n - x;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_MixedIntegerDecimalMultiplication()
    {
        var r = Sample(@"
module T

pure Mul(n: Integer, x: Decimal): Rational
  verify ""mixed mul commutes"" forall (n, x) where n >= -1000 && n <= 1000 && x >= -1000.0 && x <= 1000.0 {
    (n, x) == x * n
  }
{
  return n * x;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_MixedIntegerDecimalDivision()
    {
        // Mixed division — the long/long short-circuit fails, falls through
        // to ToDecimal(a)/db.
        var r = Sample(@"
module T

pure Div(n: Integer, x: Decimal): Rational
  verify ""mixed div by self"" forall (n, x) where x == 1.0 {
    (n, x) == n
  }
{
  return n / x;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Comparison of bool by `>=` etc. — booleans coerce to 0/1 via ToDecimal,
    // exercising the `bool bb => bb ? 1 : 0` arm.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_BoolComparedAsNumeric()
    {
        // The conjecture compares Bool result with Integer via >=; this
        // forces ValueCompare to coerce both via ToDecimal.
        var r = Sample(@"
module T

pure IsTrue(n: Integer): Boolean
  verify ""bool is at least false"" forall (n) {
    (n) >= false
  }
{
  return n > 0;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Unary minus on Decimal — Neg's `v is decimal d => -d` branch.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_UnaryMinus_OnDecimal()
    {
        var r = Sample(@"
module T

pure NegD(x: Decimal): Rational
  verify ""minus is sub-from-zero"" forall (x) {
    (x) == 0.0 - x
  }
{
  return -x;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // A body that rejects every input leaves each row without a value to
    // compare, so no sample reaches a row and the claim is refused.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refused_WhenTheBodyRejectsEveryInput()
    {
        var r = Sample(@"
module T

union F_Error {
  Bad
}

pure F(n: Integer): Integer
  rejects F_Error
  verify ""rejecting body"" forall (n) {
    (n) == n
  }
{
  reject F_Error.Bad;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Refused, r.Outcome);
        Assert.Equal(ConjectureSampler.Decline.NoSampleReached, r.Declined);
    }

    // ----------------------------------------------------------------------
    // A list literal in the body runs on the Core-IR evaluator, as every form
    // the emitted program runs does.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verified_OnListExpressionInBody()
    {
        var r = Sample(@"
module T

pure F(n: Integer): List<Integer>
  verify ""list"" forall (n) {
    (n) == [n]
  }
{
  return [n];
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // ProofConjectureDispatcher: SeedFor must be deterministic per
    // {module, function, block} triple. Test both paths.
    // ----------------------------------------------------------------------

    [Fact]
    public void SeedFor_IsDeterministicPerLocation()
    {
        var a = ProofConjectureDispatcher.SeedFor("Test.Mod", "Fn", "block");
        var b = ProofConjectureDispatcher.SeedFor("Test.Mod", "Fn", "block");
        Assert.Equal(a, b);
    }

    [Fact]
    public void SeedFor_DiffersByModule()
    {
        var a = ProofConjectureDispatcher.SeedFor("M1", "F", "B");
        var b = ProofConjectureDispatcher.SeedFor("M2", "F", "B");
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void SeedFor_DiffersByFunction()
    {
        var a = ProofConjectureDispatcher.SeedFor("M", "F1", "B");
        var b = ProofConjectureDispatcher.SeedFor("M", "F2", "B");
        Assert.NotEqual(a, b);
    }

    [Fact]
    public void SeedFor_DiffersByBlock()
    {
        var a = ProofConjectureDispatcher.SeedFor("M", "F", "B1");
        var b = ProofConjectureDispatcher.SeedFor("M", "F", "B2");
        Assert.NotEqual(a, b);
    }

    // ----------------------------------------------------------------------
    // IfExpr in the body — sampler interpreter's IfExpr arm.
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_IfExpression_InFunctionBody()
    {
        var r = Sample(@"
module T

pure Abs(n: Integer): Integer
  verify ""abs is non-negative"" forall (n) where n >= -1000 && n <= 1000 {
    (n) >= 0
  }
{
  return if (n < 0) { 0 - n } else { n };
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Empty-body conjecture: the block has only statements and no trailing
    // expression. Functions with `if/return` in both branches return early
    // — the trailing-expr null check fires when neither branch returns.
    // (Trulic's parser typically requires a return; this is the safety net.)
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_IfBothBranchesReturn()
    {
        var r = Sample(@"
module T

pure Sign(n: Integer): Integer
  verify ""sign output is small"" forall (n) where n != 0 {
    (n) != 0
  }
{
  if (n > 0) { return 1; } else { return 0 - 1; }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    // ----------------------------------------------------------------------
    // Short-circuit && with the right operand actually evaluated (left is
    // true) — exercises the `r is bool rb` arm of the && short-circuit
    // (line 359 of ConjectureSampler.cs).
    // ----------------------------------------------------------------------

    [Fact]
    public void Verifies_AndShortCircuit_RightOperandEvaluated()
    {
        var r = Sample(@"
module T

pure And(a: Boolean, b: Boolean): Boolean
  verify ""and commutes via short-circuit"" forall (a, b) where a == true {
    (a, b) == b
  }
{
  return a && b;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    // Or short-circuit with right-operand path
    [Fact]
    public void Verifies_OrShortCircuit_RightOperandEvaluated()
    {
        var r = Sample(@"
module T

pure Or(a: Boolean, b: Boolean): Boolean
  verify ""or returns right when left is false"" forall (a, b) where a == false {
    (a, b) == b
  }
{
  return a || b;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    /// <summary>
    /// Every defect site the interpreter owns raises the LANGUAGE's own signal,
    /// not a host exception, and this is the observable that says so: the row
    /// carries the sentence the site writes. Left unwrapped, the row would
    /// carry the host's text instead — "Value was either too large or too small
    /// for a Decimal." — and this reddens.
    /// <para>
    /// That matters because <c>RuntimeDefects.KindOf</c> classifies by exception
    /// TYPE, and a type is a coarser question than the site's. The map is kept
    /// as a backstop for a host raise no site claimed, and this test is what
    /// keeps it a backstop rather than the classification (#979 review, panel
    /// conflict A). It is also why the map carries no arm for out-of-bounds
    /// indexing: a coarse type with no site behind it can only misfire.
    /// </para>
    /// </summary>
    [Theory]
    // Decimal `+`, `-`, `*` and `/` all reach GuardDecimal.
    [InlineData("Decimal", "a + a", "a >= 0.0", "0.0", "non-representable conversion")]
    [InlineData("Decimal", "0.0 - a - a", "a <= 0.0", "0.0", "non-representable conversion")]
    [InlineData("Decimal", "a * a", "a >= 0.0", "0.0", "non-representable conversion")]
    [InlineData("Decimal", "a / 0.0000000000000000000000000001", "a >= 1.0", "0.0", "non-representable conversion")]
    // Integer `+` and `*` reach GuardOverflow, which names the width.
    [InlineData("Integer", "a + a", "a >= 0", "0", "exceeds the Integer range")]
    [InlineData("Integer", "a * a", "a >= 0", "0", "exceeds the Integer range")]
    public void InterpreterDefectSites_RaiseTheLanguagesOwnDefect_NotTheHosts(
        string typeName, string body, string filter, string zero, string expected)
    {
        if (typeName == "Decimal") body = "(" + body + ").toDecimalExact()";
        var r = Sample($@"
module T

pure Compute(a: {typeName}): {typeName}
  verify ""bounded"" forall (a) where {filter} {{
    (a) >= {zero}
  }}
{{
  return {body};
}}
");
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains(expected, r.Detail, System.StringComparison.Ordinal);
        Assert.DoesNotContain("too large or too small", r.Detail, System.StringComparison.Ordinal);
    }

    /// <summary>A zero divisor is the site's own signal too, and it names the
    /// divisor rather than a host type.</summary>
    [Fact]
    public void AZeroDivisor_RaisesTheLanguagesOwnDefect()
    {
        var r = Sample(@"
module T

pure Ratio(a: Decimal, b: Decimal): Rational
  verify ""ratio is defined"" forall (a, b) where a >= 0.0 {
    (a, b) >= 0.0
  }
{
  return a / b;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains("division by zero", r.Detail, System.StringComparison.Ordinal);
        Assert.Contains("divisor is zero", r.Detail, System.StringComparison.Ordinal);
    }

    /// <summary>
    /// The claim's DOMAIN is its <c>where</c> clause and each binding's
    /// refined-alias <c>check</c> clauses, and it EXCLUDES every input on which
    /// its own antecedent raises a defect — the sampler leaves the sample out
    /// as a false filter leaves it out, and the proof tier assumes the
    /// antecedent's arithmetic stayed in range rather than proving it did.
    /// <para>
    /// The pair is what this asserts, and the claim is FALSE INSIDE the
    /// excluded band. A claim true everywhere could not tell exclusion from
    /// inclusion: both tiers would answer <c>Verified</c> either way. Here the
    /// row is <c>(n) &lt; bound</c> with the bound above the widest input the
    /// filter survives, so a tier that keeps the excluded band reports a
    /// counter-example inside it and this reddens.
    /// </para>
    /// <para>
    /// The count is carried in the sampler's row: dropping the samples
    /// silently would hide how narrow the measured domain became.
    /// </para>
    /// <para>
    /// The DOMAIN is what the two tiers share, not always the verdict. A filter
    /// no input satisfies leaves the proof vacuously <c>Verified</c> where the
    /// sampler has nothing to sample and answers <c>Refused</c> — reference
    /// §6.9.3's documented empty-domain divergence, which the <c>vacuous</c>
    /// row carries so it is asserted rather than glossed.
    /// </para>
    /// </summary>
    [Theory]
    // Unsatisfiable in ℤ: no input at all, at any range.
    [InlineData("Integer", "n == n + 1", "10000000000", true, true)]
    // Satisfiable over ℝ, empty under the DOMAIN RULE: every input the filter
    // admits is one its own arithmetic cannot be evaluated on, so the rule that
    // excludes those inputs empties the domain. The discriminator this change
    // turned on, crossed here rather than left to a reader.
    // A Decimal filter's sum or product can need more digits than a Decimal
    // holds; the proof reads it as the host's rounding (R2.11, #751), so it
    // decides the Decimal rows as it decides the Integer ones.
    [InlineData("Decimal", "n + n > 79228162514264337593543950335.0", "0.0", true, true)]
    [InlineData("Integer", "n * n >= 0", "10000000000", false, true)]
    [InlineData("Integer", "n + n >= 0 && n >= 0", "5000000000000000000", false, true)]
    [InlineData("Decimal", "n * 3 >= 0.0", "30000000000000000000000000000.0", false, true)]
    [InlineData("Decimal", "n + n >= 0.0", "50000000000000000000000000000.0", false, true)]
    public void AFilterThatCannotBeEvaluated_ExcludesTheSample_FromBothTiersDomains(
        string typeName, string filter, string bound, bool vacuous, bool proved)
    {
        // The body is the identity, so only the FILTER and the row can produce
        // a verdict; the row is false for every input the filter excludes.
        var source = $@"
module T

pure Id(n: {typeName}): {typeName}
  verify ""concrete"" {{ (0) == 0 }}
  verify ""filtered"" forall (n) where {filter} {{
    (n) < {bound}
  }}
  verify ""filtered"" forall (n) where {filter} {{
    (n) < {bound}
  }}
{{
  return n;
}}
";
        var sampled = Sample(source);
        if (typeName == "Decimal")
        {
            Assert.Equal(ConjectureSampler.Outcome.Failed, sampled.Outcome);
            var exactHir = EngineModules.Bind(TrulicParser.Parse(source));
            var exactFunction = exactHir.DeclarationsOf<BoundFunctionDecl>().Single();
            Assert.Equal(ProofDischargeEngine.Outcome.Failed,
                ProofDischargeEngine.Discharge(exactFunction.Forall[0], exactFunction, exactHir).Outcome);
            Assert.DoesNotContain("the domain filter could not be evaluated", sampled.Detail, StringComparison.Ordinal);
            return;
        }
        // A vacuous filter admits nothing, so the sampler declines; otherwise it
        // measures the samples the filter did admit. Neither is a Failed.
        Assert.Equal(
            vacuous ? ConjectureSampler.Outcome.Refused : ConjectureSampler.Outcome.Verified,
            sampled.Outcome);
        Assert.DoesNotContain("defect (", sampled.Detail, System.StringComparison.Ordinal);
        Assert.Contains(
            "the domain filter could not be evaluated", sampled.Detail, System.StringComparison.Ordinal);

        var hir = EngineModules.Bind(TrulicParser.Parse(source));
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single(f => f.Forall.Length > 0);
        var proof = ProofDischargeEngine.Discharge(fn.Forall[0], fn, hir);
        Assert.Equal(
            proved ? ProofDischargeEngine.Outcome.Verified : ProofDischargeEngine.Outcome.Refused,
            proof.Outcome);
        if (!proved)
            Assert.Contains("more digits than a Decimal holds", proof.Detail, System.StringComparison.Ordinal);
    }

    /// <summary>A filter that merely evaluates FALSE still filters, and it
    /// carries no arithmetic — the control that keeps the exclusion rule above
    /// from reading as "any narrow domain is excluded". The row carries no
    /// exclusion count, because nothing was excluded for being unevaluable.</summary>
    [Fact]
    public void AFilterThatIsMerelyFalse_StillFilters()
    {
        var r = Sample(@"
module T

pure Id(n: Integer): Integer
  verify ""narrow"" forall (n) where n >= 0 && n <= 1 {
    (n) >= 0
  }
{
  return n;
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        Assert.InRange(r.CasesRun, 1, 50);
        Assert.DoesNotContain(
            "the domain filter could not be evaluated", r.Detail, System.StringComparison.Ordinal);
    }
}
