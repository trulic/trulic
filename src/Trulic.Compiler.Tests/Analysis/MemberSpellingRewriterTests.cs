using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// The <c>compile fix</c> rewrite of a member's old spelling and of a value
/// written as a call (#1249). It edits exactly the sites
/// <see cref="DiagnosticCodes.MemberSpelling"/> reports, so the output
/// analyses with no report, and a second rewrite changes nothing.
/// </summary>
public sealed class MemberSpellingRewriterTests
{
    private static string Module(string receiverType, string body) => $$"""
        module Probe.Fix

        pure F(r: {{receiverType}}): Integer {
          {{body}}
        }
        """;

    private static IEnumerable<Diagnostic> SpellingReports(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Code == DiagnosticCodes.MemberSpelling);

    [Theory]
    [InlineData("List<Integer>", "return r.length;", "return r.Length;", 1)]
    [InlineData("List<Integer>", "return r.length();", "return r.Length;", 1)]
    [InlineData("List<Integer>", "return r.Length();", "return r.Length;", 1)]
    [InlineData("List<Integer>", "return r.reverse().head().Value;", "return r.Reverse.Head.Value;", 2)]
    [InlineData("List<Integer>", "return (r).head().Value;", "return (r).Head.Value;", 1)]
    [InlineData("List<Integer>", "return r.Head( ).Value;", "return r.Head.Value;", 1)]
    [InlineData("String", "return r.text.length + r.reverse.length;", "return r.Text.Length + r.Reverse.Length;", 4)]
    [InlineData("Map<String, Integer>", "return r.keys().length + r.values.length;", "return r.Keys.Length + r.Values.Length;", 4)]
    [InlineData("Date", "return r.startOfMonth.daysInMonth + r.Year();", "return r.StartOfMonth.DaysInMonth + r.Year;", 3)]
    public void TheRewrite_FixesEveryReportedSite(string receiverType, string body, string expected, int applied)
    {
        var result = MemberSpellingRewriter.Rewrite(Module(receiverType, body));

        Assert.Equal(Module(receiverType, expected), result.Output);
        Assert.Equal(applied, result.Applied);
        Assert.Empty(SpellingReports(result.Output));
        Assert.Equal(0, MemberSpellingRewriter.Rewrite(result.Output).Applied);
    }

    /// <summary>A site the rule reports without a fix is left as written,
    /// and keeps its report: a value given an argument, and a value called
    /// beside a function of its name.</summary>
    [Theory]
    [InlineData("return r.Last(1).Value;")]
    [InlineData("return r.Head();")]
    public void ASiteWithNoFix_IsLeftAsWritten(string body)
    {
        var source = $$"""
            module Probe.Fix

            pure Head(xs: List<Integer>): Integer
              verify "one" { ([1]) == 1 }
            {
              return 1;
            }

            pure F(r: List<Integer>): Integer {
              {{body}}
            }
            """;

        var result = MemberSpellingRewriter.Rewrite(source);

        Assert.Equal(0, result.Applied);
        Assert.Same(source, result.Output);
        Assert.Single(SpellingReports(source));
    }

    /// <summary>What the rule does not report is not edited: a string that
    /// spells an old member, a declared field named like a value member, and
    /// a function of a value member's name called as a function.</summary>
    [Fact]
    public void WhatTheRuleDoesNotReport_IsNotEdited()
    {
        const string source = """
            module Probe.Fix

            shape Bag {
              Head: Integer
            }

            pure Values(xs: List<Integer>): Integer
              verify "one" { ([1]) == 1 }
            {
              return 1;
            }

            pure F(b: Bag, xs: List<Integer>): String {
              return "xs.head() and r.length" + (b.Head + Values(xs)).Text;
            }
            """;

        var result = MemberSpellingRewriter.Rewrite(source);

        Assert.Equal(0, result.Applied);
        Assert.Same(source, result.Output);
    }

