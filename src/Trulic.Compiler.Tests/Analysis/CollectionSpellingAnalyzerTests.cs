using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The two collection spellings a LINQ author writes that have a better Trulic
/// spelling (#745): the first match taken by index, and a count taken as the
/// length of a filtered list. Each is valid code, so each is a band-6
/// suggestion at <c>Info</c>, never an error.
/// </summary>
public sealed class CollectionSpellingAnalyzerTests
{
    private const string FirstByIndex = "TRULIC6007";
    private const string CountByLength = "TRULIC6008";

    private static List<Diagnostic> Suggestions(string body) =>
        [.. SemanticAnalyzer.Analyze([TrulicParser.Parse($$"""
            module Probe.Spelling

            pure F(xs: List<Integer>): Integer
              verify "one" { ([1, 2]) == 1 }
            {
            {{body}}
            }
            """)]).Diagnostics
            .Where(d => d.Code is FirstByIndex or CountByLength)];

    [Fact]
    public void TheFirstMatchByIndex_SuggestsHead()
    {
        var suggestion = Assert.Single(Suggestions("  return xs.filter(x => x > 0)[0];"));

        Assert.Equal(FirstByIndex, suggestion.Code);
        Assert.Equal(DiagnosticSeverity.Info, suggestion.Severity);
        Assert.Equal(
            "`xs.filter(x => x > 0)[0]` throws when no element matches (§3.11); "
            + "`xs.filter(x => x > 0).Head` gives an `Option` the rule can match.",
            suggestion.Message);
        Assert.Equal((6, 10), (suggestion.Location.Line, suggestion.Location.Column));
    }

    [Fact]
    public void TheLengthOfAFilteredList_SuggestsCount()
    {
        var suggestion = Assert.Single(Suggestions("  return xs.filter(x => x > 0).Length;"));

        Assert.Equal(CountByLength, suggestion.Code);
        Assert.Equal(DiagnosticSeverity.Info, suggestion.Severity);
        Assert.Equal(
            "`xs.filter(x => x > 0).Length` builds a list only to count it; "
            + "`xs.count(x => x > 0)` counts the matches.",
            suggestion.Message);
        Assert.Equal((6, 10), (suggestion.Location.Line, suggestion.Location.Column));
    }

    /// <summary>The spellings that already say what they mean, or that no
    /// suggestion improves, stay silent.</summary>
    [Theory]
    [InlineData("  return xs[0];")]
    [InlineData("  return xs.filter(x => x > 0)[1];")]
    [InlineData("  return match xs.filter(x => x > 0).Head {\n    Some(x) => x\n    None => 0\n  };")]
    [InlineData("  return xs.count(x => x > 0);")]
    [InlineData("  return xs.filter(x => x > 0).map(x => x + 1).Length;")]
    [InlineData("  return xs.Length;")]
    [InlineData("  let positives = xs.filter(x => x > 0);\n  return positives.Length;")]
    public void ASpellingThatSaysWhatItMeans_IsSilent(string body) =>
        Assert.Empty(Suggestions(body));

    /// <summary>Both shapes in one body report once each, in source order.</summary>
    [Fact]
    public void BothShapes_EachReportOnce()
    {
        var suggestions = Suggestions("  return xs.filter(x => x > 0)[0] + xs.filter(x => x > 1).Length;");

        Assert.Equal([FirstByIndex, CountByLength], suggestions.Select(d => d.Code).ToArray());
    }
}
