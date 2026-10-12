using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// THE CONSTRUCT DIMENSION of TRULIC2101 (#678). A decision-table input cell
/// and a <c>match</c> arm lower to the same C# pattern, so one literal over one
/// type must get one answer — and before #678 the table half got none at all,
/// which the emitted C# then reported as CS0029 or CS0031.
/// <para>
/// Both halves of the rule cross the construct here: the CLASS half over the
/// same subject × literal axes <see cref="LiteralPatternTypingGridTests"/>
/// declares (read from that class, so the two grids cannot drift apart), and
/// the RANGE half at the boundary of every integral host type
/// <c>TypeMappingPolicy.CsType</c> maps.
/// </para>
/// <para>
/// Each cell makes two claims, and the second is what stops the pair agreeing
/// on a wrong answer: the two constructs report the same verdict, AND that
/// verdict agrees with Roslyn over the emitted C#.
/// </para>
/// <para>
/// The fixtures are structurally identical apart from the construct keyword,
/// and every row returns one value so <c>TableComplexity</c> asks for the one
/// <c>verify</c> row both carry.
/// </para>
/// <para>
/// <b>What is derived and what is not.</b> The RANGE axis is derived from two
/// owners: the names from <c>SymbolTable.AllBuiltInTypeNames</c> and the
/// classification from <c>MatchPatternPolicy.ClassOfType</c>, which is the table
/// the rule under test consults. Nothing filters that population — an Integral
/// name whose host type has no recorded bounds FAILS
/// (<see cref="BoundsOf"/>, asked over the whole population by
/// <see cref="EveryIntegralBuiltIn_HasRecordedBoundsAndFourBoundaryCells"/>)
/// rather than dropping out of the grid. The CLASS axis is NOT derived: it reads
/// <see cref="LiteralPatternTypingGridTests"/>' two lists, and while the literal
/// half is crossed against <c>LiteralKind</c> there, the SUBJECT half is a list
/// kept by hand. So a built-in scalar in neither that list nor its exclusion
/// list is outside this grid too, and what it costs is a scalar class whose two
/// constructs are never compared — the exact blindness #678 was.
/// </para>
/// </summary>
public class TableCellTypingGridTests
{
    /// <summary>The two spellings of "classify this pattern against this
    /// type".</summary>
    /// <remarks>
    /// The membership question is "which constructs lower a pattern", and no
    /// owner enumerates them: there is no such list, only the AST node kinds
    /// <c>ReportLiteralPatternTyping</c> is called for. What does notice a third
    /// one is <c>BindingWalkConvergenceTests</c>, which fails until a new node
    /// kind has a case in every binder walk — so a pattern-carrying construct
    /// cannot arrive unnoticed, only uncrossed. Two members is what the rule
    /// has today.
    /// </remarks>
    [AxisWithNoOwner(
        "no owner enumerates the constructs that lower a pattern. The two members are the "
        + "two AST node kinds TransitionAnalyzer.ReportLiteralPatternTyping is called for, and "
        + "a third one would arrive as a new call site rather than as a new member of some "
        + "owner's list. BindingWalkConvergenceTests is what refuses a new AST node kind with "
        + "no case in the binder walks, so such a construct cannot arrive unnoticed")]
    public enum Construct
    {
        Match,
        Table,
    }

    private static string Source(
        Construct construct, string type, string sample, string pattern, bool inLambdaBody = false)
    {
        if (inLambdaBody)
            return LambdaSource(construct, type, sample, pattern);

        var body = construct == Construct.Match
            ? $$"""
                  return match v {
                    {{pattern}} => 2
                    _ => 2
                  };
                """
            : $$"""
                  return table (v) {
                    ({{pattern}}) => 2
                    (_) => 2
                  };
                """;
        return $$"""
            module Test.Grid
            pure Pick(v: {{type}}): Integer
              verify "the catch-all" {
                ({{sample}}) == 2
              }
            {
            {{body}}
            }
            """;
    }

    /// <summary>The same two constructs as the body of a lambda whose parameter
    /// is the subject. The lambda answers with a <c>Boolean</c>, because an
    /// <c>Integer</c> lambda result mis-emits for a reason of its own
    /// (#1075).</summary>
    private static string LambdaSource(Construct construct, string type, string sample, string pattern)
    {
        var body = construct == Construct.Match
            ? $$"""
                  return vs.any(v => match v {
                    {{pattern}} => false
                    _ => false
                  });
                """
            : $$"""
                  return vs.any(v => table (v) {
                    ({{pattern}}) => false
                    (_) => false
                  });
                """;
        return $$"""
            module Test.Grid
            pure Pick(vs: List<{{type}}>): Boolean
              verify "the catch-all" {
                ([{{sample}}]) == false
              }
            {
            {{body}}
            }
            """;
    }

