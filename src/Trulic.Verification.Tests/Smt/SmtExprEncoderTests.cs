using System.Collections.Generic;
using Trulic.Verification.Smt.Ir;
using Status = Microsoft.Z3.Status;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Direct coverage for <see cref="SmtExprEncoder"/>. The module-VC
/// claim families exercise it through real Trulic source, but each
/// arithmetic / boolean / unary / member-access form has its own
/// dispatch arm — easier to assert each one closes its own SAT/UNSAT
/// question than to engineer fixtures that route through every branch.
/// </summary>
public class SmtExprEncoderTests
{
    private static SourceLocation Loc => new(1, 1);
    private static BoundLiteral Lit(LiteralKind kind, string raw) => new(Synthesis.NoSyntax, null, kind, raw) { Synthesized = true, SynthesizedAt = Loc };
    private static BoundLiteral Int(int n) => Lit(LiteralKind.Integer, n.ToString(System.Globalization.CultureInfo.InvariantCulture));
    private static BoundLiteral Dec(string raw) => Lit(LiteralKind.Decimal, raw);
    private static BoundLiteral Bool(bool b) => Lit(LiteralKind.Boolean, b ? "true" : "false");
    private static BoundLiteral Str(string raw) => Lit(LiteralKind.String, raw);
    private static BoundUnresolvedReference Id(string n) => new(Synthesis.NoSyntax, null, n) { Synthesized = true, SynthesizedAt = Loc };
    private static BoundBinary Bin(BoundExpr left, string op, BoundExpr right) => new(Synthesis.NoSyntax, null, left, op, right) { Synthesized = true, SynthesizedAt = Loc };
    private static BoundUnary Un(string op, BoundExpr operand) => new(Synthesis.NoSyntax, null, op, operand) { Synthesized = true, SynthesizedAt = Loc };
    private static BoundMemberAccess Member(BoundExpr obj, string member) => new(Synthesis.NoSyntax, null, obj, member, null) { Synthesized = true, SynthesizedAt = Loc };
    private static BoundPath Path(params string[] parts) => new(Synthesis.NoSyntax, null, [.. parts], null, null) { Synthesized = true, SynthesizedAt = Loc };
    private static BoundCall Call(BoundExpr callee, params BoundExpr[] args) => new(Synthesis.NoSyntax, null, callee, [.. args], null, null, null) { Synthesized = true, SynthesizedAt = Loc };
    private static BoundConditional If(BoundExpr condition, BoundExpr thenExpr, BoundExpr elseExpr) => new(Synthesis.NoSyntax, null, condition, thenExpr, elseExpr) { Synthesized = true, SynthesizedAt = Loc };

    private static Context NewContext() =>
        new(new Dictionary<string, string> { ["model"] = "true" });

    private static void AssertSat(BoolExpr e, Solver s)
    {
        s.Reset();
        s.Assert(e);
        Assert.Equal(Status.SATISFIABLE, s.Check());
    }

    private static void AssertUnsat(BoolExpr e, Solver s)
    {
        s.Reset();
        s.Assert(e);
        Assert.Equal(Status.UNSATISFIABLE, s.Check());
    }