    /// <summary>An expectation's field path reads members as an expression
    /// does, so an old spelling there is reported and renamed: a field
    /// equality, a comparison chain, which repeats the path in each
    /// comparison, and a nested block's equality and comparison entries.</summary>
    [Theory]
    [InlineData("(2) is { Items.length: 2, Note.text: \"a\" }", "(2) is { Items.Length: 2, Note.Text: \"a\" }", 2)]
    [InlineData("(2) is { Items.length: > 1 && < 3 }", "(2) is { Items.Length: > 1 && < 3 }", 1)]
    [InlineData("(2) is { Items: { length: 2 } }", "(2) is { Items: { Length: 2 } }", 1)]
    [InlineData("(2) is { Items: { length: > 1 } }", "(2) is { Items: { Length: > 1 } }", 1)]
    [InlineData("(2) is { Items: { length: > 1 && < 3 } }", "(2) is { Items: { Length: > 1 && < 3 } }", 1)]
    public void AnExpectationPath_IsReportedAndRenamed(string row, string expected, int applied)
    {
        static string Source(string row) => $$"""
            module Probe.Fix

            shape Order {
              Items: List<Integer>
              Note: String
            }

            pure Make(n: Integer): Order
              verify "rows" {
                {{row}}
              }
            {
              return Order { Items: List.Repeat(1, n), Note: "a" };
            }
            """;

        var reports = SpellingReports(Source(row)).ToList();
        Assert.Equal(applied, reports.Count);
        // A comparison entry of a nested block stands at its operator.
        Assert.All(reports.Where(_ => !row.Contains("{ length: >", StringComparison.Ordinal)), report => Assert.Equal(
            report.Found, Source(row).Split('\n')[report.Location.Line - 1].Substring(report.Location.Column - 1, report.Found!.Length)));

        var result = MemberSpellingRewriter.Rewrite(Source(row));

        Assert.Equal(Source(expected), result.Output);
        Assert.Equal(applied, result.Applied);
        Assert.DoesNotContain(SemanticAnalyzer.Analyze([TrulicParser.Parse(result.Output)]).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
    }

    /// <summary>A path written with a space after a dot is renamed at its
    /// name, and the search for the name stops where the path ends: a later
    /// comment that spells the old name stays as written.</summary>
    [Fact]
    public void ASpaceAfterADot_IsRenamedAtTheName_AndALaterCommentIsNotEdited()
    {
        static string Source(string member) => $$"""
            module Probe.Fix

            shape Box {
              Items: List<Integer>
              check Items. {{member}} > 0 rejects EmptyBox("a box is not empty")
            }

            // xs.length was the old spelling.
            """;

        var result = MemberSpellingRewriter.Rewrite(Source("length"));

        Assert.Equal(Source("Length"), result.Output);
        Assert.Equal(1, result.Applied);
    }

    /// <summary>A system of modules is rewritten module by module, each
    /// against the whole system's analysis, so an imported function of a
    /// value member's name keeps its call.</summary>
    [Fact]
    public void ASystem_IsRewrittenAgainstItsWholeAnalysis()
    {
        const string library = """
            module Probe.Lib

            pure Head(xs: List<Integer>): Integer
              verify "one" { ([1]) == 1 }
            {
              return 1;
            }
            """;
        const string app = """
            module Probe.App

            import Probe.Lib

            pure F(xs: List<Integer>): Integer {
              return Probe.Lib.Head(xs) + xs.length;
            }
            """;

        var results = MemberSpellingRewriter.Rewrite([library, app]);

        Assert.Same(library, results[0].Output);
        Assert.Equal(app.Replace("xs.length", "xs.Length", StringComparison.Ordinal), results[1].Output);
    }

    /// <summary>A pass fixes the first bad hop of a path, which hides the
    /// next one, so a path of more old hops than any pass count is still
    /// rewritten whole: the rewrite runs until a pass changes nothing
    /// (#1276 pass 9b).</summary>
    [Fact]
    public void APathOfTwelveOldHops_IsRewrittenWhole()
    {
        var old = "return r" + string.Concat(Enumerable.Repeat(".reverse", 11)) + ".length;";
        var current = "return r" + string.Concat(Enumerable.Repeat(".Reverse", 11)) + ".Length;";

        var result = MemberSpellingRewriter.Rewrite(Module("List<Integer>", old));

        Assert.Equal((Module("List<Integer>", current), 12), (result.Output, result.Applied));
        Assert.Empty(SpellingReports(result.Output));
    }

    /// <summary>The premise the rewrite's end rests on: every rename keeps
    /// the old spelling but for an upper-case first letter, so it keeps the
    /// source's length and makes it ordinally smaller. A rename that broke
    /// this would need another measure.</summary>
    [Fact]
    public void EveryRename_OnlyUpperCasesTheFirstLetter()
    {
        var others = MemberSpellings.All
            .Where(rename => !char.IsLower(rename.Key[0])
                || rename.Value != char.ToUpperInvariant(rename.Key[0]) + rename.Key[1..])
            .Select(rename => $"{rename.Key}->{rename.Value}");

        Assert.Equal("", string.Join(",", others));
    }
}
