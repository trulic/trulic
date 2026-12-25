using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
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
    private static (BoundForall, BoundFunctionDecl, BoundModule) Parse(string source)
    {
        var hir = EngineModules.Bind(TrulicParser.Parse(source));
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single(f => f.Forall.Length > 0);
        return (fn.Forall[0], fn, hir);
    }

    private static ProofRefusalPredicate.Refusal? Check(string source)
    {
        var (p, fn, hir) = Parse(source);
        return ProofRefusalPredicate.Check(p.Where, p.Rows, fn, hir);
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
{
  return n * 2

  verify ""double is plus self"" forall (n) {
    (n) == n + n
  }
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
{
  if (x < 0) { return 0 } else { return x }

  verify ""clamp is non-negative"" forall (x) {
    (x) >= 0
  }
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
{
  return x * factor

  verify ""scaling by one is identity"" forall (x) {
    (x, 1.0) == x
  }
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
{
  return x / 1.0

  verify ""x over one"" forall (x) {
    (x) == x
  }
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
{
  return n > 0

  verify ""positive iff greater than zero"" forall (n) {
    (n) == n > 0
  }
}
");
        Assert.Null(r);
    }

    // ----------------------------------------------------------------------
    // Exact-arithmetic corpus: division and rounded operations, directly and
    // through callees and the enclosing function body. The encoder models
    // each, so the predicate accepts it.
    // ----------------------------------------------------------------------

    [Fact]
    public void Accepts_DivisionInProofBody()
    {
        var r = Check(@"
module Test.Refuse

pure Half(x: Decimal): Decimal
{
  return x

  verify ""half"" forall (x) {
    (x) == x / 2.0
  }
}
");
        Assert.Null(r);
    }

    [Fact]
    public void Accepts_DivisionInEnclosingFunctionBody()
    {
        var r = Check(@"
module Test.Refuse

pure Split(total: Decimal, n: Decimal): Decimal
{
  return total / n

  verify ""splits are non-negative"" forall (total) {
    (total, 2.0) >= 0
  }
}
");
        Assert.Null(r);
    }

    [Fact]
    public void Accepts_RoundedDivisionInBody()
    {
        var r = Check(@"
module Test.Refuse

pure Split(total: Decimal, n: Decimal): Decimal
{
  return total / n rounded HalfUp to 2

  verify ""splits are non-negative"" forall (total) {
    (total, 2.0) >= 0
  }
}
");
        Assert.Null(r);
    }

    [Fact]
    public void Accepts_RoundedDivisionInsideExpectation()
    {
        var r = Check(@"
module Test.Refuse

pure Identity(x: Decimal): Decimal
{
  return x

  verify ""rounded comparison"" forall (x) {
    (x) == x / 3.0 rounded Floor to 2
  }
}
");
        Assert.Null(r);
    }

    [Fact]
    public void Accepts_TransitiveCallee_WithRoundedOp()
    {
        var r = Check(@"
module Test.Refuse

pure Round2(x: Decimal): Decimal
{
  return x / 3.0 rounded HalfUp to 2
}

pure Outer(x: Decimal): Decimal
{
  return Round2(x)

  verify ""outer is identity"" forall (x) {
    (x) == x
  }
}
");
        Assert.Null(r);
    }

    [Fact]
    public void Refuses_CallToExtern_AsExternTaint()
    {
        // An extern has no body the encoder can walk; reaching one is a
        // permanent extern-taint refusal (TRULIC3013 downstream), distinct
        // from a widenable operator refusal — and the message names it.
        var r = Check(@"
module Test.Refuse

extern Hash(x: Integer): Integer

pure Echo(n: Integer): Integer
{
  return Hash(n)

  verify ""echo"" forall (n) {
    (n) == n
  }
}
");
        Assert.NotNull(r);
        Assert.Equal(ProofRefusalPredicate.Kind.ExternTaint, r!.RefusalKind);
        Assert.Contains("extern", r.Reason);
    }

    [Theory]
    [InlineData("Hash(n).Echo()")]
    [InlineData("n.Hash()")]
    [InlineData("(n + 1).Hash()")]
    [InlineData("match n {\n  _ => n\n  5 => Hash(n).Echo()\n}")]
    [InlineData("Echo(Hash(n))")]
    public void AResultPattern_SeesAnImportedExternInEitherCallForm(string expression)
    {
        var library = TrulicParser.Parse("""
            extern module Lib.Crypto impl "Crypto.impl.cs"
            public extern Hash(n: Integer): Integer
            """);
        var app = TrulicParser.Parse($$"""
            module App.Core
            import Lib.Crypto
            shape Box { Value: Integer }
            pure Echo(n: Integer): Integer
            {
              return n

              verify "zero" { (0) == 0 }
            }
            pure Wrap(n: Integer): Box
            {
              return Box { Value: n }

              verify "wrapped" forall (n) {
                (n) is { Value: {{expression}} }
              }
            }
            """);
        var modules = new[] { library, app };
        var hir = HirBinder.Bind(app, modules);
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single(f => f.Name == "Wrap");
        var proof = fn.Forall.Single();
        var refusal = ProofRefusalPredicate.Check(
            proof.Where, proof.Rows, fn, hir, ExternTaintAnalyzer.Analyze(modules));

        Assert.Equal(ProofRefusalPredicate.Kind.ExternTaint, refusal?.RefusalKind);
        Assert.Equal("Lib.Crypto.Hash", refusal?.ExternFqn);
    }

    [Theory]
    [InlineData("Value: Hash(n)")]
    [InlineData("Value == Hash(n)")]
    public void AResultPattern_CannotHideAnExtern(string pattern)
    {
        var refusal = Check($$"""
            module Test.Refuse
            extern Hash(x: Integer): Integer
            shape Box { Value: Integer }
            pure Wrap(n: Integer): Box
            {
              return Box { Value: n }

              verify "wrapped" forall (n) {
                (n) is { {{pattern}} }
              }
            }
            """);

        Assert.Equal(ProofRefusalPredicate.Kind.ExternTaint, refusal?.RefusalKind);
        Assert.Equal("Test.Refuse.Hash", refusal?.ExternFqn);
    }

    [Fact]
    public void ExternTaint_Wins_OverDecimalRefusalThatAppearsEarlierInWalk()
    {
        // The body hits a non-exact `/` before the extern call in walk order.
        // Extern taint is the permanent "can't-ever" classification and must
        // win over the widenable Decimal refusal — otherwise the proof would
        // be reported as fixable when it never can be.
        var r = Check(@"
module Test.Refuse

extern Hash(x: Integer): Integer

pure Mixed(n: Decimal): Decimal
{
  let half = n / 2.0
  let h = Hash(1)
  return half

  verify ""mixed blockers"" forall (n) {
    (n) == n
  }
}
");
        Assert.NotNull(r);
        Assert.Equal(ProofRefusalPredicate.Kind.ExternTaint, r!.RefusalKind);
        Assert.Contains("extern", r.Reason);
    }

    // ----------------------------------------------------------------------
    // AST-shape coverage: each wrapper node hides a leaf the predicate
    // refuses, so a walk that misses the node accepts and the case fails.
    // ----------------------------------------------------------------------

    /// <summary>The hidden leaf: a call to a function no module declares,
    /// which the predicate refuses as out of module.</summary>
    private static void AssertRefusedAtTheOpaqueCall(ProofRefusalPredicate.Refusal? r)
    {
        Assert.NotNull(r);
        Assert.Equal(ProofRefusalPredicate.Kind.OutOfModule, r!.RefusalKind);
        Assert.Equal("call to `Opaque` reaches a function whose body is not visible in this module", r.Reason);
    }

    [Fact]
    public void AnAliasConversion_IsNotCalledAnInvisibleFunction()
    {
        var r = Check(@"
module Test.Refuse

error Bad { Range }

type Trit: Integer
  check value >= 0 && value <= 2 rejects Bad.Range

pure Same(n: Trit): Trit {
  return n

  verify ""below two"" forall (n) where n < Trit(2) {
    (n) == n
  }
}
");
        Assert.Equal("`Trit(…)` runs the checks of `Trit`, which the proof does not follow here", r!.Reason);
        Assert.Equal(ProofRefusalPredicate.Kind.Operator, r.RefusalKind);
    }

    /// <summary>
    /// A row that applies the function with <c>it(…)</c>, or with a bare <c>it</c> when it takes no arguments, calls
    /// it there: the refusal its body meets is the first one, ahead of a later call in the row.
    /// </summary>
    [Theory]
    [InlineData("pure Pick(n: Integer): Integer", "(n) == it(n) + Hidden(n)", "  return Opaque(n);", 9, 10)]
    [InlineData("pure Pick(): Integer", "() == it + Hidden(n)", "  return Opaque(1);", 9, 10)]
    public void ASubjectApplication_MeetsTheRefusalOfTheFunctionBody_First(
        string signature, string row, string body, int line, int column)
    {
        var r = Check($@"
module Test.Refuse

{signature}
  verify ""applies the subject"" forall (n: Integer) {{
    {row}
  }}
{{
{body}
}}
");
        AssertRefusedAtTheOpaqueCall(r);
        Assert.Equal((line, column), (r!.Location.Line, r.Location.Column));
    }

    private static void AssertOptionOrderingRefusal(
        ProofRefusalPredicate.Refusal? refusal, int line, int column, bool expected)
    {
        if (!expected)
        {
            Assert.Null(refusal);
            return;
        }
        Assert.NotNull(refusal);
        Assert.Equal(ProofRefusalPredicate.Kind.Operator, refusal!.RefusalKind);
        Assert.StartsWith("this tier cannot state `>` over an `Option`", refusal.Reason, StringComparison.Ordinal);
        Assert.Equal((line, column), (refusal.Location.Line, refusal.Location.Column));
    }

    [Fact]
    public void Refuses_AnOpaqueCallInAWithExpression()
    {
        // `with { ... }` is a wrapper around an inner expression; the
        // walker must descend into both the base and each assignment value.
        var r = Check(@"
module Test.Refuse

shape Cart { Total: Decimal, Count: Integer }

pure Bump(c: Cart, n: Decimal): Cart
{
  return c with {
    Total: Opaque(c.Total),
  }

  verify ""bump preserves count"" forall (c) {
    (c, 1.0) == c
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void Refuses_AnOpaqueCallInAConstruct()
    {
        // `Shape { field: rounded… }` is a ConstructExpr; walker must
        // recurse into the field assignments.
        var r = Check(@"
module Test.Refuse

shape Cart { Total: Decimal }

pure Build(x: Decimal, n: Decimal): Cart
{
  return Cart { Total: Opaque(x) }

  verify ""build identity"" forall (x) {
    (x, 1.0) == Cart { Total: x }
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void Refuses_AnOpaqueCallInAnIfThenBranch()
    {
        var r = Check(@"
module Test.Refuse

pure Pick(x: Decimal, n: Decimal, flag: Boolean): Decimal
{
  if (flag) { return Opaque(x) } else { return x }

  verify ""pick"" forall (x) {
    (x, 1.0, true) == x
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    /// <summary>
    /// A match arm reads its guard and its body wherever it stands: an
    /// ordering over `Option` the tier cannot state is refused in a kept arm's
    /// guard and in its expression body, at the ordering.
    /// In an arm the emitter drops after an unguarded `_` it is refused
    /// nowhere, since the arm never runs and the encoder never reads it.
    /// </summary>
    [Theory]
    [InlineData("1 when Some(n) > None => 2|_ => 3", 12, true)]
    [InlineData("1 => Some(n) > None ? 2 : 3|_ => 3", 10, true)]
    [InlineData("_ => 3|1 when Some(n) > None => 2", 0, false)]
    [InlineData("_ => 3|1 => Some(n) > None ? 2 : 3", 0, false)]
    public void Refuses_AnOptionOrderingOnlyInAnArmTheEmitterKeeps(string arms, int column, bool refused)
    {
        var r = Check($@"
module Test.Refuse

pure Pick(n: Integer): Integer
{{
  return match n {{
    {arms.Replace("|", "\n    ", StringComparison.Ordinal)}
  }};

  verify ""pick"" forall (n) {{
    (n) == 3
  }}
}}
");
        AssertOptionOrderingRefusal(r, 7, column, refused);
    }

    /// <summary>
    /// A table row reads the same way: an ordering over `Option` in a kept
    /// row's result is refused at the ordering, and in a row the emitter drops
    /// after `(_)` it is refused nowhere.
    /// </summary>
    [Theory]
    [InlineData("(0, _) => 1|(5, _) => Some(n) > None ? 3 : 4|(_, _) => 2", 8, 15, true)]
    [InlineData("(0, _) => 1|(_, _) => 2|(5, _) => Some(n) > None ? 3 : 4", 0, 0, false)]
    public void Refuses_AnOptionOrderingOnlyInATableRowTheEmitterKeeps(string rows, int line, int column, bool refused)
    {
        var r = Check($@"
module Test.Refuse

pure Pick(n: Integer): Integer
{{
  return match (n, n) {{
    {rows.Replace("|", "\n    ", StringComparison.Ordinal)}
  }};

  verify ""pick"" forall (n) {{
    (n) == 2
  }}
}}
");
        AssertOptionOrderingRefusal(r, line, column, refused);
    }

    /// <summary>
    /// A kept arm of a statement `match` reads whatever statement its body
    /// is, as a block does: an `if`, a `let`, a `reject` and a `return`.
    /// In an arm the emitter drops after `_` it is refused nowhere.
    /// </summary>
    [Theory]
    [InlineData("0 => return 1|_ => if (Some(n) > None) { return 2; }", 14, true)]
    [InlineData("0 => return 1|_ => let unused = Some(n) > None ? 2 : 3", 23, true)]
    [InlineData("0 => return 1|_ => reject Fault.Bad(Some(n) > None ? 2 : 3)", 27, true)]
    [InlineData("0 => return 1|_ => return Some(n) > None ? 2 : 3", 17, true)]
    [InlineData("_ => return 1|0 => if (Some(n) > None) { return 2; }", 0, false)]
    public void Refuses_AnOptionOrderingInAnyStatementArmTheEmitterKeeps(string arms, int column, bool refused)
    {
        var r = Check($@"
module Test.Refuse

error Fault {{ Bad(Code: Integer) }}

pure Pick(n: Integer): Integer
  rejects Fault
{{
  match n {{
    {arms.Replace("|", "\n    ", StringComparison.Ordinal)}
  }};
  return 2;

  verify ""pick"" forall (n) {{
    (n) == 2
  }}
}}
");
        AssertOptionOrderingRefusal(r, 11, column, refused);
    }

    /// <summary>
    /// Extern reach is the call graph's, which reads every arm and which the
    /// docs publish as `reachesExtern`. So an extern call in an arm the emitter
    /// drops still refuses as extern taint, at the call, and the predicate
    /// agrees with the analyzer.
    /// </summary>
    [Fact]
    public void Refuses_AnExternCallInADroppedArm_AsExternTaintAtTheCall()
    {
        var module = TrulicParser.Parse("""
            module Test.Refuse

            extern Hash(x: Integer): Integer

            pure Pick(n: Integer): Integer
            {
              return match n {
                _ => 1
                5 when Hash(n) > 0 => 2
              }

              verify "pick" forall (n) {
                (n) == 1
              }
            }
            """);
        var hir = HirBinder.Bind(module, [module]);
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single(f => f.Name == "Pick");
        var taint = ExternTaintAnalyzer.Analyze(new[] { module });

        var r = ProofRefusalPredicate.Check(
            fn.Forall[0].Where, fn.Forall[0].Rows, fn, hir, taint);

        Assert.True(taint.ReachesExtern("Test.Refuse.Pick"));
        Assert.NotNull(r);
        Assert.Equal((ProofRefusalPredicate.Kind.ExternTaint, 9, 12), (r!.RefusalKind, r.Location.Line, r.Location.Column));
        Assert.StartsWith("call to `Hash`", r.Reason, StringComparison.Ordinal);
    }

    /// <summary>
    /// An arm whose body is an `if` statement is read as a block reads it, so
    /// an extern call inside it refuses as extern taint at the call, not at the
    /// function through a check clause it does not have.
    /// </summary>
    [Fact]
    public void Refuses_AnExternCallInAnIfBodiedArm_AsExternTaintAtTheCall()
    {
        var module = TrulicParser.Parse("""
            module Test.Refuse

            extern Hash(x: Integer): Integer

            pure Pick(n: Integer): Integer
            {
              match n {
                0 => return 1
                _ => if (n < 0) { return 1 } else { return Hash(n) }
              }
              return 1

              verify "pick" forall (n) {
                (n) == 1
              }
            }
            """);
        var hir = HirBinder.Bind(module, [module]);
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single(f => f.Name == "Pick");
        var taint = ExternTaintAnalyzer.Analyze(new[] { module });

        var r = ProofRefusalPredicate.Check(
            fn.Forall[0].Where, fn.Forall[0].Rows, fn, hir, taint);

        Assert.NotNull(r);
        Assert.Equal((ProofRefusalPredicate.Kind.ExternTaint, 9, 48), (r!.RefusalKind, r.Location.Line, r.Location.Column));
        Assert.StartsWith("call to `Hash`", r.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Refuses_AnOpaqueCallInAListLiteral()
    {
        var r = Check(@"
module Test.Refuse

pure Tally(x: Decimal, n: Decimal): List<Decimal>
{
  return [Opaque(x)]

  verify ""tally"" forall (x) {
    (x, 1.0) == [x]
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void Refuses_AnOpaqueCallInALambdaBody()
    {
        // A lambda's body is walked; a refusing op inside it must surface.
        var r = Check(@"
module Test.Refuse

pure Apply(xs: List<Decimal>, n: Decimal): List<Decimal>
{
  return xs.map(x => Opaque(x))

  verify ""apply"" forall (xs) {
    (xs, 1.0) == xs
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void Refuses_AnOpaqueCallInAMemberAccessObject()
    {
        // Member access wraps the inner expression. A refusing op upstream
        // of the field-name read must still trigger the refusal.
        var r = Check(@"
module Test.Refuse

shape Cart { Total: Decimal }

pure F(c: Cart, n: Decimal): Decimal
{
  return (c with { Total: Opaque(c.Total) }).Total

  verify ""member"" forall (c) {
    (c, 1.0) == c.Total
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void Refuses_AnOpaqueCallInAUnaryNegation()
    {
        var r = Check(@"
module Test.Refuse

pure F(x: Decimal, n: Decimal): Decimal
{
  return -(Opaque(x))

  verify ""negate"" forall (x) {
    (x, 1.0) == 0.0 - x
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void Refuses_AnOpaqueCallInACallArgument()
    {
        var r = Check(@"
module Test.Refuse

pure Identity(d: Decimal): Decimal { return d }

pure F(x: Decimal, n: Decimal): Decimal
{
  return Identity(Opaque(x))

  verify ""thread"" forall (x) {
    (x, 1.0) == x
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    // ----------------------------------------------------------------------
    // Statement-form walks: refusal must surface from let/return/if/reject
    // statements inside the enclosing function body.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_AnOpaqueCallInALetBinding()
    {
        var r = Check(@"
module Test.Refuse

pure F(x: Decimal, n: Decimal): Decimal
{
  let half = Opaque(x)
  return half

  verify ""let-bound"" forall (x) {
    (x, 2.0) == x
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void Refuses_AnOpaqueCallInAnIfStatementCondition()
    {
        // Walker recurses into the if-condition itself; a refusing op
        // hidden there must surface.
        var r = Check(@"
module Test.Refuse

pure F(x: Decimal, n: Decimal): Decimal
{
  if (Opaque(x) > 0.0) { return x } else { return x }

  verify ""hidden in cond"" forall (x) {
    (x, 2.0) == x
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void Refuses_AnOpaqueCallInAnIfStatementElseBlock()
    {
        var r = Check(@"
module Test.Refuse

pure F(x: Decimal, n: Decimal): Decimal
{
  if (x > 0.0) { return x } else { return Opaque(x) }

  verify ""hidden in else"" forall (x) {
    (x, 2.0) == x
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void Refuses_AnOpaqueCallInARejectStatementError()
    {
        // RejectStatement carries an Error expression that the walker
        // descends into.
        var r = Check(@"
module Test.Refuse

union F_Error { Bad(Detail: Decimal) }

pure F(x: Decimal, n: Decimal): Decimal
  rejects F_Error
{
  if (x < 0.0) {
    reject F_Error.Bad(Opaque(x))
  }
  return x

  verify ""reject path"" forall (x) where x >= 0.0 {
    (x, 1.0) >= 0.0
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    // ----------------------------------------------------------------------
    // Where-clause walking
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_AnOpaqueCallInAWhereClause()
    {
        // The proof's `where` clause is walked first; refusal there short-
        // circuits before the assertions are visited.
        var r = Check(@"
module Test.Refuse

pure F(x: Decimal, n: Decimal): Decimal
{
  return x

  verify ""where rounded"" forall (x) where x == Opaque(x) {
    (x, 1.0) == x
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    // ----------------------------------------------------------------------
    // The walker visits identifiers/literals as no-op leaves; verify
    // accept-case parity by walking a proof body that only uses them.
    // ----------------------------------------------------------------------

    [Fact]
    public void Accepts_PureIdentifierProof()
    {
        var r = Check(@"
module Test.Accept

pure Id(n: Integer): Integer
{
  return n

  verify ""identity"" forall (n) {
    (n) == n
  }
}
");
        Assert.Null(r);
    }

    // ----------------------------------------------------------------------
    // The `/ by literal 1` short-circuit must still propagate a refusal
    // hidden in the left operand.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_AnOpaqueCallInsideADivisionByOne()
    {
        var r = Check(@"
module Test.Refuse

pure F(x: Decimal, n: Decimal): Decimal
{
  return Opaque(x) / 1.0

  verify ""nested"" forall (x) {
    (x, 1.0) == x
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    // ----------------------------------------------------------------------
    // Accept-case for `/ 1.0` with a literal-one form that exercises the
    // `1.00`, `1.000`-tolerant IsLiteralOne branch.
    // ----------------------------------------------------------------------

    [Fact]
    public void Accepts_DivisionByTrailingZeroOneLiteral()
    {
        // `x / 1.00` is accepted by the `1.<zeros>` branch of IsLiteralOne.
        var r = Check(@"
module Test.Accept

pure F(x: Decimal): Decimal
{
  return x / 1.00

  verify ""div by 1.00"" forall (x) {
    (x) == x
  }
}
");
        Assert.Null(r);
    }

    // ----------------------------------------------------------------------
    // Negative: `1.5` looks like `1.<digits>` but isn't exact-one, so the
    // branch that returns false for non-zero digits after the dot must fire.
    // ----------------------------------------------------------------------

    [Fact]
    public void Accepts_DivisionBy_1_5_LiteralNotOne()
    {
        var r = Check(@"
module Test.Refuse

pure F(x: Decimal): Decimal
{
  return x / 1.5

  verify ""div by 1.5"" forall (x) {
    (x) == x
  }
}
");
        Assert.Null(r);
    }

    // ----------------------------------------------------------------------
    // Many AST node shapes must be walked without refusing — accept-case
    // coverage proving the walker visits them and returns null. A refusing
    // sub-expression must surface from each shape.
    // ----------------------------------------------------------------------

    [Fact]
    public void Accepts_MemberAccess_OnParameter()
    {
        // MemberAccessExpr at top level of the proof body.
        var r = Check(@"
module Test.Accept

shape Cart { Total: Decimal }

pure GetTotal(c: Cart): Decimal
{
  return c.Total

  verify ""member access"" forall (c) {
    (c) == c.Total
  }
}
");
        Assert.Null(r);
    }

    [Fact]
    public void Accepts_WithExpression_Without_RoundedOp()
    {
        var r = Check(@"
module Test.Accept

shape Cart { Total: Decimal, Count: Integer }

pure Bump(c: Cart, n: Decimal): Cart
{
  return c with { Total: c.Total + n }

  verify ""bump"" forall (c) {
    (c, 0.0) == c
  }
}
");
        Assert.Null(r);
    }

    [Fact]
    public void Accepts_ConstructExpression_Without_RoundedOp()
    {
        var r = Check(@"
module Test.Accept

shape Box { Value: Integer }

pure Build(n: Integer): Box
{
  return Box { Value: n }

  verify ""build"" forall (n) {
    (n) == Box { Value: n }
  }
}
");
        Assert.Null(r);
    }

    [Fact]
    public void Accepts_SomeExpression()
    {
        // SomeExpr appears as an Option<T> producer; walker must descend
        // into its inner value but not refuse.
        var r = Check(@"
module Test.Accept

pure Wrap(n: Integer): Option<Integer>
{
  return Some(n)

  verify ""wrap"" forall (n) {
    (n) == Some(n)
  }
}
");
        Assert.Null(r);
    }

    [Fact]
    public void Accepts_ListExpression_Without_RoundedOp()
    {
        var r = Check(@"
module Test.Accept

pure Tally(n: Integer): List<Integer>
{
  return [n]

  verify ""tally"" forall (n) {
    (n) == [n]
  }
}
");
        Assert.Null(r);
    }

    [Fact]
    public void Accepts_IfStatement_WithElseBranch()
    {
        // Walker must recurse into both then- and else-blocks.
        var r = Check(@"
module Test.Accept

pure Clamp(x: Integer): Integer
{
  if (x < 0) { return 0 } else { return x }

  verify ""clamp"" forall (x) {
    (x) >= 0
  }
}
");
        Assert.Null(r);
    }

    [Fact]
    public void Accepts_LetStatement_WithoutRefusal()
    {
        var r = Check(@"
module Test.Accept

pure Twice(n: Integer): Integer
{
  let t = n + n
  return t

  verify ""twice"" forall (n) {
    (n) == n + n
  }
}
");
        Assert.Null(r);
    }

    [Fact]
    public void Accepts_NestedFunctionCall_RecursesIntoCallee()
    {
        // The walker recurses into the in-module callee body; an accept
        // case proves the recursion-finally path is exercised on the way out.
        var r = Check(@"
module Test.Accept

pure Helper(n: Integer): Integer { return n + 1 }

pure Outer(n: Integer): Integer
{
  return Helper(n)

  verify ""outer"" forall (n) {
    (n) >= n
  }
}
");
        Assert.Null(r);
    }

    // ----------------------------------------------------------------------
    // Refusal sourced from less-frequently-walked AST shapes.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_AnOpaqueCallFlowingIntoAMatchViaLet()
    {
        // The match subject is just an identifier here; refusal sourced
        // from the let-binding that flows in. This still walks MatchExpr
        // (the subject's IdentifierExpr is a no-op leaf) but the let-stmt
        // walker catches the refusing expression.
        var r = Check(@"
module Test.Refuse

union Choice {
  Yes
  No
}

pure F(x: Decimal, n: Decimal, c: Choice): Decimal
{
  let y = Opaque(x)
  return match c {
    Choice.Yes => y
    Choice.No => y
  }

  verify ""subject"" forall (x) {
    (x, 1.0, Choice.Yes) == x
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void Refuses_AnOpaqueCallInsideASomeWrapper()
    {
        var r = Check(@"
module Test.Refuse

pure F(x: Decimal, n: Decimal): Option<Decimal>
{
  return Some(Opaque(x))

  verify ""some-wrap"" forall (x) {
    (x, 1.0) == Some(x)
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void Refuses_AnOpaqueCallInsideAListElement()
    {
        var r = Check(@"
module Test.Refuse

pure F(x: Decimal, n: Decimal): List<Decimal>
{
  return [Opaque(x)]

  verify ""list"" forall (x) {
    (x, 1.0) == [x]
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void Refuses_AnOpaqueCallInsideAnIfExpressionElseBranch()
    {
        var r = Check(@"
module Test.Refuse

pure F(x: Decimal, n: Decimal, flag: Boolean): Decimal
{
  if (flag) { return x } else { return Opaque(x) }

  verify ""if-else"" forall (x) {
    (x, 1.0, true) == x
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    // ----------------------------------------------------------------------
    // Calls via QualifiedIdentifierExpr — the walker's ResolveCalleeName
    // must follow Module.Func dotted references too. The qualified call
    // either refuses (out-of-module) or is treated as out-of-module since
    // the local map keys on the bare name only.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_QualifiedCall_OutOfModule()
    {
        // `Other.Hash` is an out-of-module reference; refusal must surface
        // through the QualifiedIdentifierExpr branch of ResolveCalleeName.
        var r = Check(@"
module Test.Refuse

pure F(n: Integer): Integer
{
  return Other.Hash(n)

  verify ""qualified"" forall (n) {
    (n) == n
  }
}
");
        Assert.NotNull(r);
        Assert.Contains("not visible", r!.Reason);
    }

    // ----------------------------------------------------------------------
    // List lookup in the function body must be walked.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_AnOpaqueCallInsideAnIndexCollection()
    {
        var r = Check(@"
module Test.Refuse

pure F(items: List<Decimal>, n: Decimal): Option<Decimal>
{
  return [Opaque(n)].get(0)

  verify ""ix"" forall (items) {
    (items, 1.0) == items.FirstOrNone
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void Refuses_AnOpaqueCallInsideAnIndexValue()
    {
        var r = Check(@"
module Test.Refuse

pure F(items: List<Decimal>, n: Integer): Option<Decimal>
{
  return items.get(Opaque(n))

  verify ""ix2"" forall (items) {
    (items, 1) == items.FirstOrNone
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void Accepts_ListLookup_NoRefusal()
    {
        var r = Check(@"
module Test.Accept

pure First(items: List<Integer>): Option<Integer>
{
  return items.get(0)

  verify ""ix accept"" forall (items) {
    (items) == items.FirstOrNone
  }
}
");
        Assert.Null(r);
    }

    // ----------------------------------------------------------------------
    // Decision-table walker: subject vars and per-row patterns/results.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_AnOpaqueCallInsideATableRowResult()
    {
        var r = Check(@"
module Test.Refuse

pure Fee(zip: String, x: Decimal, n: Decimal): Decimal
{
  return match (zip, zip) {
    (""90210"", _) => Opaque(x)
    (_, _) => 0.0
  }

  verify ""table"" forall (zip) {
    (zip, 0.0, 1.0) >= 0.0
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void Accepts_TableExpression_NoRefusal()
    {
        var r = Check(@"
module Test.Accept

pure Fee(zip: String): Decimal
{
  return match (zip, zip) {
    (""90210"", _) => 15.0
    (_, _) => 10.0
  }

  verify ""table accept"" forall (zip) {
    (zip) >= 0.0
  }
}
");
        Assert.Null(r);
    }

    // ----------------------------------------------------------------------
    // EmitStatement: union event payload refusal — needs the union itself.
    // ----------------------------------------------------------------------

    // ----------------------------------------------------------------------
    // Parsed walks for MatchExpr arms, IndexedFieldAssignment paths, and
    // IfExpr branches.
    // ----------------------------------------------------------------------

    [Fact]
    public void DirectWalk_RefusesAnOpaqueCallInAMatchSubject()
    {
        // Walks the MatchExpr subject branch — the first inspection in the
        // walker's MatchExpr handler.
        var r = Check("""
            module Test.AST

            pure F(n: Integer): Integer
            {
              return n

              verify "p" forall (n) where (match Opaque(n) { x => n }) == n {
                (n) == n
              }
            }
            """);
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void DirectWalk_RefusesAnOptionOrderingInAMatchArmPattern()
    {
        var r = Check("""
            module Test.AST

            pure F(n: Integer): Integer
            {
              return n

              verify "p" forall (n) where (match n { Some(n) > None => n }) == n {
                (n) == n
              }
            }
            """);
        Assert.NotNull(r);
        Assert.Equal(ProofRefusalPredicate.Kind.Operator, r!.RefusalKind);
        Assert.StartsWith("this tier cannot state `>` over an `Option`", r.Reason, System.StringComparison.Ordinal);
    }

    [Fact]
    public void DirectWalk_RefusesAnOpaqueCallInAMatchArmGuard()
    {
        var r = Check("""
            module Test.AST

            pure F(n: Integer): Integer
            {
              return n

              verify "p" forall (n) where (match n { x when Opaque(n) => n }) == n {
                (n) == n
              }
            }
            """);
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void DirectWalk_RefusesAnOpaqueCallInAMatchArmBody()
    {
        var r = Check("""
            module Test.AST

            pure F(n: Integer): Integer
            {
              return n

              verify "p" forall (n) where (match n { x => Opaque(n) }) == n {
                (n) == n
              }
            }
            """);
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void DirectWalk_AcceptsCleanMatchExpression()
    {
        // Match with no refusing parts — false branches of the arm checks.
        var r = Check("""
            module Test.AST

            pure F(n: Integer): Integer
            {
              return n

              verify "p" forall (n) where (match n { x => n }) == n {
                (n) == n
              }
            }
            """);
        Assert.Null(r);
    }

    [Fact]
    public void DirectWalk_RefusesAnOpaqueCallInAnIndexedFieldAssignment_Value()
    {
        // IndexedFieldAssignment with refusal in the Value.
        var r = Check("""
            module Test.AST

            shape Bag {
              Items: List<Integer>
            }

            pure F(b: Bag, n: Integer): Bag
            {
              return b with { Items[0]: Opaque(n) }

              verify "p" forall (b, n) {
                (b, n) == b
              }
            }
            """);
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void DirectWalk_RefusesAnOpaqueCallInAnIndexedFieldAssignment_Index()
    {
        var r = Check("""
            module Test.AST

            shape Bag {
              Items: List<Integer>
            }

            pure F(b: Bag, n: Integer): Bag
            {
              return b with { Items[Opaque(n)]: n }

              verify "p" forall (b, n) {
                (b, n) == b
              }
            }
            """);
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void DirectWalk_RefusesAnOpaqueCallInAnIfExpression_Condition()
    {
        var r = Check("""
            module Test.AST

            pure F(n: Integer): Integer
            {
              return n

              verify "p" forall (n) where (Opaque(n) ? n : n) == n {
                (n) == n
              }
            }
            """);
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void DirectWalk_RefusesAnOpaqueCallInAnIfExpression_ThenBranch()
    {
        var r = Check("""
            module Test.AST

            pure F(n: Integer): Integer
            {
              return n

              verify "p" forall (n) where (n > 0 ? Opaque(n) : n) == n {
                (n) == n
              }
            }
            """);
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void DirectWalk_RefusesAnOpaqueCallInAnIfExpression_ElseBranch()
    {
        var r = Check("""
            module Test.AST

            pure F(n: Integer): Integer
            {
              return n

              verify "p" forall (n) where (n > 0 ? n : Opaque(n)) == n {
                (n) == n
              }
            }
            """);
        AssertRefusedAtTheOpaqueCall(r);
    }

    [Fact]
    public void Refuses_AnOpaqueCallInAnEmittedUnionPayload()
    {
        // EmitStatement.Event is the entire union-variant call expression.
        // Its walker descends into the argument list via CallExpr → arg
        // walk. Test that a refusal inside an arg surfaces.
        var r = Check(@"
module Test.Refuse

union Computed {
  Done(Value: Decimal)
}

pure F(x: Decimal, n: Decimal): Decimal
{
  emit Computed.Done(Opaque(x))
  return x

  verify ""emit-arg"" forall (x) {
    (x, 1.0) == x
  }
}
");
        AssertRefusedAtTheOpaqueCall(r);
    }

    // ----------------------------------------------------------------------
    // Check-clause taint: extern reach the AST walk cannot see.
    // ----------------------------------------------------------------------

    [Fact]
    public void ExternReachableOnlyThroughCheckClause_RefusesAsExternTaint()
    {
        // The enclosing function's check clauses are walked by the predicate
        // (#499 — they are assumed by the encoder, so they must pass the same
        // gate), and the taint analyzer (body+check edges) backs the walk up
        // for any reach the AST cannot see. Either path must refuse as
        // ExternTaint, keeping the proof verdict consistent with docs'
        // `reachesExtern`.
        var crypto = TrulicParser.Parse("""
            extern module Lib.Crypto impl "Crypto.impl.cs"
            public extern Hash(data: Bytes): Bytes
            """);
        var app = TrulicParser.Parse("""
            module App.Core
            import Lib.Crypto

            error CoreError {
              BadDigest(Reason: String)
            }

            pure StoreDigest(d: Bytes): Bytes
              rejects CoreError
              check Hash(d) != Bytes.Empty rejects CoreError.BadDigest("empty hash")
            {
              return d

              verify "identity" forall (d) {
                (d) == d
              }
            }
            """);

        var hir = HirBinder.Bind(app, [app]);
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single();
        var proof = fn.Forall.Single();
        var taint = ExternTaintAnalyzer.Analyze(new[] { crypto, app });

        var refusal = ProofRefusalPredicate.Check(
            proof.Where, proof.Rows, fn, hir, taint);

        Assert.NotNull(refusal);
        Assert.Equal(ProofRefusalPredicate.Kind.ExternTaint, refusal!.RefusalKind);
        Assert.Equal("Lib.Crypto.Hash", refusal.ExternFqn);
        // The walk now sees the check clause's call directly (#499), so the
        // refusal names the offending call rather than the pass-1.5 fallback's
        // whole-function "through a check clause" wording.
        Assert.Contains("Hash", refusal.Reason);
        Assert.Contains("extern", refusal.Reason);
    }

    // ----------------------------------------------------------------------
    // Pattern positions: a binder, not a call (#979).
    // ----------------------------------------------------------------------

    /// <summary>
    /// One fixture for the pattern rows below: an imported extern named
    /// `Hash`, and a proofed function whose body is <paramref name="body"/>.
    /// The variant `Hash` shares the extern's spelling, so a walk that reads a
    /// pattern head as a call finds the extern through it.
    /// </summary>
    private static ProofRefusalPredicate.Refusal? CheckAgainstAnExternNamedHash(
        string variant, string body)
    {
        var crypto = TrulicParser.Parse("""
            extern module Lib.Crypto impl "Crypto.impl.cs"
            public extern Hash(n: Integer): Integer
            """);
        var app = TrulicParser.Parse($$"""
            module App.Core
            import Lib.Crypto

            union Signal {
              Idle
              {{variant}}(Amount: Integer)
            }

            pure Read(s: Signal, n: Integer): Integer
            {
              {{body}}

              verify "identity" forall (n) {
                (Signal.Idle, n) == n
              }
            }
            """);

        var hir = HirBinder.Bind(app, [app]);
        var fn = hir.DeclarationsOf<BoundFunctionDecl>().Single();
        var proof = fn.Forall.Single();
        var taint = ExternTaintAnalyzer.Analyze(new[] { crypto, app });

        // The taint analyzer and this predicate answer the same question, so
        // the row also pins that they agree — a refusal the analyzer's own
        // `reachesExtern` contradicts is the defect, not just a strict verdict.
        Assert.Equal(
            body.Contains("=> Hash(", StringComparison.Ordinal),
            taint.ReachesExtern("App.Core.Read"));

        return ProofRefusalPredicate.Check(
            proof.Where, proof.Rows, fn, hir, taint);
    }

    /// <summary>
    /// A pattern head that shares an imported extern's spelling is a BINDER.
    /// It destructures the subject's variant, and the emitted switch crosses
    /// no boundary, so the proof has nothing it cannot see through. This walk
    /// must read a pattern the way the call graph and the taint analyzer do,
    /// or the refusal contradicts the `reachesExtern` the docs publish (#979).
    /// Both pattern positions ride one walk, so both are pinned.
    /// </summary>
    [Theory]
    [InlineData("match arm", """
        return match s {
          Hash(a) => a
          Idle => n
        };
        """)]
    [InlineData("table row", """
        return match (s, s) {
          (Hash(a), _) => a
          (_, _) => n
        };
        """)]
    public void AnExternSpelledInAPatternHead_DoesNotRefuseTheProof(
        string position, string body)
    {
        var refusal = CheckAgainstAnExternNamedHash("Hash", body);

        Assert.True(refusal?.RefusalKind != ProofRefusalPredicate.Kind.ExternTaint,
            $"A `{position}` pattern head is a binder, so the proof owes no extern-taint "
            + "refusal. Reported: " + refusal?.Reason);
    }

    /// <summary>
    /// The fire case. An arm BODY is evaluated code, so the same spelling
    /// there is a call and the proof still refuses. Without this the two rows
    /// above could pass by reading nothing at all.
    /// </summary>
    [Fact]
    public void AnExternCalledFromAMatchArmBody_StillRefusesTheProof()
    {
        var refusal = CheckAgainstAnExternNamedHash("Ready", """
            return match s {
              Ready(a) => a
              Idle => Hash(n)
            };
            """);

        Assert.NotNull(refusal);
        Assert.Equal(ProofRefusalPredicate.Kind.ExternTaint, refusal!.RefusalKind);
        Assert.Equal("Lib.Crypto.Hash", refusal.ExternFqn);
    }
    // ----------------------------------------------------------------------
    // A rounded division over a map entry's field (#1144 review). The
    // predicate reads the operand's base through the owner's bound-type
    // fallback, so the exact whole-number form is the floor it accepts and
    // every other form refuses for its own reason.
    // ----------------------------------------------------------------------

    private static string MapDivision(string type, string division) => $$"""
module Test.MapDivision

pure Thirds(m: Map<String, {{type}}>): Rational
{
  return m.sum(kv => {{division}})

  verify "a third of nine" { (Map<String, {{type}}> { "a": 9 }) == 3 }
  verify "the sum of thirds is not negative" forall (m) {
    (m) >= 0
  }
}
""";

    [Theory]
    [InlineData("Integer", "kv.Value / 3 rounded Floor to 0", null)]
    [InlineData("Integer", "kv.Value / 3 rounded HalfUp to 0", null)]
    [InlineData("Decimal", "kv.Value / 3 rounded Floor to 0", null)]
    public void ARoundedDivisionOverAnEntryField_IsJudgedByItsOperandType(
        string type, string division, string? reason)
    {
        var source = MapDivision(type, division);
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code} {d.Message}"));
        var actual = Check(source)?.Reason;
        Assert.True(actual == reason, $"The refusal is now: {actual ?? "(none)"}");
    }
}
