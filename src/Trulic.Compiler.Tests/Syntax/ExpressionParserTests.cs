using System.Linq;
using Trulic.Compiler;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

public class ExpressionParserTests
{
    private static AstNode ParseExpr(string source) =>
        TrulicParser.ParseExpression(source);

    // -----------------------------------------------------------------------
    // Literals
    // -----------------------------------------------------------------------

    [Fact]
    public void IntegerLiteral_ParsesValue()
    {
        var node = ParseExpr("42");
        var lit = Assert.IsType<LiteralExpr>(node);
        Assert.Equal(LiteralKind.Integer, lit.Kind);
        Assert.Equal("42", lit.RawValue);
    }

    [Fact]
    public void IntegerLiteral_Zero()
    {
        var lit = Assert.IsType<LiteralExpr>(ParseExpr("0"));
        Assert.Equal(LiteralKind.Integer, lit.Kind);
        Assert.Equal("0", lit.RawValue);
    }

    [Fact]
    public void DecimalLiteral_ParsesValue()
    {
        var lit = Assert.IsType<LiteralExpr>(ParseExpr("3.14"));
        Assert.Equal(LiteralKind.Decimal, lit.Kind);
        Assert.Equal("3.14", lit.RawValue);
    }

    [Fact]
    public void DecimalLiteral_LeadingZero()
    {
        var lit = Assert.IsType<LiteralExpr>(ParseExpr("0.5"));
        Assert.Equal(LiteralKind.Decimal, lit.Kind);
        Assert.Equal("0.5", lit.RawValue);
    }

    [Fact]
    public void StringLiteral_ParsesValue()
    {
        var lit = Assert.IsType<LiteralExpr>(ParseExpr("\"hello\""));
        Assert.Equal(LiteralKind.String, lit.Kind);
        Assert.Equal("hello", lit.RawValue);
    }

    [Fact]
    public void StringLiteral_Empty()
    {
        var lit = Assert.IsType<LiteralExpr>(ParseExpr("\"\""));
        Assert.Equal(LiteralKind.String, lit.Kind);
        Assert.Equal("", lit.RawValue);
    }

    [Fact]
    public void BooleanLiteral_True()
    {
        var lit = Assert.IsType<LiteralExpr>(ParseExpr("true"));
        Assert.Equal(LiteralKind.Boolean, lit.Kind);
        Assert.Equal("true", lit.RawValue);
    }

    [Fact]
    public void BooleanLiteral_False()
    {
        var lit = Assert.IsType<LiteralExpr>(ParseExpr("false"));
        Assert.Equal(LiteralKind.Boolean, lit.Kind);
        Assert.Equal("false", lit.RawValue);
    }

    [Fact]
    public void NoneLiteral()
    {
        Assert.IsType<NoneExpr>(ParseExpr("None"));
    }

    [Fact]
    public void HexLiteral_ParsesValue()
    {
        var lit = Assert.IsType<LiteralExpr>(ParseExpr("0xFF"));
        Assert.Equal(LiteralKind.HexByte, lit.Kind);
        Assert.Equal("0xFF", lit.RawValue);
    }

    [Fact]
    public void HexLiteral_Lowercase()
    {
        var lit = Assert.IsType<LiteralExpr>(ParseExpr("0x0a"));
        Assert.Equal(LiteralKind.HexByte, lit.Kind);
        Assert.Equal("0x0a", lit.RawValue);
    }

    // -----------------------------------------------------------------------
    // Operator precedence
    // -----------------------------------------------------------------------

    [Fact]
    public void BinaryExpr_Addition()
    {
        var bin = Assert.IsType<BinaryExpr>(ParseExpr("a + b"));
        Assert.Equal("+", bin.Operator);
        Assert.IsType<IdentifierExpr>(bin.Left);
        Assert.IsType<IdentifierExpr>(bin.Right);
    }

    [Fact]
    public void Precedence_MultiplicationBindsTighterThanAddition()
    {
        // a + b * c → BinaryExpr(+, a, BinaryExpr(*, b, c))
        var bin = Assert.IsType<BinaryExpr>(ParseExpr("a + b * c"));
        Assert.Equal("+", bin.Operator);
        var left = Assert.IsType<IdentifierExpr>(bin.Left);
        Assert.Equal("a", left.Name);
        var right = Assert.IsType<BinaryExpr>(bin.Right);
        Assert.Equal("*", right.Operator);
    }

