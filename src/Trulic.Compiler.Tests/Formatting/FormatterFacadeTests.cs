using Trulic.Compiler.Ast;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// The formatter's public surface at the edges the snapshot corpus cannot
/// reach: the failure results, the argument guards, and the fragments of a
/// SYNTHESIZED node (#440). A caller can spell any <see cref="AstNode"/> it
/// builds with <see cref="AstFragmentText"/> — the <c>if</c>-reject rewrite
/// (#209) hands over an extracted condition — so its fallback arms are
/// reachable behaviour, and what the fragment entries print for them is
/// pinned here rather than assumed.
/// </summary>
public class FormatterFacadeTests
{
    private static readonly SourceLocation Origin = new(1, 1);

    [Fact]
    public void LexError_ReturnsNoOutput_WithTheLexerDiagnostic()
    {
        var result = Formatter.Format("module M\ntype T: String # bad\n");

        Assert.Null(result.Output);
        Assert.False(result.Success);
        Assert.NotEmpty(result.Diagnostics);
        Assert.Contains("Unexpected character", result.Diagnostics[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SuccessfulFormat_ReportsSuccess()
    {
        var result = Formatter.Format("module M\n");

        Assert.True(result.Success);
        Assert.Equal("module M\n", result.Output, StringComparer.Ordinal);
    }

    [Fact]
    public void SourceWithNoNewlineAtAll_GetsTheDefaultLineFeed()
    {
        Assert.Equal("module M\n", Formatter.FormatOrThrow("module M"), StringComparer.Ordinal);
    }

    [Fact]
    public void FormatOrThrow_OnAParseFailure_ThrowsWithTheFirstDiagnostic()
    {
        var error = Assert.Throws<InvalidOperationException>(
            () => Formatter.FormatOrThrow("module M\ntrait {{{ broken"));

        Assert.StartsWith("Cannot format source: ", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NullArguments_AreRejected()
    {
        Assert.Throws<ArgumentNullException>(() => Formatter.Format((string)null!));
        Assert.Throws<ArgumentNullException>(() => Formatter.Format((Trulic.Compiler.Syntax.Tree.SyntaxTree)null!));
        Assert.Throws<ArgumentNullException>(() => Formatter.FormatOrThrow(null!));
        Assert.Throws<ArgumentNullException>(() => Formatter.FormatExpression(null!));
    }

    [Fact]
    public void FormatOfATree_UsesTheSuppliedTree_WithoutReparsing()
    {
        var source = "module M\ntrait A { X: Integer }\n";
        var (_, _, tree) = TrulicParser.TryParseWithTree(source);

        var result = Formatter.Format(tree, new FormattingOptions(100, IndentStyle.Spaces2));

        Assert.Equal("module M\n\ntrait A {\n  X: Integer\n}\n", result.Output, StringComparer.Ordinal);
        Assert.Empty(result.Diagnostics);
    }

    // ---- Synthesized nodes ---------------------------------------------------

    /// <summary>
    /// <c>None</c> reaches the AST as a <see cref="NoneExpr"/> when parsed, so
    /// the literal spelling is only produced by a caller that builds the node.
    /// It still has to render as source rather than as a raw value.
    /// </summary>
    [Fact]
    public void SynthesizedNoneLiteral_RendersAsTheNoneKeyword()
    {
        var literal = new LiteralExpr(LiteralKind.None, "whatever the raw value says", Origin);

        Assert.Equal("None", Formatter.FormatExpression(AstFragmentText.Expression(literal)), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData(LiteralKind.String, "a \"quoted\" \\ value", "\"a \\\"quoted\\\" \\\\ value\"")]
    [InlineData(LiteralKind.Integer, "42", "42")]
    [InlineData(LiteralKind.Decimal, "3.14", "3.14")]
    [InlineData(LiteralKind.Boolean, "true", "true")]
    [InlineData(LiteralKind.HexByte, "0x48", "0x48")]
    public void EveryLiteralKind_RendersItsSourceSpelling(LiteralKind kind, string raw, string expected)
    {
        Assert.Equal(expected, Formatter.FormatExpression(AstFragmentText.Expression(new LiteralExpr(kind, raw, Origin))), StringComparer.Ordinal);
    }

    /// <summary>
    /// A node kind <see cref="AstFragmentText"/> has no expression case for
    /// spells as a comment marker naming it. That is deliberately NOT an
    /// expression, so the fragment entry gives the text back as it is: a
    /// caller that hands over an unformattable node gets something a reader
    /// can see.
    /// </summary>
    [Fact]
    public void UnsupportedExpressionNode_RendersAsANamedMarker()
    {
        var block = new Block(Array.Empty<AstNode>(), null, Origin);

        Assert.Equal("/* unsupported expr: Block */", Formatter.FormatExpression(AstFragmentText.Expression(block)), StringComparer.Ordinal);
    }

    /// <summary>
    /// A colon-bound item whose predicate is not a comparison cannot be
    /// factored, and the parser never builds one. The spelling declines to the
    /// BARE form, which keeps the predicate a predicate: the colon form would
    /// re-parse as a <c>Field: value</c> equality, moving the expression into
    /// the <c>Field</c> slot and leaving <c>Predicate</c> null. Losing the
    /// colon is a layout change; losing the slot is a different program.
    /// </summary>
    [Fact]
    public void ColonBoundPatternItem_WithANonComparisonPredicate_DeclinesToTheBareForm()
    {
        var item = new VerifyPatternItem(null, new IdentifierExpr("opaque", Origin), Origin)
        {
            ColonBound = true,
            BoundPath = new[] { "Total" },
        };
        var assertion = new VerifyAssertion(
            new AstNode[] { new LiteralExpr(LiteralKind.Integer, "1", Origin) },
            new VerifyExpectation(null, new[] { item }, null, null, null, Origin),
            Origin);
        Assert.Equal("(1) is { opaque }", Formatter.FormatVerifyRow(AstFragmentText.VerifyRow(assertion, VerifyRowOwner.Function)), StringComparer.Ordinal);

        // The reason the bare form is the safe decline, measured on real
        // source: it keeps the expression a predicate, and the colon form does
        // not — it re-parses as a `Field: value` equality.
        Assert.Null(ItemOf("opaque").Field);
        Assert.Equal("opaque", Assert.IsType<IdentifierExpr>(ItemOf("opaque").Predicate).Name);

        Assert.Null(ItemOf("Total: opaque").Predicate);
        Assert.NotNull(ItemOf("Total: opaque").Field);
    }

    private static VerifyPatternItem ItemOf(string patternItem)
    {
        var source = "module M\n\npure F(): Integer\n  verify \"v\" {\n    (1) is { "
            + patternItem + " }\n  }\n{ return 1; }\n";
        var module = FormatterCorpus.Parse(source, $"`is {{ {patternItem} }}`");
        return FormatterCorpus.Walk(module).OfType<VerifyPatternItem>().Single();
    }
}
