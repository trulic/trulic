using Trulic.Compiler.Formatting;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// The formatter's public surface at the edges the snapshot corpus cannot
/// reach: the failure results, the argument guards, and fragment formatting
/// across literal spellings and verify pattern items (#440).
/// </summary>
public class FormatterFacadeTests
{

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

    // ---- Literal and verify-row fragments ------------------------------------

    [Theory]
    [InlineData("None", "None")]
    [InlineData("\"a \\\"quoted\\\" \\\\ value\"", "\"a \\\"quoted\\\" \\\\ value\"")]
    [InlineData("42", "42")]
    [InlineData("3.14", "3.14")]
    [InlineData("true", "true")]
    [InlineData("0x48", "0x48")]
    public void EveryLiteralKind_RendersItsSourceSpelling(string source, string expected)
    {
        Assert.Equal(expected, Formatter.FormatExpression(source), StringComparer.Ordinal);

        var moduleSource = $"module M\n\npure F(): Integer {{\n  return {source}\n}}\n";
        var (_, _, tree) = TrulicParser.TryParseWithTree(moduleSource);
        var fn = Trulic.Compiler.Syntax.Views.ModuleSyntax.Of(tree)!.Declarations
            .OfType<Trulic.Compiler.Syntax.Views.FunctionDeclarationSyntax>().Single();
        var expr = ((Trulic.Compiler.Syntax.Views.ReturnStatementSyntax)fn.Body!.Statements[0]).Value!;

        Assert.Equal(expected, Formatter.FormatExpressionNode(expr.Node), StringComparer.Ordinal);
    }

    /// <summary>
    /// In an <c>is { … }</c> expectation, a bare identifier is a predicate
    /// while <c>Field: value</c> is a field equality: both format cleanly and
    /// stay distinct when parsed back.
    /// </summary>
    [Fact]
    public void VerifyPatternItem_BarePredicateAndFieldEquality_FormatAndParseDistinctly()
    {
        Assert.Equal("(1) is { opaque }", Formatter.FormatVerifyRow("(1) is { opaque }", VerifyRowOwner.Function), StringComparer.Ordinal);
        Assert.Equal("(1) is { Total: opaque }", Formatter.FormatVerifyRow("(1) is { Total: opaque }", VerifyRowOwner.Function), StringComparer.Ordinal);

        var bareSource = "module M\n\npure F(): Integer\n{\n  return 1\n\n  verify \"v\" {\n    (1) is { opaque }\n  }\n}\n";
        var (_, _, bareTree) = TrulicParser.TryParseWithTree(bareSource);
        var bareRow = Trulic.Compiler.Syntax.Views.ModuleSyntax.Of(bareTree)!.Declarations
            .OfType<Trulic.Compiler.Syntax.Views.FunctionDeclarationSyntax>().Single()
            .VerifyBlocks.Single().Assertions.Single();
        Assert.Equal("(1) is { opaque }", Formatter.FormatVerifyRowNode(bareRow.Node, VerifyRowOwner.Function), StringComparer.Ordinal);

        Assert.Null(ItemOf("opaque").Value);
        Assert.Equal("opaque", Assert.IsType<NameExpressionSyntax>(ItemOf("opaque").Predicate).Name);

        Assert.Null(ItemOf("Total: opaque").Predicate);
        Assert.NotNull(ItemOf("Total: opaque").Value);
    }

    private static FieldExpectationSyntax ItemOf(string patternItem)
    {
        var source = "module M\n\npure F(): Integer {\n  return 1;\n\n  verify \"v\" {\n    (1) is { "
            + patternItem + " }\n  }\n}\n";
        var module = FormatterCorpus.Parse(source, $"`is {{ {patternItem} }}`");
        return FormatterCorpus.Walk(module).OfType<FieldExpectationSyntax>().Single();
    }
}