    [Fact]
    public void Precedence_MultiplicationFirst_ThenAddition()
    {
        // a * b + c → BinaryExpr(+, BinaryExpr(*, a, b), c)
        var bin = Assert.IsType<BinaryExpr>(ParseExpr("a * b + c"));
        Assert.Equal("+", bin.Operator);
        var left = Assert.IsType<BinaryExpr>(bin.Left);
        Assert.Equal("*", left.Operator);
        var right = Assert.IsType<IdentifierExpr>(bin.Right);
        Assert.Equal("c", right.Name);
    }

    [Fact]
    public void Precedence_LeftAssociativeAddition()
    {
        // a + b + c → BinaryExpr(+, BinaryExpr(+, a, b), c)
        var bin = Assert.IsType<BinaryExpr>(ParseExpr("a + b + c"));
        Assert.Equal("+", bin.Operator);
        var left = Assert.IsType<BinaryExpr>(bin.Left);
        Assert.Equal("+", left.Operator);
        Assert.Equal("a", Assert.IsType<IdentifierExpr>(left.Left).Name);
        Assert.Equal("b", Assert.IsType<IdentifierExpr>(left.Right).Name);
        Assert.Equal("c", Assert.IsType<IdentifierExpr>(bin.Right).Name);
    }

    [Fact]
    public void Precedence_EqualityAndLogicalAnd()
    {
        // a == b && c != d → BinaryExpr(&&, BinaryExpr(==, a, b), BinaryExpr(!=, c, d))
        var bin = Assert.IsType<BinaryExpr>(ParseExpr("a == b && c != d"));
        Assert.Equal("&&", bin.Operator);
        var left = Assert.IsType<BinaryExpr>(bin.Left);
        Assert.Equal("==", left.Operator);
        var right = Assert.IsType<BinaryExpr>(bin.Right);
        Assert.Equal("!=", right.Operator);
    }

    [Fact]
    public void Precedence_AndBindsTighterThanOr()
    {
        // a || b && c → BinaryExpr(||, a, BinaryExpr(&&, b, c))
        var bin = Assert.IsType<BinaryExpr>(ParseExpr("a || b && c"));
        Assert.Equal("||", bin.Operator);
        Assert.IsType<IdentifierExpr>(bin.Left);
        var right = Assert.IsType<BinaryExpr>(bin.Right);
        Assert.Equal("&&", right.Operator);
    }

    [Fact]
    public void Precedence_GreaterEqual()
    {
        var bin = Assert.IsType<BinaryExpr>(ParseExpr("a >= b"));
        Assert.Equal(">=", bin.Operator);
    }

    [Fact]
    public void Precedence_ComparisonWrapsArithmetic()
    {
        // a + b >= c - d → BinaryExpr(>=, BinaryExpr(+, a, b), BinaryExpr(-, c, d))
        var bin = Assert.IsType<BinaryExpr>(ParseExpr("a + b >= c - d"));
        Assert.Equal(">=", bin.Operator);
        var left = Assert.IsType<BinaryExpr>(bin.Left);
        Assert.Equal("+", left.Operator);
        var right = Assert.IsType<BinaryExpr>(bin.Right);
        Assert.Equal("-", right.Operator);
    }

    [Fact]
    public void Precedence_FullChain()
    {
        // a || b && c == d + e * f
        // Expected: ||(a, &&(b, ==(c, +(d, *(e, f)))))
        var or = Assert.IsType<BinaryExpr>(ParseExpr("a || b && c == d + e * f"));
        Assert.Equal("||", or.Operator);
        Assert.Equal("a", Assert.IsType<IdentifierExpr>(or.Left).Name);

        var and = Assert.IsType<BinaryExpr>(or.Right);
        Assert.Equal("&&", and.Operator);
        Assert.Equal("b", Assert.IsType<IdentifierExpr>(and.Left).Name);

        var eq = Assert.IsType<BinaryExpr>(and.Right);
        Assert.Equal("==", eq.Operator);
        Assert.Equal("c", Assert.IsType<IdentifierExpr>(eq.Left).Name);

        var add = Assert.IsType<BinaryExpr>(eq.Right);
        Assert.Equal("+", add.Operator);
        Assert.Equal("d", Assert.IsType<IdentifierExpr>(add.Left).Name);

        var mul = Assert.IsType<BinaryExpr>(add.Right);
        Assert.Equal("*", mul.Operator);
        Assert.Equal("e", Assert.IsType<IdentifierExpr>(mul.Left).Name);
        Assert.Equal("f", Assert.IsType<IdentifierExpr>(mul.Right).Name);
    }

