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
}
