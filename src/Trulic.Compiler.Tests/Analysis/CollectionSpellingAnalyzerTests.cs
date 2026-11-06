using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The two collection spellings a LINQ author writes that have a better Trulic
/// spelling (#745): the first match taken by index, and a count taken as the
/// length of a filtered list. Each is valid code, so each is a band-6
/// suggestion at <c>Info</c>. The analyzer reads the receiver's type and the
/// call's resolution from the shared binder: it fires only where
/// <c>filter</c> resolved to the collection intrinsic on a <c>List</c> or a
/// <c>Map</c>, and declines everywhere else. Every assertion here is over the
/// whole diagnostic list, so a second report beside the suggestion fails the
/// test. The silence cases, which must also emit and compile, live in
/// <c>CollectionSpellingE2ETests</c>.
/// </summary>
public sealed class CollectionSpellingAnalyzerTests
{
    private const string FirstByIndex = "TRULIC6007";
    private const string CountByLength = "TRULIC6008";

    private const string FirstByIndexMessage =
        "`[0]` throws if the filtered list is empty; `.Head` returns an `Option` that a `match` handles.";
    private const string CountByLengthMessage =
        "`.filter(p).Length` builds a list only to count it; `.count(p)` counts the matches.";

    private const string Lib = """
        module Probe.Lib

        type Scores: List<Integer>
        """;

    private static List<Diagnostic> Diagnostics(string declarations, string signature, string body) =>
        Diagnostics(declarations, signature, "([1]) == 1", body);

    private static List<Diagnostic> Diagnostics(string declarations, string signature, string row, string body) =>
        [.. SemanticAnalyzer.Analyze([
            TrulicParser.Parse(Lib),
            TrulicParser.Parse($$"""
                module Probe.Spelling
                {{declarations}}

                pure {{signature}}
                  verify "one" { {{row}} }
                {
                {{body}}
                }
                """)]).Diagnostics];

    private static (string Code, DiagnosticSeverity Severity, int Line, int Column) Shape(Diagnostic d) =>
        (d.Code, d.Severity, d.Location.Line, d.Location.Column);

    [Fact]
    public void TheFirstMatchByIndex_SuggestsHead()
    {
        var suggestion = Assert.Single(Diagnostics(
            "", "F(xs: List<Integer>): Integer", "  return xs.filter(x => x > 0)[0];"));

        Assert.Equal((FirstByIndex, DiagnosticSeverity.Info, 7, 10), Shape(suggestion));
        Assert.Equal(FirstByIndexMessage, suggestion.Message);
        Assert.Equal("use `.Head` in place of `[0]` and match its `Some` and `None`", suggestion.Help);
    }

    [Fact]
    public void TheLengthOfAFilteredList_SuggestsCount()
    {
        var suggestion = Assert.Single(Diagnostics(
            "", "F(xs: List<Integer>): Integer", "  return xs.filter(x => x > 0).Length;"));

        Assert.Equal((CountByLength, DiagnosticSeverity.Info, 7, 10), Shape(suggestion));
        Assert.Equal(CountByLengthMessage, suggestion.Message);
        Assert.Equal("write `.count(p)` in place of `.filter(p).Length`", suggestion.Help);
    }