    [Fact]
    public void Precedence_Division()
    {
        var bin = Assert.IsType<BinaryExpr>(ParseExpr("a / b"));
        Assert.Equal("/", bin.Operator);
    }

    [Fact]
    public void Precedence_LessThan()
    {
        var bin = Assert.IsType<BinaryExpr>(ParseExpr("a < b"));
        Assert.Equal("<", bin.Operator);
    }

    [Fact]
    public void Precedence_LessEqual()
    {
        var bin = Assert.IsType<BinaryExpr>(ParseExpr("a <= b"));
        Assert.Equal("<=", bin.Operator);
    }

    // -----------------------------------------------------------------------
    // Unary operators
    // -----------------------------------------------------------------------

    [Fact]
    public void UnaryExpr_Not()
    {
        var unary = Assert.IsType<UnaryExpr>(ParseExpr("!x"));
        Assert.Equal("!", unary.Operator);
        Assert.Equal("x", Assert.IsType<IdentifierExpr>(unary.Operand).Name);
    }

    [Fact]
    public void UnaryExpr_Negate()
    {
        var unary = Assert.IsType<UnaryExpr>(ParseExpr("-x"));
        Assert.Equal("-", unary.Operator);
        Assert.Equal("x", Assert.IsType<IdentifierExpr>(unary.Operand).Name);
    }

    [Fact]
    public void UnaryExpr_NotWithLogicalAnd()
    {
        // !a && b → BinaryExpr(&&, UnaryExpr(!, a), b)
        var bin = Assert.IsType<BinaryExpr>(ParseExpr("!a && b"));
        Assert.Equal("&&", bin.Operator);
        var left = Assert.IsType<UnaryExpr>(bin.Left);
        Assert.Equal("!", left.Operator);
        Assert.Equal("a", Assert.IsType<IdentifierExpr>(left.Operand).Name);
        Assert.Equal("b", Assert.IsType<IdentifierExpr>(bin.Right).Name);
    }

    // -----------------------------------------------------------------------
    // Member access and calls
    // -----------------------------------------------------------------------

    [Fact]
    public void MemberAccess_SimpleField()
    {
        var ma = Assert.IsType<MemberAccessExpr>(ParseExpr("order.total"));
        Assert.Equal("total", ma.MemberName);
        Assert.Equal("order", Assert.IsType<IdentifierExpr>(ma.Object).Name);
    }

    [Fact]
    public void CallExpr_WithArguments()
    {
        var call = Assert.IsType<CallExpr>(ParseExpr("calc(a, b)"));
        Assert.Equal("calc", Assert.IsType<IdentifierExpr>(call.Target).Name);
        Assert.Equal(2, call.Arguments.Count);
    }

    [Fact]
    public void MemberAccess_Chained()
    {
        // order.items.length → MemberAccess(MemberAccess(order, items), length)
        var outer = Assert.IsType<MemberAccessExpr>(ParseExpr("order.items.length"));
        Assert.Equal("length", outer.MemberName);
        var inner = Assert.IsType<MemberAccessExpr>(outer.Object);
        Assert.Equal("items", inner.MemberName);
        Assert.Equal("order", Assert.IsType<IdentifierExpr>(inner.Object).Name);
    }

    [Fact]
    public void QualifiedIdentifier_TypeDotVariant()
    {
        // Status.Draft → QualifiedIdentifierExpr
        var node = ParseExpr("Status.Draft");
        var qual = Assert.IsType<QualifiedIdentifierExpr>(node);
        Assert.Equal(new[] { "Status", "Draft" }, qual.Parts);
    }

    [Fact]
    public void CallExpr_QualifiedTarget()
    {
        // OrderError.InvalidPayment(msg)
        var call = Assert.IsType<CallExpr>(ParseExpr("OrderError.InvalidPayment(msg)"));
        Assert.Single(call.Arguments);
    }

    // -----------------------------------------------------------------------
    // With expressions
    // -----------------------------------------------------------------------

    [Fact]
    public void WithExpr_SingleAssignment()
    {
        var w = Assert.IsType<WithExpr>(ParseExpr("x with { A: 1 }"));
        Assert.Equal("x", Assert.IsType<IdentifierExpr>(w.Base).Name);
        Assert.Single(w.Assignments);
        var a0 = Assert.IsType<FieldAssignment>(w.Assignments[0]);
        Assert.Equal(new[] { "A" }, a0.Path);
        Assert.IsType<LiteralExpr>(a0.Value);
    }

