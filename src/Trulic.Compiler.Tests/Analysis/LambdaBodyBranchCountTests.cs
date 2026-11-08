using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// #659: a <c>match</c> or <c>table</c> inside <c>LambdaExpr.Body</c> counts
/// toward cyclomatic complexity (CC) and the branch sites exactly like the same logic outside the
/// lambda. The lambda body is the function's own code and the emitter records
/// its branches inline, so the outcome obligation applies.
/// <para>
/// Every cell pins an exact number, and each lambda fixture has a twin whose
/// measures are compared directly, so an analyzer that stops descending into a
/// lambda fails here. The runtime half — that rows taking every outcome pass,
/// and the outcomes no row takes are each named — is
/// <c>LambdaBodyTraceCoverageTests</c> in the verification tests.
/// </para>
/// </summary>
public class LambdaBodyBranchCountTests
{
    private const string TableInLambda = """
        module App

        pure Pick(xs: List<Integer>): List<Integer>
          verify "one" {
            ([1]) == [1]
          }
        {
          return xs.map(x => table (x) {
            (> 5) => x - 5
            (> 0) => x
            (_) => 0 - x
          });
        }
        """;

    private const string TableOutside = """
        module App

        pure Pick(x: Integer): Integer
          verify "one" {
            (1) == 1
          }
        {
          return table (x) {
            (> 5) => x - 5
            (> 0) => x
            (_) => 0 - x
          };
        }
        """;

    private const string MatchInLambda = """
        module App

        pure Pick(xs: List<Integer>): List<Integer>
          verify "one" {
            ([1]) == [1]
          }
        {
          return xs.map(x => match x > 0 {
            true => x
            false => 0 - x
          });
        }
        """;

    private const string MatchOutside = """
        module App

        pure Pick(x: Integer): Integer
          verify "one" {
            (1) == 1
          }
        {
          return match x > 0 {
            true => x
            false => 0 - x
          };
        }
        """;

    /// <summary>A lambda body with no branch at all: the control that a lambda
    /// alone adds nothing.</summary>
    private const string LambdaNoBranch = """
        module App

        pure Pick(xs: List<Integer>): List<Integer>
          verify "one" {
            ([1]) == [1]
          }
        {
          return xs.map(x => x);
        }
        """;

    public static TheoryData<string, string, int, int> Cells() => new()
    {
        // fixture                        name                         CC sites
        { TableInLambda,  "table inside a lambda",                   3, 3 },
        { TableOutside,   "the same table outside (twin)",           3, 3 },
        { MatchInLambda,  "match inside a lambda",                   2, 1 },
        { MatchOutside,   "the same match outside (twin)",           2, 1 },
        { LambdaNoBranch, "lambda with no branch (control)",         1, 0 },
    };

    [Theory]
    [MemberData(nameof(Cells))]
    public void BranchLogicInsideALambda_CountsInBothAnalyzers(
        string source, string name, int cc, int sites)
    {
        var m = Measure(source);
        Assert.Equal((name, cc, sites), (name, m.Cc, m.Sites));
    }

    /// <summary>The lambda fixture and its twin measure equal on every axis;
    /// the expected side comes from the twin, not from a hand-written number.</summary>
    [Theory]
    [InlineData(TableInLambda, TableOutside)]
    [InlineData(MatchInLambda, MatchOutside)]
    public void ALambdaFixture_MeasuresLikeItsTwin(string inLambda, string outside) =>
        Assert.Equal(Measure(outside), Measure(inLambda));

    /// <summary>
    /// The obligation is judged after the rows ran (#302), so analysis says
    /// nothing about a lambda's untaken outcomes, inside or outside the
    /// lambda; <c>LambdaBodyTraceCoverageTests</c> pins what the run says.
    /// </summary>
    [Fact]
    public void AnalysisJudgesNoOutcome_InTheLambdaFixtureOrItsTwin()
    {
        Assert.Equal(Array.Empty<string>(), ErrorCodesOf(TableInLambda));
        Assert.Equal(Array.Empty<string>(), ErrorCodesOf(TableOutside));
    }

    /// <summary>
    /// A pattern is a binder, not a decision the emitted code records, so a
    /// branch construct in a table-row pattern or a match-arm pattern changes
    /// no measure.
    /// <para>
    /// The table-row half pins the traversal choice.
    /// <see cref="CyclomaticComplexity.Of"/> walks a <c>table</c> through
    /// <see cref="AstWalk.EvaluatedChildren"/>; with
    /// <see cref="AstWalk.Children"/> it counts the injected match, and this
    /// test fails. The arm-pattern half, and every <see cref="BranchSites"/>
    /// measure, is a control: explicit <c>match</c> and <c>table</c> cases hold
    /// it whichever traversal the default branch uses.
    /// </para>
    /// </summary>
    [Fact]
    public void ABranchInAPatternPosition_ChangesNoMeasure()
    {
        var inner = ParseFunction(MatchOutside).Body!.Statements.OfType<ReturnStatement>().Single().Value;
        Assert.IsType<MatchExpr>(inner);

        var tableFunc = ParseFunction(TableOutside);
        var table = (TableExpr)tableFunc.Body!.Statements.OfType<ReturnStatement>().Single().Value;
        var tableRows = table.Rows.ToList();
        tableRows[0] = tableRows[0] with { Patterns = [inner] };
        var tableInjected = WithReturn(tableFunc, table with { Rows = tableRows });

        var matchFunc = ParseFunction(MatchOutside);
        var match = (MatchExpr)matchFunc.Body!.Statements.OfType<ReturnStatement>().Single().Value;
        var arms = match.Arms.ToList();
        arms[0] = arms[0] with { Pattern = inner };
        var matchInjected = WithReturn(matchFunc, match with { Arms = arms });

        Assert.Contains(inner, Descendants(tableInjected.Body!));
        Assert.Contains(inner, Descendants(matchInjected.Body!));
        Assert.Equal(Measure(tableFunc), Measure(tableInjected));
        Assert.Equal(Measure(matchFunc), Measure(matchInjected));
    }

    private static FunctionDecl WithReturn(FunctionDecl func, AstNode value)
    {
        var ret = func.Body!.Statements.OfType<ReturnStatement>().Single();
        var statements = func.Body.Statements.Select(s => ReferenceEquals(s, ret) ? ret with { Value = value } : s).ToList();
        return FunctionMeasures.Replacing(func, func with { Body = func.Body with { Statements = statements } });
    }

    private static IEnumerable<AstNode> Descendants(AstNode node)
    {
        foreach (var child in AstWalk.Children(node))
        {
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    private static FunctionDecl ParseFunction(string source) =>
        Assert.Single(FunctionMeasures.In(TrulicParser.Parse(source)));


    private static (int Cc, int Sites) Measure(string source) =>
        Measure(ParseFunction(source));

    private static (int Cc, int Sites) Measure(FunctionDecl func) =>
        (FunctionMeasures.Complexity(func),
         FunctionMeasures.Sites(func).Count());

    private static string[] ErrorCodesOf(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToArray();
}
