using System;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// <b>#659 — asserted BROKEN, in both directions.</b> Neither
/// <see cref="ComplexityAnalyzer"/> nor <see cref="BranchSites"/> descends into
/// <c>LambdaExpr.Body</c>, so a <c>match</c> or <c>table</c> written inside
/// <c>xs.map(x =&gt; …)</c> contributes nothing to TCC, to the required-trace
/// count, or to the enumerated branch sites. A function whose branching lives in
/// a lambda is treated as straight-line code and its verification obligation is
/// silently WAIVED — the under-demanding direction.
/// <para>
/// Found by the traversal sweep in #602 review round 27 and measured there. It
/// is filed rather than fixed because both feed verification obligations, which
/// CLAUDE.md classes owner-level: the change moves VC counts and fingerprints
/// for every consumer and needs its own differential surface.
/// </para>
/// <para>
/// <b>Why a test and not a probe.</b> <c>ProbeCorpusTests</c> records a
/// directory's classification, and the defective fixture classifies
/// <c>clean</c> — committing it would encode the bug as the expected outcome.
/// This pins the measured divergence instead: every cell asserts an exact
/// number, the twin asserts the correct one, so fixing #659 fails THIS test
/// rather than passing silently, and the numbers cannot drift unnoticed in the
/// meantime.
/// </para>
/// <para>
/// <b>Why both analyzers in one test.</b> <c>ComputeTCC</c> documents itself as
/// "kept in lockstep with <see cref="BranchSites"/>", pinned by
/// <c>Site_Count_Aligns_With_ComputeTCC</c> — which passes here because both are
/// blind the same way. An invariant satisfied by mutual blindness is the finding,
/// and it is why the two share a fix.
/// </para>
/// </summary>
public class LambdaBodyBranchBlindnessTests
{
    private const string TableInLambda = """
        module App

        pure Pick(xs: List<Integer>): List<Integer>
          verify "one" {
            ([1]) == [1]
          }
        {
          return xs.map(x => table (x) {
            (> 5) => 1
            (> 0) => 2
            (_) => 3
          });
        }
        """;

    private const string TableOutside = """
        module App

        pure Pick(x: Integer): Integer
          verify "one" {
            (1) == 2
          }
        {
          return table (x) {
            (> 5) => 1
            (> 0) => 2
            (_) => 3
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
            true => 1
            false => 2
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
            true => 1
            false => 2
          };
        }
        """;

    /// <summary>A lambda body with no branch at all — the control that makes the
    /// blindness visible: a three-way `table` inside a lambda measures
    /// IDENTICALLY to `x =&gt; x`.</summary>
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

    public static TheoryData<string, string, int, int, int, int> Cells() => new()
    {
        // fixture                        name                     TCC required sites achievable
        { TableInLambda,  "table INSIDE a lambda — #659",            1, 1, 0, 1 },
        { TableOutside,   "the same table outside (twin)",           1, 3, 3, 3 },
        { MatchInLambda,  "match INSIDE a lambda — #659",            1, 1, 0, 1 },
        { MatchOutside,   "the same match outside (twin)",           2, 1, 1, 2 },
        { LambdaNoBranch, "lambda with no branch (control)",         1, 1, 0, 1 },
    };

    [Theory]
    [MemberData(nameof(Cells))]
    public void BranchLogicInsideALambda_IsInvisibleToBothAnalyzers(
        string source, string name, int tcc, int required, int sites, int achievable)
    {
        var module = TrulicParser.Parse(source);
        var func = module.Declarations.OfType<FunctionDecl>().Single();

        Assert.Equal(
            (name, tcc, required, sites, achievable),
            (name,
             ComplexityAnalyzer.ComputeTCC(func),
             ComplexityAnalyzer.RequiredDistinctTraces(func),
             BranchSites.Enumerate(func).Count(),
             BranchSites.AchievableDistinctTraces(func)));
    }

    /// <summary>
    /// The consequence, at the diagnostic altitude: the twin whose `table` sits
    /// outside the lambda is REJECTED for having one verify row against three
    /// required traces; the identical logic inside a lambda reports nothing.
    /// Asserted as exact code sets in both directions, so closing #659 turns the
    /// first assertion red.
    /// </summary>
    [Fact]
    public void TheObligationIsWaived_ForTheLambdaTwinOnly()
    {
        Assert.Equal(Array.Empty<string>(), ErrorCodesOf(TableInLambda));
        Assert.Equal(new[] { DiagnosticCodes.InsufficientHappyPathDistinctTraces }, ErrorCodesOf(TableOutside));
    }

    private static string[] ErrorCodesOf(string source) =>
        SemanticAnalyzer.Analyze([TrulicParser.Parse(source)]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => d.Code)
            .OrderBy(c => c, StringComparer.Ordinal)
            .ToArray();
}