    [Fact]
    public void WithExpr_TwoAssignments()
    {
        var w = Assert.IsType<WithExpr>(ParseExpr("x with { A: 1, B: 2 }"));
        Assert.Equal(2, w.Assignments.Count);
        Assert.Equal(new[] { "A" }, Assert.IsType<FieldAssignment>(w.Assignments[0]).Path);
        Assert.Equal(new[] { "B" }, Assert.IsType<FieldAssignment>(w.Assignments[1]).Path);
    }

    [Fact]
    public void WithExpr_DottedFieldPath()
    {
        var w = Assert.IsType<WithExpr>(ParseExpr("x with { Audit.UpdatedAt: value }"));
        Assert.Single(w.Assignments);
        Assert.Equal(new[] { "Audit", "UpdatedAt" }, Assert.IsType<FieldAssignment>(w.Assignments[0]).Path);
    }

    // -----------------------------------------------------------------------
    // Some / None
    // -----------------------------------------------------------------------

    [Fact]
    public void SomeExpr_WrapsLiteral()
    {
        var some = Assert.IsType<SomeExpr>(ParseExpr("Some(42)"));
        var inner = Assert.IsType<LiteralExpr>(some.Value);
        Assert.Equal(LiteralKind.Integer, inner.Kind);
        Assert.Equal("42", inner.RawValue);
    }

    [Fact]
    public void SomeExpr_WrapsIdentifier()
    {
        var some = Assert.IsType<SomeExpr>(ParseExpr("Some(x)"));
        Assert.IsType<IdentifierExpr>(some.Value);
    }

    [Fact]
    public void NoneExpr_Uppercase()
    {
        Assert.IsType<NoneExpr>(ParseExpr("None"));
    }

    // -----------------------------------------------------------------------
    // If expression
    // -----------------------------------------------------------------------

    [Fact]
    public void IfExpr_ConditionThenElse()
    {
        var ifExpr = Assert.IsType<IfExpr>(ParseExpr("if (a > b) { a } else { b }"));
        var cond = Assert.IsType<BinaryExpr>(ifExpr.Condition);
        Assert.Equal(">", cond.Operator);
        Assert.Equal("a", Assert.IsType<IdentifierExpr>(ifExpr.ThenBranch).Name);
        Assert.Equal("b", Assert.IsType<IdentifierExpr>(ifExpr.ElseBranch).Name);
    }

    [Fact]
    public void IfExpr_WithLiterals()
    {
        var ifExpr = Assert.IsType<IfExpr>(ParseExpr("if (x == 1) { 10 } else { 20 }"));
        Assert.IsType<BinaryExpr>(ifExpr.Condition);
        Assert.IsType<LiteralExpr>(ifExpr.ThenBranch);
        Assert.IsType<LiteralExpr>(ifExpr.ElseBranch);
    }

    // -----------------------------------------------------------------------
    // List literal
    // -----------------------------------------------------------------------

    [Fact]
    public void ListExpr_ThreeElements()
    {
        var list = Assert.IsType<ListExpr>(ParseExpr("[1, 2, 3]"));
        Assert.Equal(3, list.Elements.Count);
        for (int i = 0; i < 3; i++)
        {
            var lit = Assert.IsType<LiteralExpr>(list.Elements[i]);
            Assert.Equal(LiteralKind.Integer, lit.Kind);
        }
    }

    [Fact]
    public void ListExpr_Empty()
    {
        var list = Assert.IsType<ListExpr>(ParseExpr("[]"));
        Assert.Empty(list.Elements);
    }

    [Fact]
    public void ListExpr_WithIdentifiers()
    {
        var list = Assert.IsType<ListExpr>(ParseExpr("[a, b]"));
        Assert.Equal(2, list.Elements.Count);
        Assert.IsType<IdentifierExpr>(list.Elements[0]);
        Assert.IsType<IdentifierExpr>(list.Elements[1]);
    }

    // -----------------------------------------------------------------------
    // Underscore wildcard
    // -----------------------------------------------------------------------

    [Fact]
    public void Underscore_ParsesAsIdentifier()
    {
        var ident = Assert.IsType<IdentifierExpr>(ParseExpr("_"));
        Assert.Equal("_", ident.Name);
    }

