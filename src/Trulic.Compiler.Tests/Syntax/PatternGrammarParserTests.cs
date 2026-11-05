using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// The arm forms of the D16 pattern grammar (#1241) as the parser reads them:
/// <c>Case [name] [payload]</c>, a lowercase name alone, <c>Some</c> without a
/// payload, a type case with type arguments, and a destructure with no head.
/// Each form reads only in an arm pattern; elsewhere it stays the error it was.
/// </summary>
public class PatternGrammarParserTests
{
    private static AstNode Arm(string pattern) =>
        ((MatchExpr)TrulicParser.ParseExpression($"match s {{ {pattern} => 1 }}")).Arms[0].Pattern;

    [Fact]
    public void ASignedNumericLiteral_IsOneLiteralPattern()
    {
        var literal = Assert.IsType<LiteralExpr>(Arm("-1"));
        Assert.Equal(LiteralKind.Integer, literal.Kind);
        Assert.Equal("-1", literal.RawValue);

        var expression = Assert.IsType<UnaryExpr>(TrulicParser.ParseExpression("-1"));
        Assert.Equal("1", Assert.IsType<LiteralExpr>(expression.Operand).RawValue);

        var comparison = Assert.IsType<BinaryExpr>(Arm("> (-1)"));
        var comparisonOperand = Assert.IsType<UnaryExpr>(comparison.Right);
        Assert.Equal("1", Assert.IsType<LiteralExpr>(comparisonOperand.Operand).RawValue);
    }

    [Theory]
    [InlineData("-(-1)")]
    [InlineData("-(-1.5)")]
    [InlineData("-(-0xFF)")]
    public void AParenthesizedSignedLiteral_CannotAcquireASecondSign(string pattern)
    {
        var error = Assert.Throws<ParseException>(() => Arm(pattern));

        Assert.Contains("signed numeric literal pattern", error.Message, StringComparison.Ordinal);
        Assert.Equal(1, error.Line);
        Assert.Equal(11, error.Column);
    }

    [Theory]
    [InlineData("-(1)", LiteralKind.Integer, "-1")]
    [InlineData("-(1.5)", LiteralKind.Decimal, "-1.5")]
    [InlineData("-(0xFF)", LiteralKind.HexByte, "-0xFF")]
    public void ParenthesesAroundAnUnsignedLiteral_AreTransparentToTheSign(
        string pattern, LiteralKind kind, string rawValue)
    {
        var literal = Assert.IsType<LiteralExpr>(Arm(pattern));

        Assert.Equal(kind, literal.Kind);
        Assert.Equal(rawValue, literal.RawValue);
    }

    [Fact]
    public void ASignedNumericLiteral_IsOneLiteralInEveryNestedPatternPosition()
    {
        var positional = Assert.IsType<CallExpr>(Arm("Gone(-1)"));
        Assert.Equal("-1", Assert.IsType<LiteralExpr>(positional.Arguments[0]).RawValue);

        var option = Assert.IsType<SomeExpr>(Arm("Some(-1.5)"));
        Assert.Equal("-1.5", Assert.IsType<LiteralExpr>(option.Value).RawValue);

        var field = Assert.IsType<ConstructExpr>(Arm("Card { Number: -0xFF }"));
        Assert.Equal("-0xFF", Assert.IsType<LiteralExpr>(field.Assignments[0].Value).RawValue);

        var table = Assert.IsType<TableExpr>(
            TrulicParser.ParseExpression("table (n) { (-1) => 1 }"));
        Assert.Equal("-1", Assert.IsType<LiteralExpr>(table.Rows[0].Patterns[0]).RawValue);
    }

    [Fact]
    public void ASignedLiteralPattern_SurvivesCompileFixFormatting()
    {
        const string source = """
            module Test.SignedFormat
            pure Pick(n: Integer): Integer {
              return match n { -1 => 5, _ => 7 };
            }
            """;

        var formatted = Formatter.FormatOrThrow(source.ReplaceLineEndings("\n"));
        var match = Assert.IsType<MatchExpr>(Assert.IsType<ReturnStatement>(Assert.Single(
            Assert.IsType<FunctionDecl>(Assert.Single(TrulicParser.Parse(formatted).Declarations))
                .Body!.Statements)).Value);

        Assert.Equal("-1", Assert.IsType<LiteralExpr>(match.Arms[0].Pattern).RawValue);
        Assert.Equal(formatted, Formatter.FormatOrThrow(formatted), StringComparer.Ordinal);
    }

