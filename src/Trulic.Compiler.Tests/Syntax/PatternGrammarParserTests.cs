using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// The arm forms of the D16 pattern grammar (#1241) as the parser reads them:
/// <c>Case [name] [payload]</c>, a lowercase name alone, <c>Some</c> without a
/// payload, a type case with type arguments, and a destructure with no head.
/// Each form reads only in an arm pattern; elsewhere it stays the error it was.
/// </summary>
public class PatternGrammarParserTests
{
    private static SyntaxView Arm(string pattern) =>
        ((MatchExpressionSyntax)TrulicParser.ParseExpression($"match s {{ {pattern} => 1 }}")).Arms[0].Pattern!;

    [Fact]
    public void ASignedNumericLiteral_IsOneLiteralPattern()
    {
        var literal = Assert.IsType<LiteralPatternSyntax>(Arm("-1"));
        Assert.Equal(LiteralKind.Integer, literal.LiteralKind);
        Assert.Equal("-1", literal.RawValue);

        var expression = Assert.IsType<UnaryExpressionSyntax>(TrulicParser.ParseExpression("-1"));
        Assert.Equal("1", Assert.IsType<LiteralExpressionSyntax>(expression.Operand).RawValue);

        var comparison = Assert.IsType<ComparisonPatternSyntax>(Arm("> (-1)"));
        Assert.Equal(">", comparison.Operator);
        var comparisonOperand = Assert.IsType<UnaryExpressionSyntax>(comparison.Right);
        Assert.Equal("1", Assert.IsType<LiteralExpressionSyntax>(comparisonOperand.Operand).RawValue);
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
        var unary = Assert.IsType<UnaryPatternSyntax>(Arm(pattern));
        var folded = unary.FoldedSignedLiteral;
        Assert.NotNull(folded);
        Assert.Equal(kind, folded!.Value.Kind);
        Assert.Equal(rawValue, folded.Value.RawValue);
    }

    [Fact]
    public void ASignedNumericLiteral_IsOneLiteralInEveryNestedPatternPosition()
    {
        var positional = Assert.IsType<CasePayloadPatternSyntax>(Arm("Gone(-1)"));
        Assert.Equal("-1", Assert.IsType<LiteralPatternSyntax>(positional.Arguments[0]).RawValue);

        var option = Assert.IsType<SomePatternSyntax>(Arm("Some(-1.5)"));
        Assert.Equal("-1.5", Assert.IsType<LiteralPatternSyntax>(option.Value).RawValue);

        var field = Assert.IsType<RecordPatternSyntax>(Arm("Card { Number: -0xFF }"));
        Assert.Equal("-0xFF", Assert.IsType<LiteralPatternSyntax>(field.Fields[0].Value).RawValue);

        var table = Assert.IsType<TableExpressionSyntax>(
            TrulicParser.ParseExpression("match (n, n) { (-1, _) => 1 }"));
        Assert.Equal("-1", Assert.IsType<LiteralPatternSyntax>(table.Rows[0].Patterns[0]).RawValue);
    }

    [Fact]
    public void ASignedLiteralPattern_SurvivesCompileFixFormatting()
    {
        const string source = """
            module Test.SignedFormat
            pure Pick(n: Integer): Integer {
              return match n { -1 => 5, _ => 7 }
            }
            """;

        var formatted = Formatter.FormatOrThrow(source.ReplaceLineEndings("\n"));
        var match = Assert.IsType<MatchExpressionSyntax>(Assert.IsType<ReturnStatementSyntax>(Assert.Single(
            Assert.IsType<FunctionDeclarationSyntax>(Assert.Single(TrulicParser.Parse(formatted).Declarations))
                .Body!.Statements)).Value);

        Assert.Equal("-1", Assert.IsType<LiteralPatternSyntax>(match.Arms[0].Pattern).RawValue);
        Assert.Equal(formatted, Formatter.FormatOrThrow(formatted), StringComparer.Ordinal);
    }

    [Fact]
    public void ACaseFollowedByALowercaseName_BindsTheValueTheCaseMatches()
    {
        var binding = Assert.IsType<BoundCasePatternSyntax>(Arm("Gone a"));
        Assert.Equal("Gone", Assert.IsType<CasePatternSyntax>(binding.Case).Name);
        Assert.Equal("a", binding.Name);
    }

    [Theory]
    [InlineData("Status.Gone a", typeof(CasePatternSyntax))]
    [InlineData("Gone(5) a", typeof(CasePayloadPatternSyntax))]
    [InlineData("Card { Number: 5 } c", typeof(RecordPatternSyntax))]
    [InlineData("None n", typeof(NonePatternSyntax))]
    [InlineData("Some(5) s", typeof(SomePatternSyntax))]
    public void EveryCaseSpelling_TakesABinding(string pattern, Type caseKind)
    {
        var binding = Assert.IsType<BoundCasePatternSyntax>(Arm(pattern));
        Assert.IsType(caseKind, binding.Case);
    }