    // -----------------------------------------------------------------------
    // Constructor
    // -----------------------------------------------------------------------

    [Fact]
    public void ConstructExpr_WithFields()
    {
        var ctor = Assert.IsType<ConstructExpr>(ParseExpr("Order { Id: x, Total: y }"));
        Assert.Equal("Order", ctor.Type.Name);
        Assert.Equal(2, ctor.Assignments.Count);
        Assert.Equal(new[] { "Id" }, ctor.Assignments[0].Path);
        Assert.Equal(new[] { "Total" }, ctor.Assignments[1].Path);
    }

    /// <summary>A construction that names no type (#1241, D14): the brace
    /// and a field path ending in a colon. The type is its slot's.</summary>
    [Fact]
    public void BareConstructExpr_NamesNoType()
    {
        var ctor = Assert.IsType<ConstructExpr>(ParseExpr("{ Amount: 10, Currency: c }"));
        Assert.True(ctor.Bare);
        Assert.Equal("", ctor.Type.Name);
        Assert.Equal(new[] { "Amount" }, ctor.Assignments[0].Path);
        Assert.Equal(new[] { "Currency" }, ctor.Assignments[1].Path);
    }

    /// <summary>In a pattern no slot states a type, so a bare brace there is
    /// the parse error it was.</summary>
    [Fact]
    public void BareConstructExpr_IsADestructurePattern()
    {
        // #1241, D16: `{ Field: pattern }` destructures the subject's own shape.
        var ctor = Assert.IsType<ConstructExpr>(TrulicParser.ParsePattern("{ Amount: a }"));
        Assert.True(ctor.Bare);
    }

    [Fact]
    public void ConstructExpr_SingleField()
    {
        var ctor = Assert.IsType<ConstructExpr>(ParseExpr("Point { X: 1 }"));
        Assert.Equal("Point", ctor.Type.Name);
        Assert.Single(ctor.Assignments);
    }

    // -----------------------------------------------------------------------
    // Generic-argument vs less-than disambiguation (#512)
    //
    // A PascalCase name followed by `<` is ambiguous: generic arguments
    // (`Type<Arg> { ... }`) or a comparison (`A < B`). In expression position
    // generic args are committed only when a constructor block follows the `>`;
    // otherwise the `<` must parse as a comparison. A shape like
    // `A < B, C > x` must not be misread as generic arguments on `A`, which
    // would surface only when a PascalCase field is compared.
    // -----------------------------------------------------------------------

    [Fact]
    public void PascalCaseComparison_InCallArgs_ParsesAsComparisons_NotGenerics()
    {
        // Max2(Total < Cap, Reserve > D): two relational comparisons as call
        // arguments. `Total <` must not swallow `Cap, Reserve` as generic args.
        var call = Assert.IsType<CallExpr>(ParseExpr("Max2(Total < Cap, Reserve > D)"));
        Assert.Equal("Max2", Assert.IsType<IdentifierExpr>(call.Target).Name);
        Assert.Equal(2, call.Arguments.Count);

        var first = Assert.IsType<BinaryExpr>(call.Arguments[0]);
        Assert.Equal("<", first.Operator);
        Assert.Equal("Total", Assert.IsType<IdentifierExpr>(first.Left).Name);
        Assert.Equal("Cap", Assert.IsType<IdentifierExpr>(first.Right).Name);

        var second = Assert.IsType<BinaryExpr>(call.Arguments[1]);
        Assert.Equal(">", second.Operator);
        Assert.Equal("Reserve", Assert.IsType<IdentifierExpr>(second.Left).Name);
        Assert.Equal("D", Assert.IsType<IdentifierExpr>(second.Right).Name);
    }

    [Fact]
    public void PascalCaseLessThan_ParsesAsComparison_NotGenerics()
    {
        // `Total < Cap` with no following constructor block is a comparison,
        // never generic arguments on `Total`.
        var bin = Assert.IsType<BinaryExpr>(ParseExpr("Total < Cap"));
        Assert.Equal("<", bin.Operator);
        Assert.Equal("Total", Assert.IsType<IdentifierExpr>(bin.Left).Name);
        Assert.Equal("Cap", Assert.IsType<IdentifierExpr>(bin.Right).Name);
    }

