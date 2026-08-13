using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Patterns;

/// <summary>
/// Locks the leading-operator comparison-pattern predicate shared by the
/// transition analyzer, UFCS rewriter, and doc builder (#289). Only the four
/// relational operators the parser synthesizes count; a user-authored binary
/// such as <c>_ + 1</c> or <c>_ == 1</c> must not be misclassified.
/// </summary>
public class ComparisonPatternsTests
{
    // Comparison patterns are only valid in pattern position (#483), so build
    // them through the pattern entry point rather than the general expression one.
    private static AstNode ParseExpr(string source) =>
        TrulicParser.ParsePattern(source);

    [Theory]
    [InlineData(">= 100")]
    [InlineData("> 100")]
    [InlineData("<= 100")]
    [InlineData("< 100")]
    public void LeadingRelationalOperator_IsComparisonPattern(string source)
    {
        Assert.True(ComparisonPatterns.IsLeadingOperatorPattern(ParseExpr(source)));
    }

    [Theory]
    [InlineData("_ + 1")]   // arithmetic over the wildcard identifier
    [InlineData("_ == 1")]  // equality is a literal pattern, never `_ ==`
    [InlineData("_ != 1")]
    [InlineData("100")]     // bare literal pattern
    public void NonRelationalBinaryOrLiteral_IsNotComparisonPattern(string source)
    {
        Assert.False(ComparisonPatterns.IsLeadingOperatorPattern(ParseExpr(source)));
    }

    [Theory]
    [InlineData("<", true)]
    [InlineData("<=", true)]
    [InlineData(">", true)]
    [InlineData(">=", true)]
    [InlineData("==", false)]
    [InlineData("!=", false)]
    [InlineData("+", false)]
    public void IsRelationalOperator_MatchesTheFourRelationalOperators(string op, bool expected)
    {
        Assert.Equal(expected, ComparisonPatterns.IsRelationalOperator(op));
    }

    [Theory]
    [InlineData("<", true)]
    [InlineData("<=", true)]
    [InlineData(">", true)]
    [InlineData(">=", true)]
    [InlineData("==", true)]
    [InlineData("!=", true)]
    [InlineData("+", false)]
    [InlineData("&&", false)]
    public void IsFieldComparisonOperator_AddsEqualityToTheRelationalFour(string op, bool expected)
    {
        Assert.Equal(expected, ComparisonPatterns.IsFieldComparisonOperator(op));
    }

    /// <summary>The leading form carries the OPERAND, so a printer cannot reach
    /// it and then take a different term.</summary>
    [Fact]
    public void AsLeadingOperatorPattern_CarriesTheOperator_AndTheOperand()
    {
        var form = ComparisonPatterns.AsLeadingOperatorPattern(ParseExpr(">= 100"));
        Assert.NotNull(form);
        Assert.Equal(">=", form!.Value.Operator);
        Assert.Equal("100", Assert.IsType<LiteralExpr>(form.Value.Operand).RawValue);

        Assert.Null(ComparisonPatterns.AsLeadingOperatorPattern(ParseExpr("_ + 1")));
    }

    /// <summary>
    /// A chain entry the bound field does not root keeps both operands. This is
    /// the decision that lost a term: <c>Total: &gt; 30.00 &amp;&amp; x + y</c>
    /// printed <c>&gt; 30.00 &amp;&amp; + y</c>.
    /// </summary>
    [Theory]
    [InlineData("> 30.00", 1, "> ")]
    [InlineData("> 30.00 && < 100.00", 2, "> < ")]
    [InlineData("> 30.00 && Total < 100.00", 2, "> < ")]
    [InlineData("> 30.00 && x + y", 2, "> -")]
    [InlineData("> 30.00 && Total + y", 2, "> -")]
    [InlineData("> 30.00 || flag", 2, "> -")]
    public void FieldExpectationEntries_FactorsOnlyTheEntriesTheFieldRoots(
        string expectation, int entries, string operators)
    {
        var predicate = PredicateOf("Total", expectation);
        var factored = ComparisonPatterns.FieldExpectationEntries(predicate, ["Total"]);

        Assert.NotNull(factored);
        Assert.Equal(entries, factored!.Count);
        Assert.Equal(
            operators,
            string.Concat(factored.Select(e => e.Comparison is { } c ? c.Operator + " " : "-")));
    }

    /// <summary>A predicate the colon form never builds is declined outright,
    /// rather than answered with a form that reads back differently.</summary>
    [Fact]
    public void FieldExpectationEntries_DeclinesAPredicateTheColonFormNeverBuilds()
    {
        var opaque = TrulicParser.ParseExpression("opaque");
        Assert.Null(ComparisonPatterns.FieldExpectationEntries(opaque, ["Total"]));
    }

    /// <summary>
    /// The parser's half of the "only the last entry may keep both operands"
    /// rule. A conjunct that does not OPEN with a comparison operator is read by
    /// <c>ParseExpr</c>, which swallows the rest of the chain — so it lands on
    /// the right of the LAST connector and can never sit in the middle of the
    /// fold. This is why no source spelling reaches the guard below.
    /// </summary>
    [Fact]
    public void TheColonChain_SwallowsTheRestOfTheChainIntoAnUnfactoredConjunct()
    {
        var entries = ComparisonPatterns.FieldExpectationEntries(
            PredicateOf("Total", "> 1 && x && Total < 2"), ["Total"]);

        // Two entries, not three: `x` took `Total < 2` with it.
        Assert.NotNull(entries);
        Assert.Equal(2, entries!.Count);
        Assert.NotNull(entries[0].Comparison);
        Assert.Null(entries[1].Comparison);
        Assert.Equal("&&", Assert.IsType<BinaryExpr>(entries[1].Whole).Operator);
    }

