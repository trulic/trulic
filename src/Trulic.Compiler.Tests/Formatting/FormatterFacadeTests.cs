using Trulic.Compiler.Ast;
using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// The formatter's public surface at the edges the snapshot corpus cannot
/// reach: the failure results, the argument guards, and the node-level entry
/// points that accept a SYNTHESIZED tree (#440). <c>FormatExpression</c> and
/// <c>FormatParsed</c> take any <see cref="AstNode"/> a caller builds — the
/// <c>if</c>-reject rewrite (#209) hands over an extracted condition — so the
/// builder's fallback arms are reachable API behaviour, not dead code, and
/// what they print is pinned here rather than assumed.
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
        var lex = Lexer.Tokenize("module M\n");
        var module = TrulicParser.Parse("module M\n");

        Assert.Throws<ArgumentNullException>(() => Formatter.Format((string)null!));
        Assert.Throws<ArgumentNullException>(() => Formatter.Format((Trulic.Compiler.Syntax.Tree.SyntaxTree)null!));
        Assert.Throws<ArgumentNullException>(() => Formatter.FormatOrThrow(null!));
        Assert.Throws<ArgumentNullException>(() => Formatter.FormatExpression(null!));
        Assert.Throws<ArgumentNullException>(() => Formatter.FormatParsed(null!, lex, module));
        Assert.Throws<ArgumentNullException>(() => Formatter.FormatParsed("module M\n", null!, module));
        Assert.Throws<ArgumentNullException>(() => Formatter.FormatParsed("module M\n", lex, null!));
    }

    [Fact]
    public void FormatParsed_ReusesTheSuppliedTree_WithoutReparsing()
    {
        var source = "module M\ntrait A { X: Integer }\n";
        var lex = Lexer.Tokenize(source);
        var module = TrulicParser.Parse(source);

        var result = Formatter.FormatParsed(source, lex, module, new FormattingOptions(100, IndentStyle.Spaces2));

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

        Assert.Equal("None", Formatter.FormatExpression(literal), StringComparer.Ordinal);
    }

    [Theory]
    [InlineData(LiteralKind.String, "a \"quoted\" \\ value", "\"a \\\"quoted\\\" \\\\ value\"")]
    [InlineData(LiteralKind.Integer, "42", "42")]
    [InlineData(LiteralKind.Decimal, "3.14", "3.14")]
    [InlineData(LiteralKind.Boolean, "true", "true")]
    [InlineData(LiteralKind.HexByte, "0x48", "0x48")]
    public void EveryLiteralKind_RendersItsSourceSpelling(LiteralKind kind, string raw, string expected)
    {
        Assert.Equal(expected, Formatter.FormatExpression(new LiteralExpr(kind, raw, Origin)), StringComparer.Ordinal);
    }

    /// <summary>
    /// A node kind the expression builder has no case for renders as a comment
    /// marker naming it. That is deliberately NOT valid source: a caller that
    /// hands over an unformattable node gets something a reader can see, and
    /// <c>NoCorpusOutput_FallsBackToTheUnsupportedNodeMarker</c>
    /// asserts no real file ever contains one.
    /// </summary>
    [Fact]
    public void UnsupportedExpressionNode_RendersAsANamedMarker()
    {
        var block = new Block(Array.Empty<AstNode>(), null, Origin);

        Assert.Equal("/* unsupported expr: Block */", Formatter.FormatExpression(block), StringComparer.Ordinal);
    }

    [Fact]
    public void UnsupportedDeclarationNode_RendersAsANamedMarker()
    {
        var stray = new ImportDecl("Stray.Path", null, Array.Empty<string>(), Origin);
        var module = new ModuleDecl(
            "M", Array.Empty<ImportDecl>(), new AstNode[] { stray }, null, Origin);

        var result = Formatter.FormatParsed("module M\n", Lexer.Tokenize("module M\n"), module);

        Assert.Equal(
            "module M\n\n/* unsupported declaration: ImportDecl */\n",
            result.Output,
            StringComparer.Ordinal);
    }

    /// <summary>
    /// A colon-bound item whose predicate is not a comparison cannot be
    /// factored, and the parser never builds one. The builder declines to the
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
        var function = new FunctionDecl(
            FunctionKind.Pure, "F", Array.Empty<ParamDecl>(), new TypeRef("Integer", Array.Empty<TypeRef>(), Origin),
            null, Array.Empty<string>(), Array.Empty<CheckClause>(),
            new[] { new VerifyBlock("v", new[] { assertion }, Array.Empty<string>(), Origin) },
            null, null, Array.Empty<string>(), Origin);
        var module = new ModuleDecl(
            "M", Array.Empty<ImportDecl>(), new AstNode[] { function }, null, Origin);

        var result = Formatter.FormatParsed("module M\n", Lexer.Tokenize("module M\n"), module,
            new FormattingOptions(100, IndentStyle.Spaces2));

        Assert.Equal(
            "module M\n\npure F(): Integer\n  verify \"v\" {\n    (1) is { opaque }\n  }\n",
            result.Output,
            StringComparer.Ordinal);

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
