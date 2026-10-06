using System.Linq;
using Trulic.Compiler.Analysis;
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
    public void Refuses_CallToExtern_AsExternTaint()
    {
        // An extern has no body the encoder can walk; reaching one is a
        // permanent extern-taint refusal (TRULIC3013 downstream), distinct
        // from a widenable operator refusal — and the message names it.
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
        Assert.Equal(ProofRefusalPredicate.Kind.ExternTaint, r!.RefusalKind);
        Assert.Contains("extern", r.Reason);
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
  proof ""mixed blockers"" forall (n) {
    (n) == n
  }
{
  let half = n / 2.0;
  let h = Hash(1);
  return half;
}
");
        Assert.NotNull(r);
        Assert.Equal(ProofRefusalPredicate.Kind.ExternTaint, r!.RefusalKind);
        Assert.Contains("extern", r.Reason);
    }

    // ----------------------------------------------------------------------
    // AST-shape coverage: many wrapper nodes need their refusal path
    // traversed even when they cannot themselves refuse the proof. Each of
    // these cases proves that a refusing leaf (a `rounded` or unresolved
    // call) reachable through the wrapper still triggers a refusal.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_RoundedHiddenInWithExpression()
    {
        // `with { ... }` is a wrapper around an inner expression; the
        // walker must descend into both the base and each assignment value.
        var r = Check(@"
module Test.Refuse

shape Cart { Total: Decimal, Count: Integer }

pure Bump(c: Cart, n: Decimal): Cart
  proof ""bump preserves count"" forall (c) {
    (c, 1.0) == c
  }
{
  return c with {
    Total: c.Total / n rounded HalfUp to 2,
  };
}
");
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    [Fact]
    public void Refuses_RoundedHiddenInConstruct()
    {
        // `Shape { field: rounded… }` is a ConstructExpr; walker must
        // recurse into the field assignments.
        var r = Check(@"
module Test.Refuse

shape Cart { Total: Decimal }

pure Build(x: Decimal, n: Decimal): Cart
  proof ""build identity"" forall (x) {
    (x, 1.0) == Cart { Total: x }
  }
{
  return Cart { Total: x / n rounded HalfUp to 2 };
}
");
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    [Fact]
    public void Refuses_RoundedInsideIfExpressionThenBranch()
    {
        var r = Check(@"
module Test.Refuse

pure Pick(x: Decimal, n: Decimal, flag: Boolean): Decimal
  proof ""pick"" forall (x) {
    (x, 1.0, true) == x
  }
{
  if (flag) { return x / n rounded HalfUp to 2; } else { return x; }
}
");
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    [Fact]
    public void Refuses_RoundedInsideListLiteral()
    {
        var r = Check(@"
module Test.Refuse

pure Tally(x: Decimal, n: Decimal): List<Decimal>
  proof ""tally"" forall (x) {
    (x, 1.0) == [x]
  }
{
  return [x / n rounded HalfUp to 2];
}
");
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    [Fact]
    public void Refuses_RoundedInsideLambdaBody()
    {
        // A lambda's body is walked; a refusing op inside it must surface.
        var r = Check(@"
module Test.Refuse

pure Apply(xs: List<Decimal>, n: Decimal): List<Decimal>
  proof ""apply"" forall (xs) {
    (xs, 1.0) == xs
  }
{
  return xs.map(x => x / n rounded HalfUp to 2);
}
");
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    [Fact]
    public void Refuses_RoundedInsideMemberAccessObject()
    {
        // Member access wraps the inner expression. A refusing op upstream
        // of the field-name read must still trigger the refusal.
        var r = Check(@"
module Test.Refuse

shape Cart { Total: Decimal }

pure F(c: Cart, n: Decimal): Decimal
  proof ""member"" forall (c) {
    (c, 1.0) == c.Total
  }
{
  return (c with { Total: c.Total / n rounded HalfUp to 2 }).Total;
}
");
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    [Fact]
    public void Refuses_RoundedInsideUnaryNegation()
    {
        var r = Check(@"
module Test.Refuse

pure F(x: Decimal, n: Decimal): Decimal
  proof ""negate"" forall (x) {
    (x, 1.0) == 0.0 - x
  }
{
  return -(x / n rounded HalfUp to 2);
}
");
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    [Fact]
    public void Refuses_RoundedInsideCallArgument()
    {
        var r = Check(@"
module Test.Refuse

pure Identity(d: Decimal): Decimal { return d; }

pure F(x: Decimal, n: Decimal): Decimal
  proof ""thread"" forall (x) {
    (x, 1.0) == x
  }
{
  return Identity(x / n rounded HalfUp to 2);
}
");
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    // ----------------------------------------------------------------------
    // Statement-form walks: refusal must surface from let/return/if/reject
    // statements inside the enclosing function body.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_DivisionInLetBinding()
    {
        var r = Check(@"
module Test.Refuse

pure F(x: Decimal, n: Decimal): Decimal
  proof ""let-bound"" forall (x) {
    (x, 2.0) == x
  }
{
  let half = x / n;
  return half;
}
");
        Assert.NotNull(r);
        Assert.Contains("/", r!.Reason);
    }

    [Fact]
    public void Refuses_DivisionInIfStatementCondition()
    {
        // Walker recurses into the if-condition itself; a refusing op
        // hidden there must surface.
        var r = Check(@"
module Test.Refuse

pure F(x: Decimal, n: Decimal): Decimal
  proof ""hidden in cond"" forall (x) {
    (x, 2.0) == x
  }
{
  if (x / n > 0.0) { return x; } else { return x; }
}
");
        Assert.NotNull(r);
        Assert.Contains("/", r!.Reason);
    }

    [Fact]
    public void Refuses_DivisionInIfStatementElseBlock()
    {
        var r = Check(@"
module Test.Refuse

pure F(x: Decimal, n: Decimal): Decimal
  proof ""hidden in else"" forall (x) {
    (x, 2.0) == x
  }
{
  if (x > 0.0) { return x; } else { return x / n; }
}
");
        Assert.NotNull(r);
        Assert.Contains("/", r!.Reason);
    }

    [Fact]
    public void Refuses_RoundedInRejectStatementError()
    {
        // RejectStatement carries an Error expression that the walker
        // descends into.
        var r = Check(@"
module Test.Refuse

union F_Error { Bad(Detail: Decimal) }

pure F(x: Decimal, n: Decimal): Decimal
  rejects F_Error
  proof ""reject path"" forall (x) where x >= 0.0 {
    (x, 1.0) >= 0.0
  }
{
  if (x < 0.0) {
    reject F_Error.Bad(x / n rounded HalfUp to 2);
  }
  return x;
}
");
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    // ----------------------------------------------------------------------
    // Where-clause walking
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_RoundedInWhereClause()
    {
        // The proof's `where` clause is walked first; refusal there short-
        // circuits before the assertions are visited.
        var r = Check(@"
module Test.Refuse

pure F(x: Decimal, n: Decimal): Decimal
  proof ""where rounded"" forall (x) where x == x / n rounded HalfUp to 2 {
    (x, 1.0) == x
  }
{
  return x;
}
");
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    // ----------------------------------------------------------------------
    // The walker's `rejects` (expectation) branch — refusal hits via the
    // assertion's RejectsValue.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_RoundedInRejectsExpectation()
    {
        var r = Check(@"
module Test.Refuse

union F_Error { Bad(D: Decimal) }

pure F(x: Decimal, n: Decimal): Decimal
  rejects F_Error
  proof ""rejects exp"" forall (x) {
    (x, 1.0) rejects F_Error.Bad(x / n rounded HalfUp to 2)
  }
{
  return x;
}
");
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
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
  proof ""identity"" forall (n) {
    (n) == n
  }
{
  return n;
}
");
        Assert.Null(r);
    }

    // ----------------------------------------------------------------------
    // The `/ by literal 1` short-circuit must still propagate a refusal
    // hidden in the left operand.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_RoundedHiddenInsideDivisionByOne()
    {
        var r = Check(@"
module Test.Refuse

pure F(x: Decimal, n: Decimal): Decimal
  proof ""nested"" forall (x) {
    (x, 1.0) == x
  }
{
  return (x / n rounded HalfUp to 2) / 1.0;
}
");
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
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
  proof ""div by 1.00"" forall (x) {
    (x) == x
  }
{
  return x / 1.00;
}
");
        Assert.Null(r);
    }

    // ----------------------------------------------------------------------
    // Negative: `1.5` looks like `1.<digits>` but isn't exact-one, so the
    // branch that returns false for non-zero digits after the dot must fire.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_DivisionBy_1_5_LiteralNotOne()
    {
        var r = Check(@"
module Test.Refuse

pure F(x: Decimal): Decimal
  proof ""div by 1.5"" forall (x) {
    (x) == x
  }
{
  return x / 1.5;
}
");
        Assert.NotNull(r);
        Assert.Contains("/", r!.Reason);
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
  proof ""member access"" forall (c) {
    (c) == c.Total
  }
{
  return c.Total;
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
  proof ""bump"" forall (c) {
    (c, 0.0) == c
  }
{
  return c with { Total: c.Total + n };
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
  proof ""build"" forall (n) {
    (n) == Box { Value: n }
  }
{
  return Box { Value: n };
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
  proof ""wrap"" forall (n) {
    (n) == Some(n)
  }
{
  return Some(n);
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
  proof ""tally"" forall (n) {
    (n) == [n]
  }
{
  return [n];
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
  proof ""clamp"" forall (x) {
    (x) >= 0
  }
{
  if (x < 0) { return 0; } else { return x; }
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
  proof ""twice"" forall (n) {
    (n) == n + n
  }
{
  let t = n + n;
  return t;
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

pure Helper(n: Integer): Integer { return n + 1; }

pure Outer(n: Integer): Integer
  proof ""outer"" forall (n) {
    (n) >= n
  }
{
  return Helper(n);
}
");
        Assert.Null(r);
    }

    // ----------------------------------------------------------------------
    // Refusal sourced from less-frequently-walked AST shapes.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_DivisionInsideMatchSubjectViaLet()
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
  proof ""subject"" forall (x) {
    (x, 1.0, Choice.Yes) == x
  }
{
  let y = x / n;
  return match c {
    Choice.Yes => y
    Choice.No => y
  };
}
");
        Assert.NotNull(r);
        Assert.Contains("/", r!.Reason);
    }

    [Fact]
    public void Refuses_DivisionInsideSomeWrapper()
    {
        var r = Check(@"
module Test.Refuse

pure F(x: Decimal, n: Decimal): Option<Decimal>
  proof ""some-wrap"" forall (x) {
    (x, 1.0) == Some(x)
  }
{
  return Some(x / n);
}
");
        Assert.NotNull(r);
        Assert.Contains("/", r!.Reason);
    }

    [Fact]
    public void Refuses_DivisionInsideListElement()
    {
        var r = Check(@"
module Test.Refuse

pure F(x: Decimal, n: Decimal): List<Decimal>
  proof ""list"" forall (x) {
    (x, 1.0) == [x]
  }
{
  return [x / n];
}
");
        Assert.NotNull(r);
        Assert.Contains("/", r!.Reason);
    }

    [Fact]
    public void Refuses_DivisionInsideIfExpression_ElseBranch()
    {
        var r = Check(@"
module Test.Refuse

pure F(x: Decimal, n: Decimal, flag: Boolean): Decimal
  proof ""if-else"" forall (x) {
    (x, 1.0, true) == x
  }
{
  if (flag) { return x; } else { return x / n; }
}
");
        Assert.NotNull(r);
        Assert.Contains("/", r!.Reason);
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
  proof ""qualified"" forall (n) {
    (n) == n
  }
{
  return Other.Hash(n);
}
");
        Assert.NotNull(r);
        Assert.Contains("not visible", r!.Reason);
    }

    // ----------------------------------------------------------------------
    // IndexExpr: list indexing in the function body must be walked.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_DivisionInsideIndexCollection()
    {
        // The collection sub-expression of an IndexExpr is walked.
        var r = Check(@"
module Test.Refuse

pure F(items: List<Decimal>, n: Decimal): Decimal
  proof ""ix"" forall (items) {
    (items, 1.0) == items.first()
  }
{
  return [items.first() / n][0];
}
");
        Assert.NotNull(r);
        Assert.Contains("/", r!.Reason);
    }

    [Fact]
    public void Refuses_DivisionInsideIndexValue()
    {
        var r = Check(@"
module Test.Refuse

pure F(items: List<Decimal>, n: Integer): Decimal
  proof ""ix2"" forall (items) {
    (items, 1) == items.first()
  }
{
  return items[n / 0];
}
");
        Assert.NotNull(r);
        Assert.Contains("/", r!.Reason);
    }

    // ----------------------------------------------------------------------
    // Accept-case for the IndexExpr walker (no refusal in collection/index).
    // ----------------------------------------------------------------------

    [Fact]
    public void Accepts_IndexExpression_NoRefusal()
    {
        var r = Check(@"
module Test.Accept

pure First(items: List<Integer>): Integer
  proof ""ix accept"" forall (items) {
    (items) == items.first()
  }
{
  return items[0];
}
");
        Assert.Null(r);
    }

    // ----------------------------------------------------------------------
    // Decision-table walker: subject vars and per-row patterns/results.
    // ----------------------------------------------------------------------

    [Fact]
    public void Refuses_DivisionInsideTableRowResult()
    {
        var r = Check(@"
module Test.Refuse

pure Fee(zip: String, x: Decimal, n: Decimal): Decimal
  proof ""table"" forall (zip) {
    (zip, 0.0, 1.0) >= 0.0
  }
{
  return table (zip) {
    (""90210"") => x / n
    (_) => 0.0
  };
}
");
        Assert.NotNull(r);
        Assert.Contains("/", r!.Reason);
    }

    [Fact]
    public void Accepts_TableExpression_NoRefusal()
    {
        var r = Check(@"
module Test.Accept

pure Fee(zip: String): Decimal
  proof ""table accept"" forall (zip) {
    (zip) >= 0.0
  }
{
  return table (zip) {
    (""90210"") => 15.0
    (_) => 10.0
  };
}
");
        Assert.Null(r);
    }

    // ----------------------------------------------------------------------
    // EmitStatement: union event payload refusal — needs the union itself.
    // ----------------------------------------------------------------------

    // ----------------------------------------------------------------------
    // Direct-AST walks for shapes that the parser doesn't easily expose
    // inside a proof body: MatchExpr arms, IndexedFieldAssignment paths,
    // IfExpr branches. These directly construct the walker's input.
    // ----------------------------------------------------------------------

    private static readonly SourceLocation Loc = new(1, 1);

    private static (ProofBlock Proof, FunctionDecl Fn, ModuleDecl Module) MinimalProof(
        AstNode? where, IReadOnlyList<VerifyAssertion>? assertions = null)
    {
        var param = new ParamDecl("n",
            new TypeRef("Integer", System.Array.Empty<TypeRef>(), Loc),
            System.Array.Empty<TagApplication>(), Loc);
        var n = new IdentifierExpr("n", Loc);
        var body = new Block(System.Array.Empty<AstNode>(), n, Loc);
        var fn = new FunctionDecl(
            Kind: FunctionKind.Pure,
            Name: "F",
            Params: new[] { param },
            ReturnType: new TypeRef("Integer", System.Array.Empty<TypeRef>(), Loc),
            Rejects: null,
            Capabilities: System.Array.Empty<string>(),
            Checks: System.Array.Empty<CheckClause>(),
            VerifyBlocks: System.Array.Empty<VerifyBlock>(),
            Body: body,
            Doc: null,
            Fulfills: System.Array.Empty<string>(),
            Location: Loc);

        var asn = assertions ?? new[]
        {
            new VerifyAssertion(new AstNode[] { n },
                new VerifyExpectation(n, null, null, null, null, Loc) { ComparisonOp = "==" },
                Loc),
        };
        var proof = new ProofBlock("p", new[] { new ForallBinding("n", null, Loc) },
            where, asn, System.Array.Empty<string>(), Loc);
        fn = fn with { ProofBlocks = new[] { proof } };
        var module = new ModuleDecl("T.AST", System.Array.Empty<ImportDecl>(),
            new AstNode[] { fn }, null, Loc);
        return (proof, fn, module);
    }

    private static RoundedDivisionExpr Rounded() => new RoundedDivisionExpr(
        new IdentifierExpr("n", Loc),
        new LiteralExpr(LiteralKind.Integer, "1", Loc),
        "HalfUp", 2, Loc);

    [Fact]
    public void DirectWalk_RefusesRoundedHiddenInMatchSubject()
    {
        // Walks the MatchExpr subject branch — the first inspection in the
        // walker's MatchExpr handler.
        var match = new MatchExpr(
            Subject: Rounded(),
            Arms: new[]
            {
                new MatchArm(new IdentifierExpr("x", Loc), null,
                    new IdentifierExpr("n", Loc), Loc),
            },
            Location: Loc);

        var (proof, fn, module) = MinimalProof(where: match);
        var r = ProofRefusalPredicate.Check(proof.Where, proof.Assertions, fn, module);
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    [Fact]
    public void DirectWalk_RefusesRoundedInMatchArmPattern()
    {
        var match = new MatchExpr(
            Subject: new IdentifierExpr("n", Loc),
            Arms: new[]
            {
                new MatchArm(Rounded(), null,
                    new IdentifierExpr("n", Loc), Loc),
            },
            Location: Loc);

        var (proof, fn, module) = MinimalProof(where: match);
        var r = ProofRefusalPredicate.Check(proof.Where, proof.Assertions, fn, module);
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    [Fact]
    public void DirectWalk_RefusesRoundedInMatchArmGuard()
    {
        var match = new MatchExpr(
            Subject: new IdentifierExpr("n", Loc),
            Arms: new[]
            {
                new MatchArm(new IdentifierExpr("x", Loc), Rounded(),
                    new IdentifierExpr("n", Loc), Loc),
            },
            Location: Loc);

        var (proof, fn, module) = MinimalProof(where: match);
        var r = ProofRefusalPredicate.Check(proof.Where, proof.Assertions, fn, module);
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    [Fact]
    public void DirectWalk_RefusesRoundedInMatchArmBody()
    {
        var match = new MatchExpr(
            Subject: new IdentifierExpr("n", Loc),
            Arms: new[]
            {
                new MatchArm(new IdentifierExpr("x", Loc), null, Rounded(), Loc),
            },
            Location: Loc);

        var (proof, fn, module) = MinimalProof(where: match);
        var r = ProofRefusalPredicate.Check(proof.Where, proof.Assertions, fn, module);
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    [Fact]
    public void DirectWalk_AcceptsCleanMatchExpression()
    {
        // Match with no refusing parts — false branches of the arm checks.
        var match = new MatchExpr(
            Subject: new IdentifierExpr("n", Loc),
            Arms: new[]
            {
                new MatchArm(new IdentifierExpr("x", Loc), null,
                    new IdentifierExpr("n", Loc), Loc),
            },
            Location: Loc);

        var (proof, fn, module) = MinimalProof(where: match);
        Assert.Null(ProofRefusalPredicate.Check(proof.Where, proof.Assertions, fn, module));
    }

    [Fact]
    public void DirectWalk_RefusesRoundedInIndexedFieldAssignment_Value()
    {
        // IndexedFieldAssignment with refusal in the Value.
        var seg = new PathSegment("Items", null, Loc);
        var ifa = new IndexedFieldAssignment(new[] { seg }, Rounded(), Loc);

        var (proof, fn, module) = MinimalProof(where: ifa);
        var r = ProofRefusalPredicate.Check(proof.Where, proof.Assertions, fn, module);
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    [Fact]
    public void DirectWalk_RefusesRoundedInIndexedFieldAssignment_Index()
    {
        var seg = new PathSegment("Items", Rounded(), Loc);
        var ifa = new IndexedFieldAssignment(
            new[] { seg },
            new IdentifierExpr("n", Loc), Loc);

        var (proof, fn, module) = MinimalProof(where: ifa);
        var r = ProofRefusalPredicate.Check(proof.Where, proof.Assertions, fn, module);
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    [Fact]
    public void DirectWalk_RefusesRoundedInIfExpression_Condition()
    {
        var ife = new IfExpr(Rounded(), new IdentifierExpr("n", Loc),
            new IdentifierExpr("n", Loc), Loc);
        var (proof, fn, module) = MinimalProof(where: ife);
        var r = ProofRefusalPredicate.Check(proof.Where, proof.Assertions, fn, module);
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    [Fact]
    public void DirectWalk_RefusesRoundedInIfExpression_ThenBranch()
    {
        var ife = new IfExpr(new IdentifierExpr("n", Loc), Rounded(),
            new IdentifierExpr("n", Loc), Loc);
        var (proof, fn, module) = MinimalProof(where: ife);
        var r = ProofRefusalPredicate.Check(proof.Where, proof.Assertions, fn, module);
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    [Fact]
    public void DirectWalk_RefusesRoundedInIfExpression_ElseBranch()
    {
        var ife = new IfExpr(new IdentifierExpr("n", Loc),
            new IdentifierExpr("n", Loc), Rounded(), Loc);
        var (proof, fn, module) = MinimalProof(where: ife);
        var r = ProofRefusalPredicate.Check(proof.Where, proof.Assertions, fn, module);
        Assert.NotNull(r);
        Assert.Contains("rounded", r!.Reason);
    }

    [Fact]
    public void Refuses_RoundedInEmittedUnionPayload()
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
  proof ""emit-arg"" forall (x) {
    (x, 1.0) == x
  }
{
  emit Computed.Done(x / n);
  return x;
}
");
        // Either:
        //   a) the walker catches `/` inside the Computed.Done call arg, OR
        //   b) the walker treats Computed.Done as an out-of-module ref (the
        //      union variant isn't a FunctionDecl) and refuses on visibility.
        // Both cover the EmitStatement → WalkExpression branch, so we
        // accept either reason text.
        Assert.NotNull(r);
        Assert.True(r!.Reason.Contains('/') || r.Reason.Contains("not visible"),
            $"unexpected reason: {r.Reason}");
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
              proof "identity" forall (d) {
                (d) == d
              }
            {
              return d;
            }
            """);

        var fn = app.Declarations.OfType<FunctionDecl>().Single();
        var proof = fn.ProofBlocks.Single();
        var taint = ExternTaintAnalyzer.Analyze(new[] { crypto, app });

        var refusal = ProofRefusalPredicate.Check(
            proof.Where, proof.Assertions, fn, app, ModuleAnalysis.Build(app), taint);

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
              proof "identity" forall (n) {
                (Signal.Idle, n) == n
              }
            {
              {{body}}
            }
            """);

        var fn = app.Declarations.OfType<FunctionDecl>().Single();
        var proof = fn.ProofBlocks.Single();
        var taint = ExternTaintAnalyzer.Analyze(new[] { crypto, app });

        // The taint analyzer and this predicate answer the same question, so
        // the row also pins that they agree — a refusal the analyzer's own
        // `reachesExtern` contradicts is the defect, not just a strict verdict.
        Assert.Equal(
            body.Contains("=> Hash(", StringComparison.Ordinal),
            taint.ReachesExtern("App.Core.Read"));

        return ProofRefusalPredicate.Check(
            proof.Where, proof.Assertions, fn, app, ModuleAnalysis.Build(app), taint);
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
        return table (s) {
          (Hash(a)) => a
          (_) => n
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

pure Thirds(m: Map<String, {{type}}>): {{type}}
  verify "a third of nine" { (Map<String, {{type}}> { "a": 9 }) == 3 }
  proof "the sum of thirds is not negative" forall (m) {
    (m) >= 0
  }
{
  return m.sum(kv => {{division}});
}
""";

    [Theory]
    [InlineData("Integer", "kv.Value / 3 rounded Floor to 0", null)]
    [InlineData("Integer", "kv.Value / 3 rounded HalfUp to 0",
        "`rounded HalfUp to 0` over `Integer` is not encoded. Z3's `Int` theory carries the FLOOR division, "
        + "so `rounded Floor to 0` is the spelling this tier discharges")]
    [InlineData("Decimal", "kv.Value / 3 rounded Floor to 0",
        "`rounded Floor to 0` over `Decimal` is not exact under the Decimal→Real encoding")]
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
