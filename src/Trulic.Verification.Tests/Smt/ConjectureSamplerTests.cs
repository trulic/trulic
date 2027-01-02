using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public class ConjectureSamplerTests
{
    private static BoundModule Checked(params ParsedModule[] modules)
    {
        var analysis = SemanticAnalyzer.Analyze(modules);
        Assert.Empty(analysis.Diagnostics);
        var rows = CoreEvaluator.Build(analysis.Hir).Rows;
        Assert.NotEmpty(rows);
        Assert.All(VerificationExecutor.Run([.. rows.Select(row => row.Entry)]),
            result => Assert.True(result.State == VerificationState.Verified, result.Message));
        return analysis.Hir.Single(m => m.Name == modules[0].Name);
    }

    private static ConjectureSampler.Result Sample(string source, ulong seed = 0xC0FFEE, int caseCount = 50)
    {
        var hir = Checked(TrulicParser.Parse(source));
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single(f => f.Forall.Length > 0);
        return ConjectureSampler.Sample(fn.Forall[0], fn, hir, seed, caseCount);
    }

    [Fact]
    public void CollatedSort_UsesTheCanonicalOrdinalCapability()
    {
        var r = Sample("""
            module Test.CollationConjecture

            contextual Rank(_n: Integer): List<String>
              using [Collation]
            {
              return ["𐀀", "\uE000"].sort(value => value, Collation)

              verify "ordinal" { (1) == ["\uE000", "𐀀"] }
              verify "ordinal capability" forall (_n) {
                (_n) == ["\uE000", "𐀀"]
              }
            }
            """);

        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        Assert.Contains("sampled 50 cases", r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void CollatedSort_UsesTheSuppliedCapability()
    {
        var r = Sample($$"""
            module Test.SuppliedCollationConjecture

            contextual Rank(_n: Integer): List<String>
              using [Collation]
            {
              return ["Zed", "Åke"].sort(value => value, Collation)

              verify "english" { (1, Collation: "en") == ["Åke", "Zed"] }
              verify "supplied capability" forall (_n) {
                (_n, Collation: "en") == ["Åke", "Zed"]
              }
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
{
  return n * 2

  verify ""example"" { (3) == 6 }
  verify ""double is plus self"" forall (n) where n >= -1000 && n <= 1000 {
    (n) == n + n
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        Assert.InRange(r.CasesRun, 1, 50);
    }

    [Fact]
    public void Verifies_ComparisonOperators_OverInteger()
    {
        var r = Sample(@"
module Test.Conj

pure Id(n: Integer): Integer
{
  return n

  verify ""example"" { (4) == 4 }
  verify ""ordering laws"" forall (n) where n >= -1000 && n <= 1000 {
    (n) < n + 1
    (n) <= n
    (n) > n - 1
    (n) >= n
    (n) != n + 1
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_BooleanConnectives_AndUnaryNot()
    {
        var r = Sample(@"
module Test.Conj

pure Demorgan(a: Boolean, b: Boolean): Boolean
{
  return a && b

  verify ""example"" { (a: true, b: false) == false }
  verify ""de morgan"" forall (a, b) {
    (a, b) == (!(!a || !b))
  }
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
{
  return a || b

  verify ""example"" { (a: true, b: true) == true }
  verify ""or equals and"" forall (a, b) {
    (a, b) == (a && b)
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains("a =", r.Detail);
        Assert.Contains("b =", r.Detail);
    }

    [Fact]
    public void Verifies_DecimalArithmetic_AndUnaryNegation()
    {
        var r = Sample(@"
module Test.Conj

pure NegateTwice(x: Decimal): Rational
{
  return x

  verify ""example"" { (3.5) == 3.5 }
  verify ""double negation is identity"" forall (x) {
    (x) == -(-x)
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Fails_WhenProductOverflowsRuntimeWidth_NamesDefect()
    {
        var r = Sample(@"
module Test.Conj

pure Triple(n: Integer): Integer
{
  return n * 3

  verify ""example"" { (3) == 9 }
  verify ""a positive input triples to a positive result"" forall (n) where n > 0 {
    (n) > 0
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains("arithmetic overflow", r.Detail);
        Assert.Contains("n =", r.Detail);
    }

    [Fact]
    public void Fails_SquareOverflowsRuntimeWidth_NamesDefect()
    {
        var r = Sample(@"
module Test.Conj

pure Square(n: Integer): Integer
{
  return n * n

  verify ""example"" { (-3) == 9 }
  verify ""a square is never negative"" forall (n) {
    (n) >= 0
  }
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
{
  return n * n

  verify ""example"" { (2) == 4 }
  verify ""square equals double"" forall (n) {
    (n) == n + n
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains("counter-example", r.Detail);
    }

    [Fact]
    public void WhereFilter_NarrowsSampleSpace()
    {
        var r = Sample(@"
module Test.Conj

pure Abs(n: Integer): Integer
{
  if (n < 0) { return 0 - n } else { return n }

  verify ""example"" { (-3) == 3 }
  verify ""non-negative input passes through"" forall (n) where n >= 0 {
    (n) == n
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void IntegerDivisionGivesAnExactQuotient()
    {
        var r = Sample(@"
module Test.Conj

pure DoubleHalf(n: Integer): Rational
{
  return (n + n) / 2

  verify ""example"" { (5) == 5 }
  verify ""double-then-halve is identity"" forall (n) where n >= -1000 && n <= 1000 {
    (n) == n
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Samples_AnImportedAliasDomain_WhoseBaseIsShadowedHere()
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
            {
              return flag

              verify "flag" { (true) == true }
              verify "constructor domain" forall (other)
                where Amount(other) == Amount(other) { (true) == true }
            }
            """);
        var hir = Checked(app, library);
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single(f => f.Forall.Length > 0);

        var r = ConjectureSampler.Sample(
            fn.Forall[0], fn, hir, 0xC0FFEE, caseCount: 50);

        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Refuses_RawString_PerDay1Scope()
    {
        var r = Sample(@"
module Test.Conj

pure Echo(s: String): String
{
  return s

  verify ""example"" { (""hi"") == ""hi"" }
  verify ""identity"" forall (s) {
    (s) == s
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Refused, r.Outcome);
        Assert.Contains("String", r.Detail);
    }

    [Fact]
    public void Seed_Is_Reproducible()
    {
        var src = @"
module Test.Conj

pure Square(n: Integer): Integer
{
  return n * n

  verify ""example"" { (2) == 4 }
  verify ""square equals double"" forall (n) {
    (n) == n + n
  }
}
";
        var a = Sample(src, seed: 0xABCD);
        var b = Sample(src, seed: 0xABCD);
        Assert.Equal(a.Outcome, b.Outcome);
        Assert.Equal(a.Detail, b.Detail);
        Assert.Equal(a.CasesRun, b.CasesRun);
    }

    [Fact]
    public void Verifies_TrueClaim_OverDecimal()
    {
        var r = Sample(@"
module T

pure Double(x: Decimal): Rational
{
  return x * 2.0

  verify ""example"" { (1.5) == 3 }
  verify ""decimal double"" forall (x) where x >= -1000.0 && x <= 1000.0 {
    (x) == x + x
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_TrueClaim_OverBoolean()
    {
        var r = Sample(@"
module T

pure Idem(b: Boolean): Boolean
{
  return b

  verify ""example"" { (true) == true }
  verify ""boolean identity"" forall (b) {
    (b) == b
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void SamplesAUnionWithoutPayloads()
    {
        var r = Sample(@"
module T

union Color { Red, Green, Blue }

pure F(c: Color): Color
{
  return c

  verify ""example"" { (Red) == Red }
  verify ""color identity"" forall (c) {
    (c) == c
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        Assert.Equal(50, r.CasesRun);
    }

    [Theory]
    [InlineData("Option<String>", "None")]
    [InlineData("Label", "Blank")]
    [InlineData("Option<Label>", "None")]
    public void OneUnsupportedPayloadRefusesTheWholeBinding(string type, string example)
    {
        var result = Sample($$"""
            module Test.Labels
            union Label { Blank, Text(Content: String) }
            pure Keep(x: {{type}}): {{type}} {
              return x
              verify "empty" { ({{example}}) == {{example}} }
              verify "same" forall (x) { (x) == x }
            }
            """);
        Assert.Equal((ConjectureSampler.Outcome.Refused, ConjectureSampler.Decline.BindingDomain, 0),
            (result.Outcome, result.Declined, result.CasesRun));
        Assert.Contains("String", result.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("type Tree: Option<List<Tree>>", "Option<Tree>", "deeper than 3")]
    [InlineData("shape Tag { Name: String }", "Option<Option<Option<List<Tag>>>>", "raw `String`")]
    public void TheDepthLimitCannotHideAnUnsupportedPayload(string declaration, string type, string reason)
    {
        var result = Sample($$"""
            module Test.Depth
            {{declaration}}
            pure Keep(t: {{type}}): {{type}} {
              return t
              verify "empty" { (None) == None }
              verify "same" forall (t) { (t) == t }
            }
            """);
        Assert.Equal((ConjectureSampler.Outcome.Refused, ConjectureSampler.Decline.BindingDomain, 0),
            (result.Outcome, result.Declined, result.CasesRun));
        Assert.Contains(reason, result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void AListAtTheDepthLimitStillLetsTheClaimCheckOtherFields()
    {
        var result = Sample("""
            module Shop.Orders
            shape Tag { Code: Integer }
            shape Product { Tags: List<Tag> }
            shape Line { Product: Product }
            shape Order { Lines: List<Line>, Paid: Boolean }
            pure Settled(order: Order): Boolean {
              return order.Paid
              verify "unpaid" { (Order { Lines: [], Paid: false }) == false }
              verify "always unpaid" forall (order) { (order) == false }
            }
            """);
        Assert.Equal(ConjectureSampler.Outcome.Failed, result.Outcome);
        Assert.Contains("Paid: true", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void ACheckedOptionPayloadRetriesRejectedDraws()
    {
        var result = Sample("""
            module Test.Scores
            type Required: Option<Integer>
              check value != None rejects Missing
            union Mark { Blank, Score(Points: Required) }
            pure Keep(mark: Mark): Mark {
              return mark
              verify "blank" { (Blank) == Blank }
              verify "same" forall (mark) { (mark) == mark }
            }
            """);
        Assert.Equal((ConjectureSampler.Outcome.Verified, 50), (result.Outcome, result.CasesRun));
    }

    [Theory]
    [InlineData("union Tree { Leaf, More(Child: Tree) }", "Leaf => 1, More(n) => n + 1", "Leaf")]
    [InlineData("union Tree { Leaf, More(Children: List<Tree>) }", "Leaf => 1, More(ns) => 1 + ns.sum(n => n)", "Leaf")]
    [InlineData("shape Tree { Next: Option<Tree> }", "Tree { Next: rest } => match rest { None => 1, Some(n) => n + 1 }", "Tree { Next: None }")]
    public void StructuralFoldSamplesLeavesAndParents(string tree, string arms, string leaf)
    {
        var source = $$"""
            module Test.Folds
            {{tree}}
            pure Count(node: Tree): Integer {
              return fold node { {{arms}} }
              verify "one" { ({{leaf}}) == 1 }
              verify "size" forall (node) { (node) >= 1 }
            }
            """;
        var sample = Sample(source);
        Assert.Equal((ConjectureSampler.Outcome.Verified, 50), (sample.Outcome, sample.CasesRun));
        Assert.Equal(ConjectureSampler.Outcome.Failed, Sample(source.Replace(">= 1", "== 1", StringComparison.Ordinal)).Outcome);
    }

    [Fact]
    public void AnEmptyListStillEndsARecursiveRecord()
    {
        var result = Sample("""
            module Test.Tree
            union Kind { Book, Toy }
            shape Tree { Children: List<Tree>, Kind: Kind }
            pure Count(t: Tree): Integer {
              return t.Children.Length
              verify "leaf" { (Tree { Children: [], Kind: Book }) == 0 }
              verify "nonnegative" forall (t) { (t) >= 0 }
            }
            """);
        Assert.Equal((ConjectureSampler.Outcome.Verified, 50), (result.Outcome, result.CasesRun));
    }

    [Fact]
    public void ACheckedPayloadInsideAnOptionalGenericCaseKeepsItsDomain()
    {
        const string rule = """
            module Test.Readings
            type Positive: Integer
              check value > 0 rejects Low
              verify "limit" {
                (0) rejects Low
                (1) == 1
              }
            union Reading<T> { Missing, Measured(Amount: T) }
            shape Row { Last: Option<Reading<Positive>> }
            pure Read(row: Row): Integer {
              return match row.Last {
                None => 0
                Some(Missing) => 0
                Some(Measured(n)) => n
              }
              verify "missing" { (Row { Last: None }) == 0 }
              verify "range" forall (row) { (row) >= 0 }
            }
            """;
        var valid = Sample(rule);
        Assert.Equal((ConjectureSampler.Outcome.Verified, 50), (valid.Outcome, valid.CasesRun));
        var hole = Sample(rule.Replace("(row) >= 0", "(row) == 0", StringComparison.Ordinal));
        Assert.Equal(ConjectureSampler.Outcome.Failed, hole.Outcome);
        Assert.Contains("Some(Measured(", hole.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Pending", "counter-example at case 2: v = Cast { For: false, Final: false }")]
    [InlineData("Cast { For: true, Final: false }", "counter-example at case 0: v = Cast { For: true, Final: false }")]
    public void ACounterexampleNamesEachPayloadField(string example, string expected)
    {
        var result = Sample($$"""
            module Test.Votes
            union Vote { Pending, Cast(For: Boolean, Final: Boolean) }
            pure Keep(v: Vote): Vote {
              return v
              verify "vote" { ({{example}}) == {{example}} }
              verify "all pending" forall (v) { (v) == Pending }
            }
            """);
        Assert.Equal(ConjectureSampler.Outcome.Failed, result.Outcome);
        Assert.Equal(expected, result.Detail);
    }

    [Fact]
    public void ATypeCaseAndANamedCaseBothSupplyInputs()
    {
        var result = Sample("""
            module Test.Amount
            union Amount(Integer) { Missing }
            pure Present(a: Amount): Boolean {
              return match a {
                Integer => true
                Missing => false
              }
              verify "missing" { (Missing) == false }
              verify "always missing" forall (a) { (a) == false }
            }
            """);
        Assert.Equal(ConjectureSampler.Outcome.Failed, result.Outcome);
        Assert.Contains("Integer(", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void AnOptionExampleCannotCoverAnUnreachedAssertion()
    {
        var result = Sample("""
            module Test.Required
            error Input { Missing }
            pure Keep(x: Option<Integer>): Option<Integer>
              rejects Input
              check x != None rejects Input.Missing
            {
              return x
              verify "input" {
                (Some(1)) == Some(1)
                (None) rejects Input.Missing
              }
              verify "both" forall (x) {
                (x) == x
                (None) == x
              }
            }
            """, caseCount: 4);
        Assert.Equal(ConjectureSampler.Decline.AssertionUnreached, result.Declined);
        Assert.Equal([2, 0], result.AcceptedPerAssertion);
    }

    [Fact]
    public void Verifies_DecimalAlias_ResolvesViaBaseType()
    {
        var r = Sample(@"
module T

type Rate: Decimal

pure Apply(r: Rate): Rate
{
  return r

  verify ""example"" { (2.5) == 2.5 }
  verify ""alias identity"" forall (r) {
    (r) == r
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Refuses_WhenWhereFilterAlwaysFalse()
    {
        var r = Sample(@"
module T

pure Echo(n: Integer): Integer
{
  return n

  verify ""example"" { (1) == 1 }
  verify ""vacuous"" forall (n) where n > 0 && n < 0 {
    (n) == n + 1
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Refused, r.Outcome);
        Assert.Equal(0, r.CasesRun);
        Assert.Contains("no assertions were evaluated", r.Detail);
    }

    [Fact]
    public void Refuses_WhenNoSamplesDrawn_WithoutBlamingWhere()
    {
        var module = TrulicParser.Parse(@"
module T

pure Echo(n: Integer): Integer
{
  return n

  verify ""example"" { (2) == 2 }
  verify ""no where"" forall (n) {
    (n) == n
  }
}
");
        var hir = Checked(module);
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single(f => f.Forall.Length > 0);
        var r = ConjectureSampler.Sample(fn.Forall[0], fn, hir, 0xC0FFEE, caseCount: 0);

        Assert.Equal(ConjectureSampler.Outcome.Refused, r.Outcome);
        Assert.Equal(0, r.CasesRun);
        Assert.Contains("no assertions were evaluated", r.Detail);
        Assert.Contains("caseCount = 0", r.Detail);
        Assert.DoesNotContain("where clause", r.Detail);
    }

    [Fact]
    public void Verifies_NotEqualComparison()
    {
        var r = Sample(@"
module T

pure Inc(n: Integer): Integer
{
  return n + 1

  verify ""example"" { (4) == 5 }
  verify ""successor differs from self"" forall (n) where n >= -1000 && n <= 1000 {
    (n) != n
  }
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
{
  return n + 1

  verify ""example"" { (1) == 2 }
  verify ""successor greater"" forall (n) where n >= -1000 && n <= 1000 {
    (n) > n
  }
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
{
  return x

  verify ""example"" { (1.5) == 1.5 }
  verify ""identity is le itself"" forall (x) {
    (x) <= x
  }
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
{
  return -n

  verify ""example"" { (2) == -2 }
  verify ""minus negates"" forall (n) where n >= -1000 && n <= 1000 {
    (n) == 0 - n
  }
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
{
  return !(!b)

  verify ""example"" { (true) == true }
  verify ""double-flip is identity"" forall (b) {
    (b) == b
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_ShortCircuitAnd_FalseLeft()
    {
        var r = Sample(@"
module T

pure F(b: Boolean): Boolean
{
  return b && false

  verify ""example"" { (true) == false }
  verify ""false-left short-circuits"" forall (b) {
    (b) == (false && b)
  }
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
{
  return b || true

  verify ""example"" { (false) == true }
  verify ""true-left short-circuits"" forall (b) {
    (b) == (true || b)
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_IfStatementInBody()
    {
        var r = Sample(@"
module T

pure Abs(n: Integer): Integer
{
  if (n < 0) { return 0 - n } else { return n }

  verify ""example"" { (-3) == 3 }
  verify ""abs is non-negative"" forall (n) where n >= -1000 && n <= 1000 {
    (n) >= 0
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_LetStatementInBody()
    {
        var r = Sample(@"
module T

pure Sum(n: Integer): Integer
{
  let twice = n + n
  return twice

  verify ""example"" { (2) == 4 }
  verify ""let binding flows through"" forall (n) where n >= -1000 && n <= 1000 {
    (n) == n + n
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_CallInlining_InModule()
    {
        var r = Sample(@"
module T

pure Helper(n: Integer): Integer {
  return n + n
  verify ""two"" { (2) == 4 }
}

pure Outer(n: Integer): Integer
{
  return Helper(n)

  verify ""example"" { (4) == 8 }
  verify ""outer routes through helper"" forall (n) where n >= -1000 && n <= 1000 {
    (n) == n + n
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_IfExpression_InProofRhs()
    {
        var r = Sample(@"
module T

pure Zero(n: Integer): Integer
{
  return n - n

  verify ""example"" { (3) == 0 }
  verify ""zero matches conditional"" forall (n) {
    (n) == (n > 0 ? n - n : 0)
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Failed_WhenAHandlingArmBreaksTheClaim()
    {
        var r = Sample("""
            module T
            error Fault { Low }
            pure Inner(x: Integer): Integer
              rejects Fault
              check x > 0 rejects Fault.Low
            {
              return x

              verify "inner" {
                (1) == 1
                (0) rejects Fault.Low
              }
            }
            pure Outer(x: Integer): Integer
            {
              return match Inner(x) {
                Low => -1
                v => v
              }

              verify "positive" { (2) == 2 }
              verify "non-negative" forall (x) { (x) >= 0 }
            }
            """);
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
    }

    [Fact]
    public void Failed_WhenAnExactIntegerConversionLeavesTheRange()
    {
        var r = Sample("""
            module T
            pure Whole(d: Decimal): Integer
            {
              return (d rounded Floor to 0).toIntegerExact()

              verify "whole" { (2.5) == 2 }
              verify "rounded" forall (d) { (d) == (d rounded Floor to 0).toIntegerExact() }
            }
            """);
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains("non-representable conversion", r.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Verifies_MultiBindingMultiAssertion()
    {
        var r = Sample(@"
module T

pure Sum(a: Integer, b: Integer): Integer
{
  return a + b

  verify ""example"" { (a: 2, b: 3) == 5 }
  verify ""sum properties"" forall (a, b) where a >= -1000 && a <= 1000 && b >= -1000 && b <= 1000 {
    (a, b) == b + a
    (a, b) >= a + b
    (a, b) <= a + b
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Fails_WhenLaterBindingMustHitBoundaryValue()
    {
        var r = Sample(@"
module T

pure PickThird(_a: Integer, _b: Integer, c: Integer): Integer
{
  return c

  verify ""example"" { (_a: 1, _b: 2, c: 3) == 3 }
  verify ""third binding is never one"" forall (_a, _b, c) {
    (_a, _b, c) != 1
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains("c = 1", r.Detail);
    }

    [Fact]
    public void Verifies_DecimalSubtraction()
    {
        var r = Sample(@"
module T

pure SubOne(x: Decimal): Rational
{
  return x - 1.0

  verify ""example"" { (2.5) == 1.5 }
  verify ""sub one"" forall (x) where x >= -1000.0 && x <= 1000.0 {
    (x) == x - 1.0
  }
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
{
  return x * 2.0

  verify ""example"" { (1.5) == 3 }
  verify ""mul two"" forall (x) where x >= -1000.0 && x <= 1000.0 {
    (x) == x + x
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_DecimalDivision()
    {
        var r = Sample(@"
module T

pure Half(x: Decimal): Rational
{
  return x / 2.0

  verify ""example"" { (3.0) == 1.5 }
  verify ""halve is x/2"" forall (x) {
    (x) == x / 2.0
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_IntegerDivision_NonZero()
    {
        var r = Sample(@"
module T

pure HalfI(n: Integer): Rational
{
  return n / 2

  verify ""example"" { (5) == 2.5 }
  verify ""integer half"" forall (n) {
    (n) == n / 2
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_BoolEqualsComparison()
    {
        var r = Sample(@"
module T

pure Idem(b: Boolean): Boolean
{
  return b

  verify ""example"" { (true) == true }
  verify ""bool eq self"" forall (b) {
    (b) == b
  }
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
{
  return !b

  verify ""example"" { (true) == false }
  verify ""flip differs"" forall (b) {
    (b) != b
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_ShortCircuitAnd_TrueLeft_NeedsRight()
    {
        var r = Sample(@"
module T

pure F(b: Boolean): Boolean
{
  return b

  verify ""example"" { (true) == true }
  verify ""and"" forall (b) {
    (b) == (true && b)
  }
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
{
  return b

  verify ""example"" { (false) == false }
  verify ""or"" forall (b) {
    (b) == (false || b)
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_IfStatement_ExercisesBothBranches()
    {
        var r = Sample(@"
module T

pure Triangle(n: Integer): Integer
{
  if (n > 0) { return n } else { return n }

  verify ""example"" { (-2) == -2 }
  verify ""sign"" forall (n) {
    (n) >= n
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Refuses_AliasOfRawString()
    {
        var r = Sample(@"
module T

type Name: String

pure Echo(s: Name): Name
{
  return s

  verify ""example"" { (""a"") == ""a"" }
  verify ""string identity"" forall (s) {
    (s) == s
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Refused, r.Outcome);
        Assert.Contains("String", r.Detail);
    }

    [Fact]
    public void FailedDetailContainsCaseIndex()
    {
        var r = Sample(@"
module T

pure One(n: Integer): Integer
{
  return n

  verify ""example"" { (1) == 1 }
  verify ""always one"" forall (n) {
    (n) == 1
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains("case", r.Detail);
        Assert.Contains("n =", r.Detail);
    }

    [Fact]
    public void Verifies_ManyCasesHitsRandomGenerator()
    {
        var module = Trulic.Compiler.Syntax.TrulicParser.Parse(@"
module T

pure Double(n: Integer): Integer
{
  return n * 2

  verify ""example"" { (4) == 8 }
  verify ""double"" forall (n) where n >= -1000 && n <= 1000 {
    (n) == n + n
  }
}
");
        var hir = Checked(module);
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single(f => f.Forall.Length > 0);
        var r = ConjectureSampler.Sample(fn.Forall[0], fn, hir, 0xBEEF, caseCount: 20);
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        Assert.InRange(r.CasesRun, 1, 20);
    }

    [Fact]
    public void Verifies_MixedIntegerDecimalAddition()
    {
        var r = Sample(@"
module T

pure Sum(n: Integer, x: Decimal): Rational
{
  return n + x

  verify ""example"" { (3, 0.5) == 3.5 }
  verify ""mixed sum is commutative"" forall (n, x) where n >= -1000 && n <= 1000 && x >= -1000.0 && x <= 1000.0 {
    (n, x) == x + n
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_MixedIntegerDecimalSubtraction()
    {
        var r = Sample(@"
module T

pure Sub(n: Integer, x: Decimal): Rational
{
  return n - x

  verify ""example"" { (3, 0.5) == 2.5 }
  verify ""mixed sub then add"" forall (n, x) where n >= -1000 && n <= 1000 && x >= -1000.0 && x <= 1000.0 {
    (n, x) == n - x
  }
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
{
  return n * x

  verify ""example"" { (3, 0.5) == 1.5 }
  verify ""mixed mul commutes"" forall (n, x) where n >= -1000 && n <= 1000 && x >= -1000.0 && x <= 1000.0 {
    (n, x) == x * n
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_MixedIntegerDecimalDivision()
    {
        var r = Sample(@"
module T

pure Div(n: Integer, x: Decimal): Rational
{
  return x == 0 ? 0 : n / x

  verify ""example"" { (3, 2.0) == 1.5 }
  verify ""mixed div by self"" forall (n, x) where x == 1.0 {
    (n, x) == n
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_UnaryMinus_OnDecimal()
    {
        var r = Sample(@"
module T

pure NegD(x: Decimal): Rational
{
  return -x

  verify ""example"" { (1.5) == -1.5 }
  verify ""minus is sub-from-zero"" forall (x) {
    (x) == 0.0 - x
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Refused_WhenTheBodyRejectsEveryFilteredInput()
    {
        var r = Sample(@"
module T

error F_Error {
  Bad
}

pure F(n: Integer): Integer
  rejects F_Error
  check n >= 0 rejects F_Error.Bad
{
  return n

  verify ""example"" {
    (1) == 1
    (-1) rejects F_Error.Bad
  }
  verify ""rejecting body"" forall (n) where n < 0 {
    (n) == n
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Refused, r.Outcome);
        Assert.Equal(ConjectureSampler.Decline.NoSampleReached, r.Declined);
    }

    [Fact]
    public void Verified_OnListExpressionInBody()
    {
        var r = Sample(@"
module T

pure F(n: Integer): List<Integer>
{
  return [n]

  verify ""example"" { (2) == [2] }
  verify ""list"" forall (n) {
    (n) == [n]
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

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

    [Fact]
    public void Verifies_IfExpression_InFunctionBody()
    {
        var r = Sample(@"
module T

pure Abs(n: Integer): Integer
{
  return n < 0 ? 0 - n : n

  verify ""example"" { (-3) == 3 }
  verify ""abs is non-negative"" forall (n) where n >= -1000 && n <= 1000 {
    (n) >= 0
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_IfBothBranchesReturn()
    {
        var r = Sample(@"
module T

pure Sign(n: Integer): Integer
{
  if (n > 0) { return 1 } else { return 0 - 1 }

  verify ""example"" { (-2) == -1 }
  verify ""sign output is small"" forall (n) where n != 0 {
    (n) != 0
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_AndShortCircuit_RightOperandEvaluated()
    {
        var r = Sample(@"
module T

pure And(a: Boolean, b: Boolean): Boolean
{
  return a && b

  verify ""example"" { (a: true, b: false) == false }
  verify ""and commutes via short-circuit"" forall (a, b) where a == true {
    (a, b) == b
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void Verifies_OrShortCircuit_RightOperandEvaluated()
    {
        var r = Sample(@"
module T

pure Or(a: Boolean, b: Boolean): Boolean
{
  return a || b

  verify ""example"" { (a: false, b: true) == true }
  verify ""or returns right when left is false"" forall (a, b) where a == false {
    (a, b) == b
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
    }

    [Fact]
    public void AHostIndexErrorIsUnavailableEvidence()
    {
        var raised = Assert.Throws<System.ArgumentOutOfRangeException>(() => new System.Collections.Generic.List<int>()[0]);
        Assert.Null(RuntimeDefects.KindOf(raised));
        var result = ConjectureSampler.EscapedSample(raised, 0, 0, false, "in host code");
        Assert.Equal((ConjectureSampler.Outcome.Unverified, 0), (result.Outcome, result.CasesRun));
    }

    [Theory]
    [InlineData("Decimal", "a + a", "a >= 0.0", "0.0", "non-representable conversion")]
    [InlineData("Decimal", "0.0 - a - a", "a <= 0.0", "0.0", "non-representable conversion")]
    [InlineData("Decimal", "a * a", "a >= 0.0", "0.0", "non-representable conversion")]
    [InlineData("Decimal", "a / 0.0000000000000000000000000001", "a >= 1.0", "0.0", "non-representable conversion")]
    [InlineData("Integer", "a + a", "a >= 0", "0", "exceeds the Integer range")]
    [InlineData("Integer", "a * a", "a >= 0", "0", "exceeds the Integer range")]
    public void InterpreterDefectSites_RaiseTheLanguagesOwnDefect_NotTheHosts(
        string typeName, string body, string filter, string zero, string expected)
    {
        if (typeName == "Decimal") body = "(" + body + ").toDecimalExact()";
        var r = Sample($@"
module T

pure Compute(a: {typeName}): {typeName}
{{
  return {body}

  verify ""zero"" {{ ({zero}) == {zero} }}
  verify ""bounded"" forall (a) where {filter} {{
    (a) >= {zero}
  }}
}}
");
        Assert.Equal(ConjectureSampler.Outcome.Failed, r.Outcome);
        Assert.Contains(expected, r.Detail, System.StringComparison.Ordinal);
        Assert.DoesNotContain("too large or too small", r.Detail, System.StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Integer", "n == n + 1", "10000000000")]
    [InlineData("Integer", "n * n >= 0", "10000000000")]
    [InlineData("Integer", "n + n >= 0 && n >= 0", "5000000000000000000")]
    [InlineData("Decimal", "n + n > 79228162514264337593543950335.0", "0.0")]
    [InlineData("Decimal", "n * 3 >= 0.0", "30000000000000000000000000000.0")]
    [InlineData("Decimal", "n + n >= 0.0", "50000000000000000000000000000.0")]
    public void AFilterMustReturnABooleanBeforeItCanExcludeAnInput(string typeName, string filter, string bound)
    {
        var source = $$"""
            module T
            pure Id(n: {{typeName}}): {{typeName}}
            {
              return n

              verify "concrete" { (0) == 0 }
              verify "filtered" forall (n) where {{filter}} {
                (n) < {{bound}}
              }
            }
            """;
        var hir = Checked(TrulicParser.Parse(source));
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single();
        var sampled = ConjectureSampler.Sample(fn.Forall[0], fn, hir, 0xC0FFEE, caseCount: 50);
        Assert.Equal(ConjectureSampler.Outcome.Failed, sampled.Outcome);
        Assert.Equal(typeName == "Integer", sampled.InFilter);
        var proof = ProofDischargeEngine.Discharge(fn.Forall[0], fn, hir);
        Assert.Equal(ProofDischargeEngine.Outcome.Failed, proof.Outcome);
        Assert.Equal(typeName == "Integer", proof.Detail!.Contains("`where`", StringComparison.Ordinal));
    }

    [Fact]
    public void AFilterThatIsMerelyFalse_StillFilters()
    {
        var r = Sample(@"
module T

pure Id(n: Integer): Integer
{
  return n

  verify ""example"" { (0) == 0 }
  verify ""narrow"" forall (n) where n >= 0 && n <= 1 {
    (n) >= 0
  }
}
");
        Assert.Equal(ConjectureSampler.Outcome.Verified, r.Outcome);
        Assert.InRange(r.CasesRun, 1, 50);
        Assert.DoesNotContain(
            "the domain filter could not be evaluated", r.Detail, System.StringComparison.Ordinal);
    }
}