    [Fact]
    public void ACaseFollowedByALowercaseName_BindsTheValueTheCaseMatches()
    {
        var binding = Assert.IsType<BindingPattern>(Arm("Gone a"));
        Assert.Equal("Gone", Assert.IsType<IdentifierExpr>(binding.Case).Name);
        Assert.Equal("a", binding.Name.Name);
    }

    [Theory]
    [InlineData("Status.Gone a", typeof(QualifiedIdentifierExpr))]
    [InlineData("Gone(5) a", typeof(CallExpr))]
    [InlineData("Card { Number: 5 } c", typeof(ConstructExpr))]
    [InlineData("None n", typeof(NoneExpr))]
    [InlineData("Some(5) s", typeof(SomeExpr))]
    public void EveryCaseSpelling_TakesABinding(string pattern, Type caseKind)
    {
        var binding = Assert.IsType<BindingPattern>(Arm(pattern));
        Assert.IsType(caseKind, binding.Case);
    }

    [Fact]
    public void APayloadAfterTheName_IsTheCasesPayload_InTheGrammarsOrder()
    {
        var positional = Assert.IsType<BindingPattern>(Arm("Gone a(5)"));
        var call = Assert.IsType<CallExpr>(positional.Case);
        Assert.Equal("Gone", Assert.IsType<IdentifierExpr>(call.Target).Name);
        Assert.Single(call.Arguments);

        var named = Assert.IsType<BindingPattern>(Arm("Card c { Number: n }"));
        var construct = Assert.IsType<ConstructExpr>(named.Case);
        Assert.Equal("Card", construct.Type.Name);
        Assert.Equal("c", named.Name.Name);
        Assert.Equal("n", Assert.IsType<IdentifierExpr>(construct.Assignments[0].Value).Name);
    }

    /// <summary>A qualified case and a case with type arguments take a named
    /// payload after the name as a bare case does, typed by the head as
    /// written.</summary>
    [Theory]
    [InlineData("Pay.Card c { Number: n }", "Pay.Card")]
    [InlineData("Box<Integer> b { Item: n }", "Box<Integer>")]
    public void ANamedPayloadAfterTheName_IsTypedByTheHeadAsWritten(string pattern, string type)
    {
        var named = Assert.IsType<BindingPattern>(Arm(pattern));
        var construct = Assert.IsType<ConstructExpr>(named.Case);
        Assert.Equal(type, construct.Type.Format());
        Assert.Equal("n", Assert.IsType<IdentifierExpr>(construct.Assignments[0].Value).Name);
    }

    [Fact]
    public void SomeWithoutAPayload_IsTheCaseOverAnyValue()
    {
        var bare = Assert.IsType<SomeExpr>(Arm("Some"));
        Assert.True(bare.NoPayload);
        Assert.Equal("_", Assert.IsType<IdentifierExpr>(bare.Value).Name);

        var bound = Assert.IsType<BindingPattern>(Arm("Some s"));
        Assert.True(Assert.IsType<SomeExpr>(bound.Case).NoPayload);
    }

    [Fact]
    public void ATypeCaseWithTypeArguments_IsReadInAnArm()
    {
        var bound = Assert.IsType<BindingPattern>(Arm("List<Money> xs"));
        var typeCase = Assert.IsType<TypeCasePattern>(bound.Case);
        Assert.Equal("List<Money>", typeCase.Type.Format());

        Assert.IsType<TypeCasePattern>(Arm("List<Money>"));
        var row = (TableExpr)TrulicParser.ParseExpression("table (p) { (List<Money>, _) => 1 }");
        Assert.IsType<TypeCasePattern>(row.Rows[0].Patterns[0]);
    }

