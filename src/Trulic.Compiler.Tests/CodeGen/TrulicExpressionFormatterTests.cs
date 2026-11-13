using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.CodeGen;

/// <summary>
/// Tests for the expression-to-source formatter used by the documentation
/// emitters. ASTs are built through the parser so the formatter is exercised
/// against exactly the shapes the parser produces.
/// </summary>
public class TrulicExpressionFormatterTests
{
    private static string Roundtrip(string expression) =>
        TrulicExpressionFormatter.Format(TrulicParser.ParseExpression(expression));

    // -----------------------------------------------------------------------
    // Atoms
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("42", "42")]
    [InlineData("1.50", "1.50")]
    [InlineData("true", "true")]
    [InlineData("false", "false")]
    [InlineData("0x1F", "0x1F")]
    [InlineData("name", "name")]
    [InlineData("None", "None")]
    [InlineData("OrderStatus.Draft", "OrderStatus.Draft")]
    public void Atoms_RoundtripUnchanged(string source, string expected) =>
        Assert.Equal(expected, Roundtrip(source));

    [Fact]
    public void StringLiteral_RewrapsInQuotes() =>
        Assert.Equal("\"hello\"", Roundtrip("\"hello\""));

    [Fact]
    public void StringLiteral_ReescapesEmbeddedQuotes() =>
        Assert.Equal("\"a\\\"b\"", Roundtrip("\"a\\\"b\""));

    [Fact]
    public void Null_FormatsAsEmpty() =>
        Assert.Equal("", TrulicExpressionFormatter.Format(null));

    // -----------------------------------------------------------------------
    // Operators and precedence-driven parenthesization
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("a + b", "a + b")]
    [InlineData("a + b * c", "a + b * c")]
    [InlineData("a == b && c == d", "a == b && c == d")]
    [InlineData("a && b || c", "a && b || c")]
    [InlineData("a > b == c", "a > b == c")]
    public void Binary_NaturalPrecedence_NoParens(string source, string expected) =>
        Assert.Equal(expected, Roundtrip(source));

    /// <summary>
    /// A <c>rounded</c> term renders as written (#749), and every rendering
    /// parses back to the same tree: parentheses appear where the grammar
    /// needs them, beside <c>+</c>, <c>-</c>, a unary operator and a
    /// multiplicative operand.
    /// </summary>
    [Theory]
    [InlineData("chosen rounded HalfEven to 2", "chosen rounded HalfEven to 2")]
    [InlineData("a / b rounded HalfUp by 0.05", "a / b rounded HalfUp by 0.05")]
    [InlineData("share * 100.0 rounded HalfEven to 1", "share * 100.0 rounded HalfEven to 1")]
    [InlineData("(a + b) rounded HalfUp to 2", "(a + b) rounded HalfUp to 2")]
    [InlineData("a + (b rounded HalfUp to 2)", "a + (b rounded HalfUp to 2)")]
    [InlineData("(b rounded HalfUp to 2) - a", "(b rounded HalfUp to 2) - a")]
    [InlineData("(b rounded HalfUp to 2) * 3", "(b rounded HalfUp to 2) * 3")]
    [InlineData("-(b rounded HalfUp to 2)", "-(b rounded HalfUp to 2)")]
    [InlineData("(b rounded HalfUp to 2) rounded Floor to 0", "(b rounded HalfUp to 2) rounded Floor to 0")]
    [InlineData("a < b rounded HalfUp to 2", "a < b rounded HalfUp to 2")]
    public void Rounded_RendersAsWritten_AndParsesBack(string source, string expected)
    {
        var rendered = Roundtrip(source);
        Assert.Equal(expected, rendered);
        Assert.Equal(rendered, Roundtrip(rendered));
    }

    [Theory]
    [InlineData("(a + b) * c", "(a + b) * c")]
    [InlineData("a * (b + c)", "a * (b + c)")]
    [InlineData("(a || b) && c", "(a || b) && c")]
    [InlineData("a - (b - c)", "a - (b - c)")]
    public void Binary_SourceParensThatChangeMeaning_AreReconstructed(string source, string expected) =>
        Assert.Equal(expected, Roundtrip(source));

    [Fact]
    public void Unary_OnIdentifier_NoParens() =>
        Assert.Equal("!flag", Roundtrip("!flag"));

    [Fact]
    public void Unary_OnBinaryOperand_GetsParens() =>
        Assert.Equal("!(a && b)", Roundtrip("!(a && b)"));

    /// <summary>A unary operator over a unary operand is written with parentheses,
    /// the only spelling the grammar accepts, so the quote is what the author
    /// wrote and parses again.</summary>
    [Theory]
    [InlineData("!(!flag)", "!(!flag)")]
    [InlineData("-(-x)", "-(-x)")]
    [InlineData("-(-1)", "-(-1)")]
    [InlineData("!(-x > 0)", "!(-x > 0)")]
    public void Unary_OnUnaryOperand_KeepsTheParenthesesTheAuthorWrote(string source, string expected) =>
        Assert.Equal(expected, Roundtrip(source));

    /// <summary>Why the parentheses stay: a unary operand is a postfix
    /// expression, so these spellings do not parse.</summary>
    [Theory]
    [InlineData("!!flag")]
    [InlineData("- -x")]
    [InlineData("--x")]
    public void Unary_OverAnUnparenthesizedUnary_DoesNotParse(string source) =>
        Assert.Throws<ParseException>(() => TrulicParser.ParseExpression(source));

    [Fact]
    public void UnaryMinus_OnIdentifier() =>
        Assert.Equal("-amount", Roundtrip("-amount"));

    // -----------------------------------------------------------------------
    // Calls, member access, indexing
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("Calculate(a, b)", "Calculate(a, b)")]
    [InlineData("order.Total", "order.Total")]
    [InlineData("items[0]", "items[0]")]
    [InlineData("order.Items[idx]", "order.Items[idx]")]
    [InlineData("OrderError.Invalid(reason)", "OrderError.Invalid(reason)")]
    [InlineData("value.Length", "value.Length")]
    public void CallsAndAccess_Roundtrip(string source, string expected) =>
        Assert.Equal(expected, Roundtrip(source));

    // -----------------------------------------------------------------------
    // Construction, options, lists, with-updates
    // -----------------------------------------------------------------------

    [Theory]
    [InlineData("Some(42)", "Some(42)")]
    [InlineData("[1, 2, 3]", "[1, 2, 3]")]
    [InlineData("[]", "[]")]
    public void OptionsAndLists_Roundtrip(string source, string expected) =>
        Assert.Equal(expected, Roundtrip(source));

    [Fact]
    public void Construct_WithFields() =>
        Assert.Equal("Point { X: 1, Y: 2 }", Roundtrip("Point { X: 1, Y: 2 }"));

    [Fact]
    public void Construct_Empty() =>
        Assert.Equal("Point {}", Roundtrip("Point { }"));

    /// <summary>
    /// A map entry keeps its key as an expression and leaves <c>Path</c> empty
    /// (#729). Rendering the path alone deletes the key, so a reader of the
    /// generated docs saw <c>Map&lt;String, Integer&gt; { : 1 }</c> — a map
    /// with no keys, in the one surface that exists to be read.
    /// </summary>
    [Theory]
    [InlineData("Map<String, Integer> { \"a\": 1 }", "Map<String, Integer> { \"a\": 1 }")]
    [InlineData("Map<String, Integer> { \"a\": 1, \"b\": 2 }", "Map<String, Integer> { \"a\": 1, \"b\": 2 }")]
    [InlineData("Map<Integer, Decimal> { 1: 1.0 }", "Map<Integer, Decimal> { 1: 1.0 }")]
    [InlineData("Map<String, Integer> { }", "Map<String, Integer> {}")]
    public void MapLiteral_KeepsItsKeys(string source, string expected) =>
        Assert.Equal(expected, Roundtrip(source));

    [Fact]
    public void Construct_DottedFieldPath() =>
        Assert.Equal(
            "Order { Audit.UpdatedAt: now }",
            Roundtrip("Order { Audit.UpdatedAt: now }"));

    [Fact]
    public void With_SimpleAssignment() =>
        Assert.Equal(
            "order with { Status: OrderStatus.Paid }",
            Roundtrip("order with { Status: OrderStatus.Paid }"));

    [Fact]
    public void With_IndexedPathAssignment() =>
        Assert.Equal(
            "order with { Items[0].Qty: 5 }",
            Roundtrip("order with { Items[0].Qty: 5 }"));

    [Fact]
    public void With_IndexedPathWithoutTrailingIndex()
    {
        // Mixed segments: first indexed, second plain.
        Assert.Equal(
            "order with { Items[i].Audit.Notes: text }",
            Roundtrip("order with { Items[i].Audit.Notes: text }"));
    }

    // -----------------------------------------------------------------------
    // Fallback placeholder for compound nodes
    // -----------------------------------------------------------------------

    [Fact]
    public void MatchExpression_FallsBackToPlaceholder()
    {
        var formatted = Roundtrip("match x { _ => 1 }");
        Assert.Equal("<MatchExpr>", formatted);
    }

    [Fact]
    public void IfExpression_FallsBackToPlaceholder()
    {
        var formatted = Roundtrip("if (a > b) { a } else { b }");
        Assert.Equal("<IfExpr>", formatted);
    }

    // -----------------------------------------------------------------------
    // Tags
    // -----------------------------------------------------------------------

    [Fact]
    public void FormatTag_PlainTag()
    {
        var tag = new TagApplication("PII", Array.Empty<FieldAssignment>(), new SourceLocation(1, 1));
        Assert.Equal("@PII", TrulicExpressionFormatter.FormatTag(tag));
    }

    [Fact]
    public void FormatTag_WithArguments()
    {
        var location = new SourceLocation(1, 1);
        var args = new[]
        {
            new FieldAssignment(
                new[] { "Level" },
                new LiteralExpr(LiteralKind.Integer, "3", location),
                location),
        };
        var tag = new TagApplication("Sensitive", args, location);
        Assert.Equal("@Sensitive(Level: 3)", TrulicExpressionFormatter.FormatTag(tag));
    }
}