    /// <summary>
    /// THE CLASS HALF. Every literal kind the parser builds, over every built-in
    /// scalar with a host lowering, in both constructs.
    /// </summary>
    [Theory]
    [MemberData(nameof(ClassCells))]
    public void TheClassVerdict_IsTheSameInBothConstructs_AndAgreesWithRoslyn(
        string type, string sample, string literalKind, string literal)
    {
        var verdicts = Measure(type, sample, literal, $"{literalKind} literal {literal} over {type}");
        Assert.Equal(verdicts[Construct.Match], verdicts[Construct.Table]);
    }

    public static TheoryData<string, string, string, string> ClassCells()
    {
        var data = new TheoryData<string, string, string, string>();
        foreach (var (type, sample) in LiteralPatternTypingGridTests.Subjects)
            foreach (var (kind, literal) in LiteralPatternTypingGridTests.Literals)
                data.Add(type, sample, kind, literal);
        return data;
    }

    /// <summary>
    /// THE CLASS HALF, CROSSED WITH TWO POSITION DIMENSIONS: the literal as the
    /// payload of <c>Some(…)</c> (#683), and the construct as the body of a
    /// lambda whose parameter is the subject. The cells above are the corner
    /// with neither; this theory holds the other three corners of the square.
    /// <para>
    /// The <c>Some(…)</c> payload is one position the descent types for both
    /// constructs, so they agree only if both reach it. In a lambda body the
    /// match rules skip the coverage family (#610), and TRULIC2101 must still
    /// run for both constructs.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(PositionCells))]
    public void TheClassVerdict_InEveryPosition_IsTheSameInBothConstructs_AndAgreesWithRoslyn(
        string type, string sample, string literalKind, string literal, bool inSome, bool inLambdaBody)
    {
        var verdicts = Measure(
            inSome ? $"Option<{type}>" : type,
            inSome ? "None" : sample,
            inSome ? $"Some({literal})" : literal,
            $"{literalKind} literal {literal} over {type} (Some payload: {inSome}, lambda body: {inLambdaBody})",
            inLambdaBody: inLambdaBody);
        Assert.Equal(verdicts[Construct.Match], verdicts[Construct.Table]);
    }