    [Fact]
    public void GenericConstructor_StillParsesAsGenerics()
    {
        // The guard direction: `Page<Product> { ... }` — a `<` followed by a
        // type-ref list and a constructor block — still commits generic args.
        var ctor = Assert.IsType<ConstructExpr>(ParseExpr("Page<Product> { Items: xs }"));
        Assert.Equal("Page", ctor.Type.Name);
        var arg = Assert.Single(ctor.Type.TypeArgs);
        Assert.Equal("Product", arg.Name);
        Assert.Single(ctor.Assignments);
    }

    [Fact]
    public void GenericConstructor_MultipleArgs_StillParsesAsGenerics()
    {
        // Multiple type args before a constructor block must not be mistaken for
        // the comparison case they superficially resemble (`Pair<A, B> { ... }`).
        var ctor = Assert.IsType<ConstructExpr>(ParseExpr("Pair<Left, Right> { First: a, Second: b }"));
        Assert.Equal("Pair", ctor.Type.Name);
        Assert.Equal(2, ctor.Type.TypeArgs.Count);
        Assert.Equal("Left", ctor.Type.TypeArgs[0].Name);
        Assert.Equal("Right", ctor.Type.TypeArgs[1].Name);
        Assert.Equal(2, ctor.Assignments.Count);
    }

    // -----------------------------------------------------------------------
    // Parenthesized expression
    // -----------------------------------------------------------------------

    [Fact]
    public void ParenExpr_OverridesDefaultPrecedence()
    {
        // (a + b) * c → BinaryExpr(*, BinaryExpr(+, a, b), c)
        var bin = Assert.IsType<BinaryExpr>(ParseExpr("(a + b) * c"));
        Assert.Equal("*", bin.Operator);
        var left = Assert.IsType<BinaryExpr>(bin.Left);
        Assert.Equal("+", left.Operator);
    }

    // -----------------------------------------------------------------------
    // Simple identifier
    // -----------------------------------------------------------------------

    [Fact]
    public void Identifier_Simple()
    {
        var ident = Assert.IsType<IdentifierExpr>(ParseExpr("x"));
        Assert.Equal("x", ident.Name);
    }

    [Fact]
    public void Identifier_MultiCharacter()
    {
        var ident = Assert.IsType<IdentifierExpr>(ParseExpr("totalAmount"));
        Assert.Equal("totalAmount", ident.Name);
    }

    // -----------------------------------------------------------------------
    // Lambda expressions
    // -----------------------------------------------------------------------

    [Fact]
    public void Lambda_InMapCall_ParsesLambdaExpr()
    {
        var call = Assert.IsType<CallExpr>(ParseExpr("items.map(x => x + 1)"));
        Assert.Single(call.Arguments);
        var lambda = Assert.IsType<LambdaExpr>(call.Arguments[0]);
        Assert.Equal("x", lambda.Parameter);
        var body = Assert.IsType<BinaryExpr>(lambda.Body);
        Assert.Equal("+", body.Operator);
    }

    [Fact]
    public void Lambda_InFilterCall_ParsesAsArgument()
    {
        var call = Assert.IsType<CallExpr>(ParseExpr("items.filter(x => x > 0)"));
        Assert.Single(call.Arguments);
        var lambda = Assert.IsType<LambdaExpr>(call.Arguments[0]);
        Assert.Equal("x", lambda.Parameter);
    }

    [Fact]
    public void Lambda_DoesNotConflictWithMatchArm()
    {
        // Match arms use `=>` as a structural delimiter — ensure the parser
        // does not misinterpret `pattern => body` as a lambda expression
        var match = Assert.IsType<MatchExpr>(ParseExpr("match y { x => 1 }"));
        Assert.Single(match.Arms);
        var arm = match.Arms[0];
        // A lowercase name at the top binds the whole value (#1241, D16).
        var pattern = Assert.IsType<BindingPattern>(arm.Pattern);
        Assert.Equal("x", pattern.Name.Name);
    }

    [Fact]
    public void Lambda_NestedLambdas_ParseInCallArg()
    {
        var call = Assert.IsType<CallExpr>(ParseExpr("items.fold(0, a => b => a + b)"));
        Assert.Equal(2, call.Arguments.Count);
        var outer = Assert.IsType<LambdaExpr>(call.Arguments[1]);
        Assert.Equal("a", outer.Parameter);
        var inner = Assert.IsType<LambdaExpr>(outer.Body);
        Assert.Equal("b", inner.Parameter);
        Assert.IsType<BinaryExpr>(inner.Body);
    }