    [Fact]
    public void APayloadAfterTheName_IsTheCasesPayload_InTheGrammarsOrder()
    {
        var positional = Assert.IsType<BoundCasePatternSyntax>(Arm("Gone a(5)"));
        Assert.Equal("Gone", Assert.IsType<CasePatternSyntax>(positional.Case).Name);
        Assert.Equal("a", positional.Name);
        Assert.Single(positional.Arguments!);

        var named = Assert.IsType<BoundCasePatternSyntax>(Arm("Card c { Number: n }"));
        Assert.Equal("Card", Assert.IsType<CasePatternSyntax>(named.Case).Name);
        Assert.Equal("c", named.Name);
        Assert.Equal("n", Assert.IsType<NamePatternSyntax>(named.Fields![0].Value).Name);
    }

    /// <summary>A qualified case and a case with type arguments take a named
    /// payload after the name as a bare case does, typed by the head as
    /// written.</summary>
    [Theory]
    [InlineData("Pay.Card c { Number: n }", "Pay.Card")]
    [InlineData("Box<Integer> b { Item: n }", "Box<Integer>")]
    public void ANamedPayloadAfterTheName_IsTypedByTheHeadAsWritten(string pattern, string type)
    {
        var named = Assert.IsType<BoundCasePatternSyntax>(Arm(pattern));
        var head = named.Case switch
        {
            CasePatternSyntax c => c.Spelling(),
            TypeCasePatternSyntax t => t.Type!.Format(),
            _ => throw new InvalidOperationException($"Unexpected case view: {named.Case?.GetType().Name}"),
        };
        Assert.Equal(type, head);
        Assert.Equal("n", Assert.IsType<NamePatternSyntax>(named.Fields![0].Value).Name);
    }

    [Fact]
    public void SomeWithoutAPayload_IsTheCaseOverAnyValue()
    {
        var bare = Assert.IsType<SomePatternSyntax>(Arm("Some"));
        Assert.True(bare.NoPayload);
        Assert.Null(bare.Value);

        var bound = Assert.IsType<BoundCasePatternSyntax>(Arm("Some s"));
        Assert.True(Assert.IsType<SomePatternSyntax>(bound.Case).NoPayload);
    }

    [Fact]
    public void ATypeCaseWithTypeArguments_IsReadInAnArm()
    {
        var bound = Assert.IsType<BoundCasePatternSyntax>(Arm("List<Money> xs"));
        var typeCase = Assert.IsType<TypeCasePatternSyntax>(bound.Case);
        Assert.Equal("List<Money>", typeCase.Type!.Format());

        Assert.IsType<TypeCasePatternSyntax>(Arm("List<Money>"));
        var row = (TableExpressionSyntax)TrulicParser.ParseExpression("match (p, q) { (List<Money>, _) => 1 }");
        Assert.IsType<TypeCasePatternSyntax>(row.Rows[0].Patterns[0]);
    }

    [Fact]
    public void ADestructureWithNoHead_IsReadInAnArm()
    {
        var construct = Assert.IsType<RecordPatternSyntax>(Arm("{ X: 5, Y: _ }"));
        Assert.True(construct.Bare);
        Assert.Equal(2, construct.Fields.Count);
    }

    [Fact]
    public void ALowercaseNameAtTheTop_BindsTheWholeValue_AsTheWildcardCase()
    {
        var top = Assert.IsType<NamePatternSyntax>(Arm("m"));
        Assert.Equal("m", top.Name);

        var arm = ((MatchExpressionSyntax)TrulicParser.ParseExpression("match s { m when m > 1 => 1 }")).Arms[0];
        Assert.IsType<NamePatternSyntax>(arm.Pattern);
        Assert.NotNull(arm.Guard);

        var row = (TableExpressionSyntax)TrulicParser.ParseExpression("match (p, q) { (x, _) => 1 }");
        Assert.IsType<NamePatternSyntax>(row.Rows[0].Patterns[0]);
        Assert.IsType<WildcardPatternSyntax>(row.Rows[0].Patterns[1]);
    }

    [Fact]
    public void ALowercaseNameInAPayload_StaysAName_AndAPascalCaseNameStaysACase()
    {
        var call = Assert.IsType<CasePayloadPatternSyntax>(Arm("Gone(since)"));
        Assert.Equal("since", Assert.IsType<NamePatternSyntax>(call.Arguments[0]).Name);
        var some = Assert.IsType<SomePatternSyntax>(Arm("Some(Online)"));
        Assert.Equal("Online", Assert.IsType<CasePatternSyntax>(some.Value).Name);
        Assert.Equal("Online", Assert.IsType<CasePatternSyntax>(Arm("Online")).Name);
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
        Assert.Equal(formatted, SyntaxSpelling.Spell(Arm(pattern)));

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
              return n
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

    [Theory]
    [InlineData("Integer { \"c\": 3 }")]
    [InlineData("Map { \"c\": 3 }")]
    [InlineData("Paid { By: Map { 1: 2 } }")]
    public void AMapEntry_IsNoFieldOfAPattern(string pattern)
    {
        var error = Assert.Throws<ParseException>(() => Arm(pattern));
        Assert.Contains("a pattern reads the fields of a value, not the entries of a map", error.Message, StringComparison.Ordinal);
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
            {
              return p

              verify "same" {
                (P { X: 1 }) is { X: 1 }
              }
            }
            """);
        Assert.NotNull(module);
    }
}