    [Fact]
    public void ADestructureWithNoHead_IsReadInAnArm()
    {
        var construct = Assert.IsType<ConstructExpr>(Arm("{ X: 5, Y: _ }"));
        Assert.True(construct.Bare);
        Assert.Equal(2, construct.Assignments.Count);
    }

    [Fact]
    public void ALowercaseNameAtTheTop_BindsTheWholeValue_AsTheWildcardCase()
    {
        var top = Assert.IsType<BindingPattern>(Arm("m"));
        Assert.Equal("_", Assert.IsType<IdentifierExpr>(top.Case).Name);
        Assert.Equal("m", top.Name.Name);

        var arm = ((MatchExpr)TrulicParser.ParseExpression("match s { m when m > 1 => 1 }")).Arms[0];
        Assert.IsType<BindingPattern>(arm.Pattern);
        Assert.NotNull(arm.Guard);

        var row = (TableExpr)TrulicParser.ParseExpression("table (p, q) { (x, _) => 1 }");
        Assert.IsType<BindingPattern>(row.Rows[0].Patterns[0]);
        Assert.IsType<IdentifierExpr>(row.Rows[0].Patterns[1]);
    }

    [Fact]
    public void ALowercaseNameInAPayload_StaysAName_AndAPascalCaseNameStaysACase()
    {
        var call = Assert.IsType<CallExpr>(Arm("Gone(since)"));
        Assert.Equal("since", Assert.IsType<IdentifierExpr>(call.Arguments[0]).Name);
        var some = Assert.IsType<SomeExpr>(Arm("Some(Online)"));
        Assert.Equal("Online", Assert.IsType<IdentifierExpr>(some.Value).Name);
        Assert.Equal("Online", Assert.IsType<IdentifierExpr>(Arm("Online")).Name);
    }

    [Theory]
    [InlineData("Gone a", "Gone a")]
    [InlineData("Gone a(5)", "Gone a(5)")]
    [InlineData("Card c { Number: n }", "Card c { Number: n }")]
    [InlineData("Some s", "Some s")]
    [InlineData("Some", "Some")]
    [InlineData("List<Money> xs", "List<Money> xs")]
    [InlineData("{ X: 5 }", "{ X: 5 }")]
    [InlineData("m", "m")]
    [InlineData("-1", "-1")]
    [InlineData("Some(-1.5)", "Some(-1.5)")]
    public void EveryForm_FormatsAsWritten(string pattern, string formatted) =>
        Assert.Equal(formatted, TrulicExpressionFormatter.Format(Arm(pattern)));

    // ---- error paths: each form is an arm form only ------------------------

    [Theory]
    [InlineData("let v = Gone a;")]
    [InlineData("let v = Some;")]
    [InlineData("let v = Card c { Number: 1 };")]
    public void OutsideAnArm_TheFormsStayErrors(string statement)
    {
        var (_, diagnostics) = TrulicParser.TryParse($$"""
            module Test.Outside

            pure F(n: Integer): Integer {
              {{statement}}
              return n;
            }
            """);
        Assert.NotEmpty(diagnostics);
    }

    [Fact]
    public void ALowercaseHead_TakesNoBinding()
    {
        // `a b` is no case and a name: a lowercase head binds alone.
        Assert.Throws<ParseException>(() => Arm("a b"));
    }

    [Fact]
    public void AComparisonOperand_IsAValue_NotAnArmPattern()
    {
        Assert.Throws<ParseException>(() => Arm(">= Gone a"));
        Assert.Throws<ParseException>(() => Arm(">= (List<Money>)"));
    }

    [Fact]
    public void AnIsExpectation_KeepsItsOwnBraces()
    {
        // `is { … }` items are a pattern position but not an arm: a nested
        // headless block there is the expectation's own syntax, not a D16
        // destructure.
        var module = TrulicParser.Parse("""
            module Test.Is

            shape P {
              X: Integer
            }

            pure F(p: P): P
              verify "same" {
                (P { X: 1 }) is { X: 1 }
              }
            {
              return p;
            }
            """);
        Assert.NotNull(module);
    }
}