    [Fact]
    public void Lambda_UnderscoreDiscardParameter_Parses()
    {
        var call = Assert.IsType<CallExpr>(ParseExpr("items.map(_ => 0)"));
        var lambda = Assert.IsType<LambdaExpr>(call.Arguments[0]);
        Assert.Equal("_", lambda.Parameter);
    }

    [Fact]
    public void Lambda_UppercaseParameter_Parses()
    {
        // AnyName accepts TypeIdentifier so users who choose an uppercase lambda
        // parameter name are not rejected at parse time.
        var call = Assert.IsType<CallExpr>(ParseExpr("items.map(X => X + 1)"));
        var lambda = Assert.IsType<LambdaExpr>(call.Arguments[0]);
        Assert.Equal("X", lambda.Parameter);
    }

    // -----------------------------------------------------------------------
    // Member access — intrinsic keyword lexemes restricted to lowercase
    // -----------------------------------------------------------------------

    [Fact]
    public void MemberAccess_LowercaseIntrinsicKeyword_Parses()
    {
        var call = Assert.IsType<CallExpr>(ParseExpr("items.map(x => x)"));
        var member = Assert.IsType<MemberAccessExpr>(call.Target);
        Assert.Equal("map", member.MemberName);
    }

    [Fact]
    public void MemberAccess_UppercaseIntrinsicKeyword_Fails()
    {
        // `Map` is the type keyword (uppercase lexeme of the same TokenKind as `map`).
        // The member-name parser must reject it because codegen only rewrites
        // lowercase intrinsic suffixes, so accepting `.Map(...)` would silently
        // produce uncompilable C#. The error message should surface the
        // targeted expectation (a member name), not a generic "valid token".
        var ex = Assert.Throws<ParseException>(() => ParseExpr("items.Map(x => x)"));
        Assert.Contains("Map", ex.Message);
        Assert.Contains("member name", ex.Message);
    }

    // -----------------------------------------------------------------------
    // Keyword member names
    // -----------------------------------------------------------------------

    /// <summary>
    /// `in` lexes to its own keyword token, and `.in(zone)` is the projection
    /// from the timeline to a civil label (ADR-0029). The dot position accepts
    /// a keyword lexeme, and only in lower case, exactly as `.map` does.
    /// </summary>
    [Theory]
    [InlineData("at.in(zone)", "in")]
    [InlineData("items.map(x => x)", "map")]
    [InlineData("items.exists(x => x)", "exists")]
    [InlineData("items.forall(x => x)", "forall")]
    public void AKeywordAfterADot_ParsesAsAMemberName(string source, string expected)
    {
        var call = Assert.IsType<CallExpr>(ParseExpr(source));
        var member = Assert.IsType<MemberAccessExpr>(call.Target);

        Assert.Equal(expected, member.MemberName);
    }

    [Fact]
    public void TheProjectionKeepsItsReceiverAndItsArgument()
    {
        var call = Assert.IsType<CallExpr>(ParseExpr("at.in(zone)"));
        var member = Assert.IsType<MemberAccessExpr>(call.Target);

        Assert.Equal("at", Assert.IsType<IdentifierExpr>(member.Object).Name);
        Assert.Equal("zone", Assert.IsType<IdentifierExpr>(Assert.Single(call.Arguments)).Name);
    }

    /// <summary>
    /// The dot position stays narrow. An UPPER-case keyword lexeme is not a
    /// member name, and a keyword the allow-list does not carry is not one
    /// either, so the parser still names what it wanted and where.
    /// </summary>
    [Theory]
    [InlineData("at.(zone)")]
    [InlineData("at.return")]
    [InlineData("at.match")]
    public void ADotWithNoMemberNameAfterIt_ReportsTheNameItWanted(string expression)
    {
        var (_, diagnostics) = TrulicParser.TryParse(
            "module Test.Member\npure F(at: Instant, zone: Zone): Boolean { return " + expression + "; }");

        // The parser recovers and keeps reading, so a cascading error can
        // follow. The FIRST one is the one that names the fault.
        var reported = diagnostics.First(
            d => d.Severity == Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.Equal(Compiler.Diagnostics.DiagnosticCodes.UnexpectedToken, reported.Code);
        Assert.Contains("member name after `.`", reported.Message, System.StringComparison.Ordinal);
        Assert.Equal(2, reported.Location.Line);
        Assert.True(reported.Location.Column > 0, "the column is not populated");
    }
}