    /// <summary>
    /// The guard itself, on the tree it exists for. No source reaches it — see
    /// the test above — so the shape is built directly, which is what a public
    /// entry point has to survive. Answering it would print
    /// <c>Total: &gt; 1 &amp;&amp; x &amp;&amp; &lt; 2</c>, and the colon chain
    /// reads that back as <c>Total &gt; 1 &amp;&amp; (x &amp;&amp; Total &lt; 2)</c>
    /// — a different tree.
    /// </summary>
    [Fact]
    public void FieldExpectationEntries_DeclinesAnUnfactoredEntryThatIsNotLast()
    {
        var at = new SourceLocation(1, 1);
        BinaryExpr And(AstNode left, AstNode right) =>
            new(left, "&&", right, at);

        var comparison = TrulicParser.ParseExpression("Total > 1");
        var unfactored = TrulicParser.ParseExpression("x");
        var trailing = TrulicParser.ParseExpression("Total < 2");

        // ((Total > 1 && x) && Total < 2): the unfactored entry is in the MIDDLE
        // of a left fold.
        Assert.Null(ComparisonPatterns.FieldExpectationEntries(
            And(And(comparison, unfactored), trailing), ["Total"]));

        // The same three conjuncts with the unfactored one LAST are answered.
        var lawful = ComparisonPatterns.FieldExpectationEntries(
            And(And(comparison, trailing), unfactored), ["Total"]);
        Assert.NotNull(lawful);
        Assert.Equal(3, lawful!.Count);
        Assert.Null(lawful[2].Comparison);
    }

    /// <summary>The block path is read back out of the paths its entries share,
    /// because the parser keeps no record of where the block was.</summary>
    [Fact]
    public void AsNestedExpectation_ReadsTheBlockPathBackOutOfItsEntries()
    {
        var nested = ComparisonPatterns.AsNestedExpectation(
            PredicateOf("Line", "{ Qty: > 0, Price: > 0.00 }"));

        Assert.NotNull(nested);
        Assert.Equal(["Line"], nested!.Path);
        Assert.Equal(["Qty", "Price"], nested.Entries.Select(e => string.Join(".", e.Path)));
    }

    /// <summary>The block fold and an entry's own chain share the
    /// <c>&amp;&amp;</c> operator, so an entry that carries a chain tail must
    /// not be split into two entries.</summary>
    [Fact]
    public void AsNestedExpectation_KeepsAChainTailInsideItsEntry()
    {
        var nested = ComparisonPatterns.AsNestedExpectation(
            PredicateOf("Line", "{ Qty: > 0 && x + y }"));

        Assert.NotNull(nested);
        var entry = Assert.Single(nested!.Entries);
        Assert.Equal("Qty", string.Join(".", entry.Path));
        Assert.Equal(2, entry.Expectation.Count);
    }

    /// <summary>
    /// An entry may carry a sub-path of its own, so the FIRST entry's path does
    /// not say where the block ends. Reading the block off it alone left every
    /// sibling outside the block, and the whole expectation then printed as a
    /// bare conjunction that TRULIC2068 refuses.
    /// </summary>
    [Theory]
    // The block ends where the entries stop agreeing.
    [InlineData("{ Detail.Qty: 2, Price: 3 }", "Line", "Detail.Qty|Price")]
    [InlineData("{ Detail.Qty: 2, Price: 3, Other: 4 }", "Line", "Detail.Qty|Price|Other")]
    [InlineData("{ Sub.Qty: > 0, Other.Qty: > 0, Other.Price: > 0 }", "Line", "Sub.Qty|Other.Qty|Other.Price")]
    // Siblings that share a sub-path share it with the block too.
    [InlineData("{ Detail.Qty: > 0, Detail.Price: > 0 }", "Line.Detail", "Qty|Price")]
    [InlineData("{ Qty: > 0, Price: > 0 }", "Line", "Qty|Price")]
    public void AsNestedExpectation_ReadsTheBlockPathOffEveryEntry(
        string block, string path, string entries)
    {
        var nested = ComparisonPatterns.AsNestedExpectation(PredicateOf("Line", block));

        Assert.NotNull(nested);
        Assert.Equal(path, string.Join(".", nested!.Path));
        Assert.Equal(entries, string.Join("|", nested.Entries.Select(e => string.Join(".", e.Path))));
    }

    /// <summary>The predicate a colon-bound <c>is { }</c> item carries.</summary>
    private static AstNode PredicateOf(string path, string expectation)
    {
        var source = "module M\n\npure F(): Integer\n  verify \"v\" {\n    (1) is { "
            + path + ": " + expectation + " }\n  }\n{ return 1; }\n";
        var lex = Lexer.Tokenize(source);
        Assert.Empty(lex.Diagnostics);
        var (module, diagnostics) = Compiler.Syntax.Parsing.Parser.ParseModule(lex.Tokens);
        Assert.Empty(diagnostics);

        var function = module!.Declarations.OfType<FunctionDecl>().Single();
        var item = function.VerifyBlocks.Single().Assertions.Single().Expected.PatternItems!.Single();
        return item.Predicate!;
    }
}