    /// <summary>
    /// The message names no part of the author's expression, so a receiver
    /// or a predicate the expression printer cannot spell (a conditional, a
    /// <c>match</c>) still gets an exact sentence and no placeholder.
    /// </summary>
    [Theory]
    [InlineData("  return (if (b) { xs } else { ys }).filter(x => x > 0).Length;", CountByLength)]
    [InlineData("  return (if (b) { xs } else { ys }).filter(x => x > 0)[0];", FirstByIndex)]
    [InlineData("  return xs.filter(x => match x {\n    0 => false\n    _ => true\n  }).Length;", CountByLength)]
    [InlineData("  return xs.filter(x => match x {\n    0 => false\n    _ => true\n  })[0];", FirstByIndex)]
    public void AReceiverOrPredicateThePrinterCannotSpell_GetsTheSameExactMessage(string body, string code)
    {
        var suggestion = Assert.Single(Diagnostics(
            "", "F(xs: List<Integer>, ys: List<Integer>, b: Boolean): Integer", "(xs: [1], ys: [2], b: true) == 1", body));

        Assert.Equal((code, DiagnosticSeverity.Info), (suggestion.Code, suggestion.Severity));
        Assert.Equal(code == FirstByIndex ? FirstByIndexMessage : CountByLengthMessage, suggestion.Message);
        Assert.DoesNotContain("<", suggestion.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The receiver grid. <c>filter</c> resolves on a <c>List</c> and on a
    /// <c>Map</c> (the policy's <c>ListOrMapReceiver</c>), and on both it gives
    /// a <c>List</c> (of entries, over a <c>Map</c>): <c>.Head</c> takes that
    /// list's first element as <c>[0]</c> does, and <c>count</c>
    /// (<c>SequenceReceiver</c>) walks the same elements <c>filter</c> does.
    /// So both suggestions fire on both, through a local or an imported
    /// alias. On a <c>String</c>, a <c>Bytes</c> or a receiver that resolves
    /// to nothing, <c>filter</c> is not the intrinsic, another rule owns the
    /// mistake, and both suggestions decline.
    /// </summary>
    [Theory]
    [InlineData("", "xs: List<Integer>", "([1]) == 1", "Integer", "xs.filter(x => x > 0)[0]", new[] { FirstByIndex })]
    [InlineData("", "xs: List<Integer>", "([1]) == 1", "Integer", "xs.filter(x => x > 0).Length", new[] { CountByLength })]
    [InlineData("type Points: List<Integer>", "xs: Points", "([1]) == 1", "Integer", "xs.filter(x => x > 0)[0]", new[] { FirstByIndex })]
    [InlineData("type Points: List<Integer>", "xs: Points", "([1]) == 1", "Integer", "xs.filter(x => x > 0).Length", new[] { CountByLength })]
    [InlineData("import Probe.Lib { Scores }", "xs: Scores", "([1]) == 1", "Integer", "xs.filter(x => x > 0)[0]", new[] { FirstByIndex })]
    [InlineData("import Probe.Lib { Scores }", "xs: Scores", "([1]) == 1", "Integer", "xs.filter(x => x > 0).Length", new[] { CountByLength })]
    [InlineData("", "m: Map<String, Integer>", "(Map<String, Integer> { \"a\": 1 }) == 1", "Integer", "m.filter(e => e.Value > 0)[0].Value", new[] { FirstByIndex })]
    [InlineData("", "m: Map<String, Integer>", "(Map<String, Integer> { \"a\": 1 }) == 1", "Integer", "m.filter(e => e.Value > 0).Length", new[] { CountByLength })]
    [InlineData("", "s: String", "(\"a\") == \"a\"", "String", "s.filter(c => true)[0]", new[] { "TRULIC2122" })]
    [InlineData("", "s: String", "(\"a\") == 1", "Integer", "s.filter(c => true).Length", new[] { "TRULIC2122" })]
    [InlineData("", "b: Bytes", "(Bytes.Empty) == 1", "Integer", "b.filter(c => true)[0]", new[] { "TRULIC2118" })]
    [InlineData("", "b: Bytes", "(Bytes.Empty) == 1", "Integer", "b.filter(c => true).Length", new[] { "TRULIC2118" })]
    [InlineData("", "n: Integer", "(1) == 1", "Integer", "Probe.Nowhere.xs.filter(x => true)[0]", new[] { "TRULIC2157", "TRULIC2157" })]
    [InlineData("", "n: Integer", "(1) == 1", "Integer", "Probe.Nowhere.xs.filter(x => true).Length", new[] { "TRULIC2157", "TRULIC2157" })]
    [InlineData("", "n: Integer", "(1) == 1", "Integer", "Probe.Spelling.filter(x => true)[0]", new[] { "TRULIC2002" })]
    [InlineData("", "n: Integer", "(1) == 1", "Integer", "Probe.Spelling.filter(x => true).Length", new[] { "TRULIC2002" })]
    public void TheReceiverDecides(
        string declarations, string parameter, string row, string result, string expression, string[] expected) =>
        Assert.Equal(
            expected,
            Diagnostics(declarations, $"F({parameter}): {result}", row, $"  return {expression};")
                .Select(d => d.Code).ToArray());

    /// <summary>
    /// A <c>[0]</c> the rule has guarded still throws on the list it indexes
    /// if the guard and the filter ever disagree, so the suggestion fires,
    /// and its message is true there: it says what <c>[0]</c> does on an
    /// empty list, not that the list is empty.
    /// </summary>
    [Fact]
    public void AGuardedIndex_StillGetsTheSuggestion()
    {
        var suggestion = Assert.Single(Diagnostics(
            "", "F(xs: List<Integer>): Integer",
            "  if (xs.any(x => x > 0)) {\n    return xs.filter(x => x > 0)[0];\n  }\n  return 0;"));

        Assert.Equal((FirstByIndex, DiagnosticSeverity.Info, 8, 12), Shape(suggestion));
        Assert.Equal(FirstByIndexMessage, suggestion.Message);
    }

    /// <summary>Both shapes in one body report once each, in source order.</summary>
    [Fact]
    public void BothShapes_EachReportOnce() =>
        Assert.Equal(
            [(FirstByIndex, DiagnosticSeverity.Info, 7, 10), (CountByLength, DiagnosticSeverity.Info, 7, 37)],
            Diagnostics(
                "", "F(xs: List<Integer>): Integer",
                "  return xs.filter(x => x > 0)[0] + xs.filter(x => x > 1).Length;")
                .Select(Shape).ToArray());

    /// <summary>
    /// The host does not decide. A transition arrow's <c>with</c> value is a
    /// code root as a function body is, whether it reads an arrow parameter
    /// or a field of the host, bare or through <c>self</c>. The binder
    /// rewrites a root that reads the host as <c>self</c> before it walks
    /// it (<c>SelfFieldNormalizer</c>), so the analyzer looks for the shape
    /// in the tree the binder bound, <c>BoundSite.Root</c>.
    /// </summary>
    [Theory]
    [InlineData("function", "{0}.filter(x => x > 0)[0]", new[] { FirstByIndex })]
    [InlineData("function", "{0}.filter(x => x > 0).Length", new[] { CountByLength })]
    [InlineData("function", "{0}.filter(x => x > 0)[1]", new string[0])]
    [InlineData("function", "{0}.count(x => x > 0)", new string[0])]
    [InlineData("arrow parameter", "{0}.filter(x => x > 0)[0]", new[] { FirstByIndex })]
    [InlineData("arrow parameter", "{0}.filter(x => x > 0).Length", new[] { CountByLength })]
    [InlineData("arrow parameter", "{0}.filter(x => x > 0)[1]", new string[0])]
    [InlineData("arrow parameter", "{0}.count(x => x > 0)", new string[0])]
    [InlineData("bare field", "{0}.filter(x => x > 0)[0]", new[] { FirstByIndex })]
    [InlineData("bare field", "{0}.filter(x => x > 0).Length", new[] { CountByLength })]
    [InlineData("bare field", "{0}.filter(x => x > 0)[1]", new string[0])]
    [InlineData("bare field", "{0}.count(x => x > 0)", new string[0])]
    [InlineData("host self", "{0}.filter(x => x > 0)[0]", new[] { FirstByIndex })]
    [InlineData("host self", "{0}.filter(x => x > 0).Length", new[] { CountByLength })]
    [InlineData("host self", "{0}.filter(x => x > 0)[1]", new string[0])]
    [InlineData("host self", "{0}.count(x => x > 0)", new string[0])]
    [InlineData("host self", "Scores.filter(x => x > 0).Length + self.Count", new[] { CountByLength })]
    public void AFunctionAndATransition_AreJudgedAlike(string host, string expression, string[] expected)
    {
        var source = host switch
        {
            "function" => """
                module Probe.Spelling

                pure F(xs: List<Integer>): Integer
                  verify "one" { ([1]) == 1 }
                {
                  return {0};
                }
                """,
            _ => """
                module Probe.Spelling

                union Phase {
                  Open
                  Closed
                }

                shape Tally {
                  Status: Phase
                  Scores: List<Integer>
                  Count: Integer

                  transitions on Status {
                    {1}: Open => Closed with { Count: {0} }
                  }
                }
                """,
        };
        var list = host switch { "bare field" => "Scores", "host self" => "self.Scores", _ => "xs" };
        var arrow = host is "bare field" or "host self" ? "Close" : "Close(xs: List<Integer>)";
        var module = source.Replace("{0}", expression.Replace("{0}", list)).Replace("{1}", arrow);

        Assert.Equal(
            expected,
            SemanticAnalyzer.Analyze([TrulicParser.Parse(module)]).Diagnostics
                .Select(d => d.Code).ToArray());
    }
}
