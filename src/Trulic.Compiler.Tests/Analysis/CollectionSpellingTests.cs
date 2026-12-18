using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

public sealed class CollectionSpellingTests
{
    [Fact]
    public void OnlyResolvedCollectionMembersChange()
    {
        const string before = """
            module Test.Collections
            shape Ends { Head: Integer, Last: Integer }
            pure Last(n: Integer): Integer { return n }
            pure Check(xs: List<Integer>, ends: Ends): Boolean {
              let a = xs.Head
              let b = xs.Reverse.Last
              return xs.exists(x => x == ends.Head) && xs.some(x => x == Last(ends.Last))
                && xs.every(x => x >= 0) && xs.forall(x => x >= 0) && a == b
            }
            """;
        const string after = """
            module Test.Collections
            shape Ends { Head: Integer, Last: Integer }
            pure Last(n: Integer): Integer { return n }
            pure Check(xs: List<Integer>, ends: Ends): Boolean {
              let a = xs.FirstOrNone
              let b = xs.Reverse.LastOrNone
              return xs.any(x => x == ends.Head) && xs.any(x => x == Last(ends.Last))
                && xs.all(x => x >= 0) && xs.all(x => x >= 0) && a == b
            }
            """;

        Assert.Equal(new MemberSpellingRewriter.RewriteResult(after, 6), MemberSpellingRewriter.Rewrite(before));
        Assert.Equal(new MemberSpellingRewriter.RewriteResult(after, 0), MemberSpellingRewriter.Rewrite(after));
    }

    [Theory]
    [InlineData("xs.Head", "FirstOrNone", 14)]
    [InlineData("xs.firstOrNone", "FirstOrNone", 14)]
    [InlineData("xs.lastOrNone", "LastOrNone", 14)]
    [InlineData("xs.Last", "LastOrNone", 14)]
    [InlineData("xs.Reverse.Head.Value", "FirstOrNone", 22)]
    [InlineData("xs.filter(x => true).Last", "LastOrNone", 32)]
    [InlineData("xs.exists(x => true)", "any", 14)]
    [InlineData("xs.some(x => true)", "any", 14)]
    [InlineData("xs.every(x => true)", "all", 14)]
    [InlineData("xs.forall(x => true)", "all", 14)]
    public void ReportsTheMemberToken(string expression, string replacement, int column)
    {
        var source = $$"""
            module Test.Report
            pure Check(xs: List<Integer>): Boolean {
              let a = {{expression}}
              return a == a
            }
            """;
        var analysis = SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]);
        var diagnostic = Assert.Single(analysis.Diagnostics, d => d.Code == DiagnosticCodes.MemberSpelling);
        Assert.Equal(new SourceLocation(3, column), diagnostic.Location);
        var name = diagnostic.Found!;
        Assert.Equal(name.Length, diagnostic.Length);
        Assert.Equal(name, source.Split('\n')[2].Substring(column - 1, name.Length));
        var form = replacement is "any" or "all" ? "a call with a predicate" : "a value written without parentheses";
        Assert.Equal($"`{name}` is now spelled `{replacement}`, {form}. `trulic compile fix` renames it.", diagnostic.Message);
    }

    [Theory]
    [InlineData("missing.Head")]
    [InlineData("missing.firstOrNone()")]
    [InlineData("missing.lastOrNone()")]
    [InlineData("missing.some(x => true)")]
    [InlineData("1.Last")]
    public void InvalidReceiversStayAsWritten(string expression) =>
        AssertUnchanged(expression);

    [Theory]
    [InlineData("some()", "any(predicate)")]
    [InlineData("some(1)", "any(predicate)")]
    [InlineData("every((x, y) => true)", "all(predicate)")]
    [InlineData("Head(1)", "FirstOrNone")]
    [InlineData("lastOrNone(1)", "LastOrNone")]
    [InlineData("every", "all(predicate)")]
    [InlineData("forall", "all(predicate)")]
    public void InvalidCallsNameTheReplacementButRequireAnAuthorEdit(string expression, string replacement)
    {
        var source = AssertUnchanged("xs." + expression);
        var diagnostic = Assert.Single(SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics,
            d => d.Code == DiagnosticCodes.MemberSpelling);
        var name = expression.Split('(')[0];
        Assert.Equal(new SourceLocation(3, 13), diagnostic.Location);
        Assert.Equal(name.Length, diagnostic.Length);
        Assert.Null(diagnostic.Found);
        Assert.Equal($"`{name}` has changed. Write `.{replacement}`.", diagnostic.Message);
    }

    private static string AssertUnchanged(string expression)
    {
        var source = $$"""
            module Test.Unknown
            pure Check(xs: List<Integer>): Boolean {
              return {{expression}}
            }
            """;
        Assert.Equal(new MemberSpellingRewriter.RewriteResult(source, 0), MemberSpellingRewriter.Rewrite(source));
        return source;
    }

    [Fact]
    public void ADeclaredReceiverCallWins()
    {
        const string source = """
            module Test.User
            pure Head(xs: List<Integer>): Integer { return xs.Length }
            pure Count(xs: List<Integer>): Integer { return xs.Head() }
            """;
        Assert.Equal(new MemberSpellingRewriter.RewriteResult(source, 0), MemberSpellingRewriter.Rewrite(source));
    }

    [Fact]
    public void ExpectationFieldsUseTheTypeAtEachStep()
    {
        const string before = """
            module Test.Expectation
            shape Box { Head: Integer, Last: List<Integer> }
            pure Copy(b: Box): Box
              verify "ends" {
                (Box { Head: 1, Last: [2] }) is { Head: 1, Last.Head: Some(2), Last.Last: Some(2) }
              }
            {
              return b
            }
            """;
        var after = before.Replace("Last.Head:", "Last.FirstOrNone:", StringComparison.Ordinal)
            .Replace("Last.Last:", "Last.LastOrNone:", StringComparison.Ordinal);
        Assert.Equal(new MemberSpellingRewriter.RewriteResult(after, 2), MemberSpellingRewriter.Rewrite(before));
        Assert.Empty(SemanticAnalyzer.Analyze([TrulicParser.Parse(after)]).Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
    }
}