    [Fact]
    public void Literal_Integer_Decimal_Boolean()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        using var s = ctx.MkSolver();
        // 1 + 2 == 3
        var lhs = Bin(Int(1), "+", Int(2));
        var rhs = Int(3);
        var eq = Bin(lhs, "==", rhs);
        AssertSat(enc.EncodeBool(eq, new Dictionary<string, Expr>()), s);
    }

    [Fact]
    public void Boolean_Literal_True_And_False()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        var t = enc.Encode(Bool(true), new Dictionary<string, Expr>());
        var f = enc.Encode(Bool(false), new Dictionary<string, Expr>());
        Assert.IsAssignableFrom<BoolExpr>(t);
        Assert.IsAssignableFrom<BoolExpr>(f);
    }

    [Fact]
    public void Binary_Subtraction_Multiplication()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        using var s = ctx.MkSolver();
        // 5 - 2 == 3
        var sub = Bin(Int(5), "-", Int(2));
        var mul = Bin(Int(3), "*", Int(1));
        var eq = Bin(sub, "==", mul);
        AssertSat(enc.EncodeBool(eq, new Dictionary<string, Expr>()), s);
    }

    [Fact]
    public void Binary_DivisionByOne_IntegerLiftedToReal()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        var lhs = Bin(Int(7), "/", Int(1));
        var encoded = enc.Encode(lhs, new Dictionary<string, Expr>());
        // The day-1 short-circuit lifts Int → Real on `/ 1`.
        Assert.IsAssignableFrom<RealExpr>(encoded);
    }

    [Fact]
    public void Binary_DivisionByDecimalOne_StaysReal()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        var lhs = Bin(Dec("3.0"), "/", Dec("1.0"));
        var encoded = enc.Encode(lhs, new Dictionary<string, Expr>());
        Assert.IsAssignableFrom<RealExpr>(encoded);
    }

    [Fact]
    public void Binary_DivisionByNonOne_IsExactRational()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        var expr = Bin(Int(10), "/", Int(2));
        var result = enc.Encode(expr, new Dictionary<string, Expr>());
        Assert.Equal("5", result.Simplify().ToString());
        Assert.Equal("Rational", enc.BaseTypeOf(result));
    }

    [Fact]
    public void Binary_NotEqual_LessThan_LessEqual_GreaterThan_GreaterEqual()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        using var s = ctx.MkSolver();
        var ne = Bin(Int(1), "!=", Int(2));
        var lt = Bin(Int(1), "<", Int(2));
        var le = Bin(Int(2), "<=", Int(2));
        var gt = Bin(Int(3), ">", Int(2));
        var ge = Bin(Int(2), ">=", Int(2));
        var all = Bin(
            Bin(ne, "&&", lt), "&&",
            Bin(le, "&&", Bin(gt, "&&", ge)));
        AssertSat(enc.EncodeBool(all, new Dictionary<string, Expr>()), s);
    }

    [Fact]
    public void Binary_OrAlternation_AndConjunction()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        using var s = ctx.MkSolver();
        // (true || false) && (false || true)
        var left = Bin(Bool(true), "||", Bool(false));
        var right = Bin(Bool(false), "||", Bool(true));
        var combined = Bin(left, "&&", right);
        AssertSat(enc.EncodeBool(combined, new Dictionary<string, Expr>()), s);
    }

    [Fact]
    public void Unary_Negation_Not_NotKeyword()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        using var s = ctx.MkSolver();
        // -3 < 0 && !(false) && not (false)
        var neg = Bin(
            Un("-", Int(3)), "<", Int(0));
        var notExpr = Un("!", Bool(false));
        var notKw = Un("not", Bool(false));
        var combined = Bin(neg, "&&",
            Bin(notExpr, "&&", notKw));
        AssertSat(enc.EncodeBool(combined, new Dictionary<string, Expr>()), s);
    }

    [Fact]
    public void Unary_Unknown_ThrowsEncoderUnknown()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        var expr = Un("?", Int(1));
        var error = Assert.Throws<EncoderUnknownException>(
            () => enc.Encode(expr, new Dictionary<string, Expr>()));
        Assert.Equal("unary operator `?` is not encoded", error.Message);
    }

    [Fact]
    public void Binary_UnknownOperator_ThrowsEncoderUnknown()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        var expr = Bin(Int(1), "&", Int(2));
        var error = Assert.Throws<EncoderUnknownException>(
            () => enc.Encode(expr, new Dictionary<string, Expr>()));
        Assert.Equal("binary operator `&` is not encoded", error.Message);
    }

    [Fact]
    public void Identifier_Unbound_ThrowsEncoderUnknown()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        var error = Assert.Throws<EncoderUnknownException>(
            () => enc.Encode(Id("ghost"), new Dictionary<string, Expr>()));
        Assert.Equal("identifier `ghost` is not bound", error.Message);
    }

    [Fact]
    public void UnsupportedExpressionForm_ThrowsTheAuditedMessage()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);

        var error = Assert.Throws<EncoderUnknownException>(
            () => enc.Encode(new BoundNone(TrulicParser.ParseExpression("None").Node, null), new Dictionary<string, Expr>()));

        Assert.Equal(
            "expression form `NoneExpr` is not encoded by the SMT expression encoder",
            error.Message);
    }

    /// <summary>
    /// An unencodable call names the CALLEE. Every unencodable call is a
    /// `CallExpr`, so the form name alone answered for a collection gap, a map
    /// gap and a string gap with one sentence, and a census over these messages
    /// could not separate them (#897).
    /// </summary>
    /// <remarks>
    /// Both spellings answer alike. A member-access receiver
    /// (`xs.fold(seed)`) and a bare-identifier receiver
    /// (`Codes.containsKey(k)`, which parses as a qualified target) are one
    /// construct, and a reading of one of them answers for half the calls an
    /// author writes.
    /// </remarks>
    [Theory]
    [InlineData("member access receiver", "fold")]
    [InlineData("qualified receiver", "containsKey")]
    [InlineData("plain identifier", "Helper")]
    public void AnUnencodableCall_NamesItsCallee(string spelling, string callee)
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        BoundExpr target = spelling switch
        {
            "member access receiver" => Member(Id("xs"), callee),
            "qualified receiver" => Path("Codes", callee),
            _ => Id(callee),
        };

        var error = Assert.Throws<EncoderUnknownException>(
            () => enc.Encode(Call(target, Int(1)), new Dictionary<string, Expr>()));

        Assert.Equal(
            $"call to `{callee}` is not encoded by the SMT expression encoder",
            error.Message);
    }

    [Fact]
    public void IfExpr_TrueBranch_Selected()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        using var s = ctx.MkSolver();
        // if (1 < 2) then 10 else 20  ==  10
        var ife = If(
            Bin(Int(1), "<", Int(2)),
            Int(10), Int(20));
        var eq = Bin(ife, "==", Int(10));
        AssertSat(enc.EncodeBool(eq, new Dictionary<string, Expr>()), s);
    }

    [Fact]
    public void IfExpr_NonBooleanCondition_ThrowsEncoderUnknown()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        var ife = If(Int(0), Int(1), Int(2));
        var error = Assert.Throws<EncoderUnknownException>(
            () => enc.Encode(ife, new Dictionary<string, Expr>()));
        Assert.Equal("if expression condition is not Boolean", error.Message);
    }

    [Fact]
    public void MemberAccess_LengthProjection_IntSort()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        var obj = ctx.MkConst("s", ctx.MkUninterpretedSort("String"));
        enc.SeedBaseType(obj, "String");
        var env = new Dictionary<string, Expr> { ["s"] = obj };
        var expr = Member(Id("s"), "Length");
        var encoded = enc.Encode(expr, env);
        Assert.IsAssignableFrom<IntExpr>(encoded);
    }

    [Fact]
    public void MemberAccess_DeclaredDecimalField_EncodesAsReal_NotNameGuess()
    {
        // #364: a Decimal field whose name isn't in the value-projection
        // allow-list (Total/Amount/Value) was encoded as Int, which can
        // discharge a proof false over the reals. With a member-type resolver
        // the range sort follows the declared type — Real.
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx, fallback: null,
            memberType: (type, member) => type == "Order" && member == "Rate" ? "Decimal" : null);
        var obj = ctx.MkConst("o", ctx.MkUninterpretedSort("Order"));
        var env = new Dictionary<string, Expr> { ["o"] = obj };
        var encoded = enc.Encode(Member(Id("o"), "Rate"), env);
        Assert.IsAssignableFrom<RealExpr>(encoded);
    }

    [Fact]
    public void MemberAccess_DeclaredIntegerField_EncodesAsInt()
    {
        // A field declared Integer encodes as Int even if its name would
        // otherwise hit the Real allow-list — the declared type wins.
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx, fallback: null,
            memberType: (type, member) => type == "Order" && member == "Value" ? "Integer" : null);
        var obj = ctx.MkConst("o", ctx.MkUninterpretedSort("Order"));
        var env = new Dictionary<string, Expr> { ["o"] = obj };
        var encoded = enc.Encode(Member(Id("o"), "Value"), env);
        Assert.IsAssignableFrom<IntExpr>(encoded);
    }

    [Fact]
    public void MemberCheck_NonBooleanCondition_ThrowsTheAuditedMessage()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(
            ctx,
            fallback: null,
            memberType: (_, member) => member == "Amount" ? "Integer" : null,
            equality: null,
            memberChecks: (_, member) => member == "Amount"
                ? new[] { new BoundCheck(Synthesis.NoSyntax, null, Int(1), Bool(false), null) { Synthesized = true, SynthesizedAt = Loc } }
                : System.Array.Empty<BoundCheck>(),
            variants: null);
        var order = ctx.MkConst("order", ctx.MkUninterpretedSort("Order"));
        var env = new Dictionary<string, Expr> { ["order"] = order };

        var error = Assert.Throws<EncoderUnknownException>(
            () => enc.Encode(Member(Id("order"), "Amount"), env));

        Assert.Equal("`check` on the type of `Amount` did not encode as Boolean", error.Message);
    }

    [Fact]
    public void MemberAccess_OtherMember_CachedAcrossCalls()
    {
        // Hit the cache path: same (sort, member) reuses the FuncDecl.
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx, fallback: null,
            memberType: (type, member) => type == "Foo" && member == "Custom" ? "Integer" : null);
        var obj = ctx.MkConst("o", ctx.MkUninterpretedSort("Foo"));
        var env = new Dictionary<string, Expr> { ["o"] = obj };
        var expr1 = Member(Id("o"), "Custom");
        var expr2 = Member(Id("o"), "Custom");
        var e1 = enc.Encode(expr1, env);
        var e2 = enc.Encode(expr2, env);
        Assert.Equal(e1.FuncDecl.Name.ToString(), e2.FuncDecl.Name.ToString());
    }

    [Fact]
    public void QualifiedName_UnboundHead_ThrowsEncoderUnknown()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        // A dotted name whose head is not a bound value is a qualified *name*
        // reference (enum variant / module-qualified constant), not a value
        // projection — the SMT tier refuses it rather than inventing a value.
        var node = Path("X", "Y");
        var error = Assert.Throws<EncoderUnknownException>(
            () => enc.Encode(node, new Dictionary<string, Expr>()));
        Assert.Equal("qualified name `X.Y` is not a bound value projection", error.Message);
    }

    [Fact]
    public void QualifiedName_BoundHead_ProjectsLikeMemberAccess()
    {
        // A dotted name off a bound value (`o.Rate`, folded into a
        // QualifiedIdentifierExpr by the atom parser) projects each segment,
        // taking the range sort from the declared field type just as the
        // MemberAccessExpr path does.
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx, fallback: null,
            memberType: (type, member) => type == "Order" && member == "Rate" ? "Decimal" : null);
        var obj = ctx.MkConst("o", ctx.MkUninterpretedSort("Order"));
        var env = new Dictionary<string, Expr> { ["o"] = obj };
        var encoded = enc.Encode(Path("o", "Rate"), env);
        Assert.IsAssignableFrom<RealExpr>(encoded);
    }

    [Fact]
    public void QualifiedName_NestedProjection_ChainsSegments()
    {
        // `outer.Inner.Rate`: project Inner off the bound `outer`, then Rate off
        // the result. The resolver types the final projection as Real. Each hop
        // must resolve — an intermediate the resolver cannot type carries no
        // declaring type for the next hop to ask about.
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx, fallback: null,
            memberType: (type, member) => (type, member) switch
            {
                ("Outer", "Inner") => "Inner",
                ("Inner", "Rate") => "Decimal",
                _ => null,
            });
        var obj = ctx.MkConst("outer", ctx.MkUninterpretedSort("Outer"));
        var env = new Dictionary<string, Expr> { ["outer"] = obj };
        var encoded = enc.Encode(Path("outer", "Inner", "Rate"), env);
        Assert.IsAssignableFrom<RealExpr>(encoded);
    }

    [Fact]
    public void QualifiedName_NestedProjectionThroughAnUntypedHop_Refuses()
    {
        // The twin of the chain above, and the reachable case of the same
        // fail-open: an intermediate the resolver cannot type falls back to the
        // Int name heuristic, so the next hop's receiver is an untagged
        // Int-sorted term whose sort name says nothing. Reading `Int` off it
        // would build an uninterpreted function with an unconstrained range
        // over a receiver the encoder never typed (#836).
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx, fallback: null,
            memberType: (type, member) => member == "Rate" ? "Decimal" : null);
        var obj = ctx.MkConst("outer", ctx.MkUninterpretedSort("Outer"));
        var env = new Dictionary<string, Expr> { ["outer"] = obj };
        Assert.Throws<EncoderRefusalException>(
            () => enc.Encode(Path("outer", "Inner", "Rate"), env));
    }

    [Fact]
    public void EncodeBool_OnNonBooleanResult_ThrowsEncoderUnknown()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        var error = Assert.Throws<EncoderUnknownException>(
            () => enc.EncodeBool(Int(1), new Dictionary<string, Expr>()));
        Assert.Equal("expression `LiteralExpr` did not encode as Boolean", error.Message);
    }

    [Fact]
    public void Arith_NonArithmeticOperand_ThrowsEncoderUnknown()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        // true + 1 — left operand is Bool, ToArith should reject.
        var expr = Bin(Bool(true), "+", Int(1));
        Assert.Throws<EncoderUnknownException>(
            () => enc.Encode(expr, new Dictionary<string, Expr>()));
    }

    [Fact]
    public void Bool_NonBooleanOperand_ThrowsEncoderUnknown()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        // 1 && true — left operand is Int, ToBool should reject.
        var expr = Bin(Int(1), "&&", Bool(true));
        Assert.Throws<EncoderUnknownException>(
            () => enc.Encode(expr, new Dictionary<string, Expr>()));
    }

    [Fact]
    public void DivisionByOne_ZeroPaddedDecimal_Accepted()
    {
        // Mirrors SmtEncoder.IsLiteralOne's `1.00`, `1.000` ... acceptance.
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        var expr = Bin(Int(5), "/", Dec("1.000"));
        var encoded = enc.Encode(expr, new Dictionary<string, Expr>());
        Assert.IsAssignableFrom<RealExpr>(encoded);
    }

    [Fact]
    public void Literal_StringWithNoDeclaredType_ThrowsEncoderRefusal()
    {
        // A `String` is an uninterpreted sort with no term naming one element,
        // and that is an encoder gap, so it refuses rather than throwing the
        // UNKNOWN exception, which reports undischarged and fails the build.
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        var strLit = Str("hi");
        Assert.Throws<EncoderRefusalException>(
            () => enc.Encode(strLit, new Dictionary<string, Expr>()));
    }

    [Theory]
    [InlineData(LiteralKind.None)]
    [InlineData(LiteralKind.HexByte)]
    public void Literal_UnsupportedKind_ThrowsEncoderUnknown(LiteralKind kind)
    {
        // The kinds that still reach the default arm. Held apart from the
        // `String` row above so the two answers cannot merge unnoticed.
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        var lit = Lit(kind, "0x41");
        var error = Assert.Throws<EncoderUnknownException>(
            () => enc.Encode(lit, new Dictionary<string, Expr>()));
        Assert.Equal($"literal kind `{kind}` is not encoded", error.Message);
    }

    [Fact]
    public void Literal_StringAtItsDeclaredTimeType_EncodesToItsCount()
    {
        // The other side of the same switch: a literal whose position declares
        // a timeline type encodes to the whole number that unit gives (#828),
        // on a term that CARRIES that type so the timeline rules can read it
        // (ADR-0029). The count is pinned by a domain axiom rather than being
        // the numeral itself, because a numeral is hash-consed and can carry no
        // tag of its own.
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        var lit = Str("PT1H30M");
        var encoded = enc.Encode(lit, new Dictionary<string, Expr>(), "Duration");

        Assert.Equal("Duration", enc.BaseTypeOf(encoded));
        var pinned = ctx.MkEq(encoded, ctx.MkInt(54_000_000_000L)).ToString();
        Assert.Contains(enc.DomainAxioms, a => a.ToString() == pinned);
    }

    [Fact]
    public void Literal_TwoTimeTypesSharingOneCount_StayApart()
    {
        // Why the term is named for the (type, count) PAIR rather than the
        // count. `01:30:00` as a `Time` and `PT1H30M` as a `Duration` are the
        // same number of ticks, and one term carrying both names is exactly the
        // merge `NarrowerDomain` refuses.
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        var duration = enc.Encode(
            Str("PT1H30M"),
            new Dictionary<string, Expr>(), "Duration");
        var time = enc.Encode(
            Str("01:30:00"),
            new Dictionary<string, Expr>(), "Time");

        Assert.NotEqual(duration.ToString(), time.ToString());
        Assert.Equal("Duration", enc.BaseTypeOf(duration));
        Assert.Equal("Time", enc.BaseTypeOf(time));
    }

    [Fact]
    public void MemberAccess_UntaggedIntSortedReceiver_Refuses()
    {
        // #831 collapsed the four timeline names onto `IntSort`, so an
        // Int-sorted receiver's SORT NAME says nothing about its declared type.
        // Reading `Int` off it and asking the temporal table about that name
        // answers null, and the member then landed on exactly the unconstrained
        // `Field_Year` #827 removed. A receiver the encoder cannot type refuses.
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx, fallback: null, memberType: (_, _) => null);
        var env = new Dictionary<string, Expr> { ["d"] = ctx.MkIntConst("d") };
        Assert.Throws<EncoderRefusalException>(
            () => enc.Encode(Member(Id("d"), "Year"), env));
    }

    [Fact]
    public void MemberAccess_TaggedIntSortedReceiver_StillAnswersFromItsDeclaredType()
    {
        // The twin. The refusal above must key on the MISSING tag, not on the
        // sort: a `Date` receiver is Int-sorted too, and it still reaches the
        // civil-conversion refusal that names its type rather than a sort.
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx, fallback: null, memberType: (_, _) => null);
        var receiver = ctx.MkIntConst("d");
        enc.SeedBaseType(receiver, "Date");
        var env = new Dictionary<string, Expr> { ["d"] = receiver };
        var refusal = Assert.Throws<EncoderRefusalException>(
            () => enc.Encode(Member(Id("d"), "Year"), env));
        Assert.Contains("`Date`", refusal.Message, System.StringComparison.Ordinal);
    }

    /// <summary>
    /// An ORDERING across the timeline boundary refuses, and the refusal is
    /// <c>Compare</c>'s own call to <c>SharedBaseType</c> rather than the one
    /// <c>==</c> makes. #831 collapsed the timeline names onto <c>IntSort</c>,
    /// so two Int-sorted terms compare happily at the solver and the guard is
    /// the only thing between a `1970` and an `Instant` that says they are not
    /// on one scale — a false <c>Verified</c> otherwise.
    /// <para>
    /// Driven through <see cref="SmtExprEncoder.Encode"/> rather than through
    /// the static predicate, because the predicate keeps passing when the CALL
    /// is deleted: the analyzer now refuses this pair before any pipeline
    /// fixture reaches the encoder, so without this the guard is distinguished
    /// only by a test host that crashes.
    /// </para>
    /// </summary>
    [Theory]
    [InlineData("<")]
    [InlineData("<=")]
    [InlineData(">")]
    [InlineData(">=")]
    public void Ordering_AcrossTheTimelineBoundary_Refuses(string op)
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx, fallback: null, memberType: (_, _) => null);
        var at = ctx.MkIntConst("at");
        enc.SeedBaseType(at, "Instant");
        var n = ctx.MkIntConst("n");
        enc.SeedBaseType(n, "Integer");
        var env = new Dictionary<string, Expr> { ["at"] = at, ["n"] = n };

        // The ORDERING subtype, not the base refusal. This exception's type is
        // what `RefusalReasonFor` and `SmtEncoder.Discharge` read to answer
        // `RefusedOperator`, so an exact-typed throw is the reason assertion at
        // this altitude: `>=` asks for an ordering, and every exit of that path
        // reports one reason (#908).
        var refusal = Assert.Throws<EncoderOrderingRefusalException>(
            () => enc.Encode(Bin(Id("at"), op, Id("n")), env));

        Assert.Contains("timeline", refusal.Message, System.StringComparison.Ordinal);
        Assert.Equal(
            VerificationFailureReason.RefusedOperator,
            ModuleVcGenerator.RefusalReasonFor(refusal));
    }

    /// <summary>
    /// The twin. Two names OFF the timeline still order, so the guard keys on
    /// the timeline set and not on "the names differ".
    /// </summary>
    [Fact]
    public void Ordering_BetweenTwoNamesOffTheTimeline_StillEncodes()
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx, fallback: null, memberType: (_, _) => null);
        var a = ctx.MkIntConst("a");
        enc.SeedBaseType(a, "Integer");
        var b = ctx.MkRealConst("b");
        enc.SeedBaseType(b, "Decimal");
        var env = new Dictionary<string, Expr> { ["a"] = a, ["b"] = b };

        Assert.IsAssignableFrom<BoolExpr>(
            enc.Encode(Bin(Id("a"), "<", Id("b")), env));
    }

    [Fact]
    public void DivisionByOne_DecimalWithTrailingDigit_NotOne()
    {
        // `1.5` is not literally 1 — the `/` short-circuit should not fire,
        // and the operator should still throw EncoderUnknownException.
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        var expr = Bin(Int(5), "/", Dec("1.5"));
        var result = enc.Encode(expr, new Dictionary<string, Expr>());
        Assert.Equal("10/3", result.Simplify().ToString());
        Assert.Equal("Rational", enc.BaseTypeOf(result));
    }

    [Theory]
    [InlineData("Total")]
    [InlineData("Amount")]
    [InlineData("Value")]
    [InlineData("Count")]
    [InlineData("Length")]
    [InlineData("Custom")]
    public void MemberAccess_UnresolvedMember_RefusesInsteadOfGuessingByName(string memberName)
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx, fallback: null, memberType: (_, _) => null);
        var obj = ctx.MkConst("o", ctx.MkUninterpretedSort("Order"));
        var env = new Dictionary<string, Expr> { ["o"] = obj };

        var refusal = Assert.Throws<EncoderRefusalException>(
            () => enc.Encode(Member(Id("o"), memberName), env));
        Assert.Equal(VerificationFailureReason.RefusedOperator, refusal.Reason);
    }

    [Theory]
    [InlineData("Total")]
    [InlineData("Amount")]
    [InlineData("Value")]
    public void MemberAccess_NoResolver_RefusesInsteadOfGuessingByName(string memberName)
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        var obj = ctx.MkConst("o", ctx.MkUninterpretedSort("Money"));
        var env = new Dictionary<string, Expr> { ["o"] = obj };

        var refusal = Assert.Throws<EncoderRefusalException>(
            () => enc.Encode(Member(Id("o"), memberName), env));
        Assert.Equal(VerificationFailureReason.RefusedOperator, refusal.Reason);
    }

    [Theory]
    [InlineData("Total")]
    [InlineData("Amount")]
    [InlineData("Value")]
    public void MemberAccess_DeclaredIntegerFieldNamedLikeMoney_EncodesAsInt(string memberName)
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx, fallback: null,
            memberType: (type, member) => type == "Order" && member == memberName ? "Integer" : null);
        var obj = ctx.MkConst("o", ctx.MkUninterpretedSort("Order"));
        var env = new Dictionary<string, Expr> { ["o"] = obj };

        var encoded = enc.Encode(Member(Id("o"), memberName), env);
        Assert.IsAssignableFrom<IntExpr>(encoded);
        Assert.Equal("Integer", enc.BaseTypeOf(encoded));
    }

    [Theory]
    [InlineData("String")]
    [InlineData("Bytes")]
    [InlineData("Map")]
    [InlineData("Set")]
    public void MemberAccess_BuiltInHostSizeLength_EncodesAsNonNegativeInt(string receiverType)
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx, fallback: null, memberType: (_, _) => null);
        var obj = ctx.MkConst("x", ctx.MkUninterpretedSort(receiverType));
        enc.SeedBaseType(obj, receiverType);
        var env = new Dictionary<string, Expr> { ["x"] = obj };

        var encoded = enc.Encode(Member(Id("x"), "Length"), env);
        Assert.IsAssignableFrom<IntExpr>(encoded);
        Assert.Equal("Integer", enc.BaseTypeOf(encoded));
    }

    /// <summary>
    /// A transition chain and a decision table encode their guards over the host's fields by name, so a guard that
    /// reads <c>self.Urgent</c> reads the field <c>Urgent</c> there. Elsewhere the encoder reads <c>self</c> as the
    /// name it is.
    /// </summary>
    [Theory]
    [InlineData(true, "qualified name `self.Urgent` is not a bound value projection")]
    [InlineData(false, "identifier `self` is not bound")]
    public void ASelfFieldRead_ReadsTheField_WhereTheEncoderReadsSelfFieldsAsFields(bool dotted, string refusal)
    {
        using var ctx = NewContext();
        var enc = new SmtExprEncoder(ctx);
        var urgent = ctx.MkConst("Urgent", ctx.BoolSort);
        var env = new Dictionary<string, Expr> { ["Urgent"] = urgent };
        BoundExpr read = dotted
            ? Path("self", "Urgent")
            : Member(Id("self"), "Urgent");

        Assert.Equal(refusal, Assert.Throws<EncoderUnknownException>(() => enc.EncodeBool(read, env)).Message);
        using (enc.ReadingSelfFieldsAsFields())
            Assert.Same(urgent, enc.EncodeBool(read, env));
        Assert.Equal(refusal, Assert.Throws<EncoderUnknownException>(() => enc.EncodeBool(read, env)).Message);
    }
}