    public static TheoryData<string, string, string, string, bool, bool> PositionCells()
    {
        var data = new TheoryData<string, string, string, string, bool, bool>();
        foreach (var (inSome, inLambdaBody) in new[] { (true, false), (false, true), (true, true) })
            foreach (var (type, sample) in LiteralPatternTypingGridTests.Subjects)
                foreach (var (kind, literal) in LiteralPatternTypingGridTests.Literals)
                    data.Add(type, sample, kind, literal, inSome, inLambdaBody);
        return data;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ADecimalIntegerBeyondUlong_CompilesInEveryConstructAndNestedPosition(
        bool inSome, bool inLambdaBody)
    {
        const string literal = "20000000000000000000";
        var verdicts = Measure(
            inSome ? "Option<Decimal>" : "Decimal",
            inSome ? "None" : "0.0",
            inSome ? $"Some({literal})" : literal,
            $"large Decimal (Some payload: {inSome}, lambda body: {inLambdaBody})",
            inLambdaBody: inLambdaBody);
        Assert.Equal(verdicts[Construct.Match], verdicts[Construct.Table]);
        Assert.All(verdicts.Values, Assert.False);
    }

    /// <summary>
    /// THE RANGE HALF, at the boundary of each integral host type. The classes
    /// agree in every cell here, so nothing in the class half can reach this
    /// question: the smallest and largest value the column can hold are quiet,
    /// and one past each is refused.
    /// <para>
    /// The <c>Lo</c> row of a signed width is quiet and compiles with the
    /// target's width. <see cref="TheSignedMinimum_IsQuietAndCompiles"/> pins
    /// both constructs independently of this verdict grid.
    /// </para>
    /// </summary>
    [Theory]
    [MemberData(nameof(RangeCells))]
    public void TheRangeVerdict_IsTheSameInBothConstructs_AndAgreesWithRoslyn(
        string type, string literal, bool expectedRefused, bool roslynIsTheArbiter)
    {
        var verdicts = Measure(
            type, SampleFor(type), literal, $"{literal} over {type}",
            compareWithRoslyn: roslynIsTheArbiter);

        Assert.Equal(verdicts[Construct.Match], verdicts[Construct.Table]);
        // Expected AND measured: the committed expectation says what the rule
        // must do, Roslyn says whether that is right.
        Assert.Equal(expectedRefused, verdicts[Construct.Table]);
    }

    /// <summary>
    /// The exact signed minima, in both constructs. The value is in range, so
    /// analysis stays quiet and the emitter must preserve the target width.
    /// </summary>
    [Theory]
    [MemberData(nameof(SignedMinimumCells))]
    public void TheSignedMinimum_IsQuietAndCompiles(string type, string literal)
    {
        foreach (var construct in Enum.GetValues<Construct>())
        {
            var module = TrulicParser.Parse(Source(construct, type, SampleFor(type), literal));
            Assert.DoesNotContain(
                SemanticAnalyzer.Analyze([module]).Diagnostics,
                d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch);
            Assert.Empty(LiteralPatternTypingGridTests.RoslynErrors(module));
        }
    }

    /// <summary>
    /// The verdict of each construct for one cell, with the biconditional
    /// against Roslyn asserted per construct. Any OTHER analysis error
    /// disqualifies the cell rather than deciding it.
    /// </summary>
    private static Dictionary<Construct, bool> Measure(
        string type, string sample, string literal, string where, bool compareWithRoslyn = true,
        bool inLambdaBody = false)
    {
        var verdicts = new Dictionary<Construct, bool>();
        foreach (var construct in Enum.GetValues<Construct>())
        {
            var module = TrulicParser.Parse(Source(construct, type, sample, literal, inLambdaBody));
            var diagnostics = SemanticAnalyzer.Analyze([module]).Diagnostics;
            var refused = diagnostics.Any(
                d => d.Code == DiagnosticCodes.LiteralPatternTypeMismatch);

            var otherErrors = diagnostics
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Where(d => d.Code != DiagnosticCodes.LiteralPatternTypeMismatch)
                .Select(d => d.Code)
                .ToList();
            Assert.True(otherErrors.Count == 0,
                $"{construct} / {where}: unrelated error(s) {string.Join(", ", otherErrors)}");

            if (compareWithRoslyn)
            {
                var roslynErrors = LiteralPatternTypingGridTests.RoslynErrors(module);
                Assert.True(
                    refused == (roslynErrors.Length > 0),
                    $"{construct} / {where}: TRULIC2101 "
                    + $"{(refused ? "fired" : "declined")}, Roslyn reported "
                    + (roslynErrors.Length == 0 ? "nothing" : string.Join(",", roslynErrors)));
            }

            verdicts[construct] = refused;
        }
        return verdicts;
    }

    /// <summary>
    /// The limits of each integral HOST type, read from the CLR type — the same
    /// source <c>TransitionAnalyzer.LiteralOutsideHostRange</c> reads, so no
    /// second list of bounds exists to drift.
    /// <para>
    /// This map does NOT decide the population. It is looked up by
    /// <see cref="BoundsOf"/>, which FAILS on an integral name whose host type it
    /// does not carry: a filter that drops an unfamiliar width is the shape
    /// AGENTS.md § Testing guidelines refuses ("allow-list supported forms so
    /// unfamiliar members fail instead of disappearing").
    /// </para>
    /// </summary>
    private static readonly Dictionary<string, (BigInteger Lo, BigInteger Hi)> HostBounds =
        new(StringComparer.Ordinal)
        {
            ["Byte"] = (byte.MinValue, byte.MaxValue),
            ["int"] = (int.MinValue, int.MaxValue),
            ["long"] = (long.MinValue, long.MaxValue),
        };

    /// <summary>
    /// THE POPULATION: every built-in name the policy calls
    /// <c>Integral</c>. Both sides come from owners — the names from
    /// <c>SymbolTable.AllBuiltInTypeNames</c> and the classification from
    /// <c>MatchPatternPolicy.ClassOfType</c>, which is the same table the rule
    /// under test consults — so a width added to the language joins the boundary
    /// grid with no edit here.
    /// </summary>
    private static IEnumerable<string> IntegralColumnNames() =>
        SymbolTable.AllBuiltInTypeNames()
            .Where(name => Trulic.Compiler.Analysis.MatchPatternPolicy
                    .MatchPatternPolicyFunctions.ClassOfType(name)
                is Trulic.Compiler.Analysis.MatchPatternPolicy.ScalarClass.Variants.Integral)
            .OrderBy(name => name, StringComparer.Ordinal);

    /// <summary>
    /// One integral column's host-type limits, or a FAILURE. An Integral name
    /// whose host type <see cref="HostBounds"/> does not carry cannot quietly
    /// leave the grid — that is the whole difference between a derived population
    /// and a filtered one.
    /// </summary>
    private static (BigInteger Lo, BigInteger Hi) BoundsOf(string name)
    {
        var cs = Trulic.Compiler.CodeGen.TypeMappingPolicy
            .TypeMappingPolicyFunctions.CsType(name);
        Assert.True(
            HostBounds.TryGetValue(cs, out var bounds),
            $"'{name}' is Integral in MatchPatternPolicy and lowers to '{cs}', which has no "
            + "entry in HostBounds. Add its limits — a width must never drop out of the "
            + "boundary grid.");
        return bounds;
    }

    private static IEnumerable<(string Name, BigInteger Lo, BigInteger Hi)> IntegralColumns() =>
        IntegralColumnNames().Select(name =>
        {
            var (lo, hi) = BoundsOf(name);
            return (name, lo, hi);
        });

    public static TheoryData<string, string, bool, bool> RangeCells()
    {
        var data = new TheoryData<string, string, bool, bool>();
        foreach (var (name, lo, hi) in IntegralColumns())
        {
            data.Add(name, Text(lo), false, lo == 0);
            data.Add(name, Text(hi), false, true);
            data.Add(name, Text(lo - 1), true, true);
            data.Add(name, Text(hi + 1), true, true);
        }
        return data;
    }

    public static TheoryData<string, string> SignedMinimumCells()
    {
        var data = new TheoryData<string, string>();
        foreach (var (name, lo, _) in IntegralColumns().Where(c => c.Lo < 0))
        {
            data.Add(name, Text(lo));
            data.Add(name, "-0" + Text(-lo));
        }
        return data;
    }

    /// <summary>
    /// The population answers, it is not empty, and every member reaches four
    /// boundary cells. <see cref="BoundsOf"/> is what refuses an Integral name
    /// with no recorded bounds, and this asks it over the whole population so the
    /// refusal is reported here rather than during theory discovery.
    /// </summary>
    [Fact]
    public void EveryIntegralBuiltIn_HasRecordedBoundsAndFourBoundaryCells()
    {
        var names = IntegralColumnNames().ToList();
        Assert.NotEmpty(names);

        foreach (var name in names)
            BoundsOf(name);

        var celled = RangeCells()
            .Select(row => (string)row[0])
            .GroupBy(name => name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);

        Assert.Equal(names.Count, celled.Count);
        Assert.All(names, name => Assert.Equal(4, celled.GetValueOrDefault(name)));
    }

    /// <summary>
    /// The class grid's subject list is kept by hand, so a subject it calls
    /// Integral must still be a name the derived population holds. This is the
    /// one direction with content: a subject added there that is not a built-in,
    /// or is spelled differently, fails here rather than sitting outside the
    /// range half unmeasured.
    /// </summary>
    [Fact]
    public void EveryIntegralSubjectOfTheClassGrid_IsInTheDerivedPopulation()
    {
        var derived = IntegralColumnNames().ToHashSet(StringComparer.Ordinal);
        var integralSubjects = LiteralPatternTypingGridTests.Subjects
            .Select(s => s.Type)
            .Where(type => Trulic.Compiler.Analysis.MatchPatternPolicy.MatchPatternPolicyFunctions
                    .ClassOfType(type)
                is Trulic.Compiler.Analysis.MatchPatternPolicy.ScalarClass.Variants.Integral)
            .ToArray();

        Assert.NotEmpty(integralSubjects);
        Assert.All(integralSubjects, type => Assert.True(
            derived.Contains(type),
            $"{type} is Integral in MatchPatternPolicy but is not in the derived population, "
            + "so it has no boundary cells."));
    }

    /// <summary>A value of the column's own type for the <c>verify</c> row.
    /// Every integral column holds zero, which is the one value all of them
    /// share.</summary>
    private static string SampleFor(string type)
    {
        Assert.Contains(type, IntegralColumns().Select(c => c.Name));
        return "0";
    }

    private static string Text(BigInteger value) =>
        value.ToString(CultureInfo.InvariantCulture);
}
