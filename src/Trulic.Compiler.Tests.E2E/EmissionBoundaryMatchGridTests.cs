using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.E2E;

/// <summary>
/// The silence corpus of #600, as a grid: every per-match rule, in every
/// position an emitter lowers a <c>match</c> through.
/// <para>
/// A rule that exists to replace a host-compiler error or a run-time throw has
/// the EMISSION boundary as its scope, so the same <c>match</c> must report the
/// same rule in a function body, in a <c>verify</c> row and in an
/// <c>example</c> value. Before #600 all five rules reported in a function body
/// and none reported in the other two, because the walk read the VC roots. The
/// grid crosses the two axes rather than listing cells, so a new rule or a new
/// lowered position cannot arrive with only one cell covered.
/// </para>
/// <para>
/// #600's table names five rules. The DERIVED axis names seven: the duplicate
/// variant arm (TRULIC2086) and the colliding literal arms (TRULIC2087) sit in
/// the same per-match layer, refuse the same emitted <c>switch</c>, and were
/// blind in the same two positions. Deriving the axis rather than copying the
/// table is what found them.
/// </para>
/// </summary>
public class EmissionBoundaryMatchGridTests
{
    /// <summary>
    /// Axis 1 — the per-match rules. The membership is checked against the rule
    /// layer's own IL by
    /// <see cref="TheRuleAxis_IsEveryCodeThePerMatchRuleLayerReports"/>; the
    /// value here is the fixture vocabulary, which no owner can supply.
    /// </summary>
    [AxisClosedAgainst(
        "Trulic.Compiler.Analysis.TransitionAnalyzer.CheckMatch",
        nameof(TheRuleAxis_IsEveryCodeThePerMatchRuleLayerReports))]
    public enum MatchRule
    {
        /// <summary>TRULIC2049 — an arm a wildcard above it already answered.</summary>
        DeadArm,
        /// <summary>TRULIC2077 — a union variant no arm covers.</summary>
        UncoveredVariant,
        /// <summary>TRULIC2086 — two arms name one variant.</summary>
        RedundantVariantArm,
        /// <summary>TRULIC2087 — two arms carry one literal.</summary>
        CollidingLiteralArms,
        /// <summary>TRULIC2097 — a guarded arm cannot close the match.</summary>
        GuardedArmCannotClose,
        /// <summary>TRULIC2101 — an arm literal of the wrong type.</summary>
        IllTypedLiteral,
        /// <summary>TRULIC2102 — nothing closes the match.</summary>
        NothingCloses,
    }

    /// <summary>
    /// Axis 2 — where an emitter lowers a <c>match</c> through
    /// <c>ExpressionEmitter</c>. A function body is the executable root
    /// <c>CodeRootEnumerator</c> already answered for; a <c>verify</c> row
    /// (<c>ManifestEmitter</c>) and an <c>example</c> value
    /// (<c>ShapeEmitter</c>/<c>EntityEmitter</c>) are the two positions #600
    /// adds. <see cref="TheLoweredPositions_AreEveryMatchBearingEmittedRoot"/>
    /// derives the membership from the root owner.
    /// <para>
    /// OMITTED CELL: a <c>@Tag(…)</c> argument is the fourth position
    /// <c>ExpressionRootEnumerator</c> enumerates, and it is not crossed here. A
    /// C# attribute argument must be a constant, so <c>CommonEmitter</c> cannot
    /// lower a <c>match</c> into one at all — the position carries no legal
    /// program for a cell to classify.
    /// </para>
    /// </summary>
    [AxisClosedAgainst(
        "Trulic.Compiler.Analysis.Binding.ExpressionRootEnumerator.EmittedRoots",
        nameof(TheLoweredPositions_AreEveryMatchBearingEmittedRoot))]
    public enum LoweredPosition
    {
        FunctionBody,
        VerifyRow,
        ExampleValue,
    }

    /// <summary>The code each rule reports. Asserted against the function-body
    /// measurement in every cell, so a rule that stops reporting — or reports a
    /// different code — fails rather than silently agreeing with itself.</summary>
    private static string CodeOf(MatchRule rule) => rule switch
    {
        MatchRule.DeadArm => DiagnosticCodes.UnreachableMatchArm,
        MatchRule.UncoveredVariant => DiagnosticCodes.NonExhaustiveVariantMatch,
        MatchRule.RedundantVariantArm => DiagnosticCodes.RedundantVariantMatchArm,
        MatchRule.CollidingLiteralArms => DiagnosticCodes.LiteralPatternHostCollision,
        MatchRule.GuardedArmCannotClose => DiagnosticCodes.GuardedArmCannotCloseMatch,
        MatchRule.IllTypedLiteral => DiagnosticCodes.LiteralPatternTypeMismatch,
        MatchRule.NothingCloses => DiagnosticCodes.NonExhaustiveValueMatch,
        _ => throw new ArgumentOutOfRangeException(nameof(rule)),
    };

    /// <summary>The one <c>match</c> each rule refuses. Every snippet is closed
    /// over nothing, so the identical text goes in all three positions — an
    /// <c>example</c> value is evaluated in a static initializer with nothing in
    /// scope, which is the narrowest of the three.</summary>
    private static string MatchOf(MatchRule rule) => rule switch
    {
        MatchRule.DeadArm => """
            match 1 {
                _ => 1
                2 => 2
              }
            """,
        MatchRule.UncoveredVariant => """
            match Light.Green {
                Light.Green => 1
              }
            """,
        MatchRule.RedundantVariantArm => """
            match Light.Green {
                Light.Green => 1
                Light.Green => 2
                Light.Red => 3
              }
            """,
        MatchRule.CollidingLiteralArms => """
            match 1.0 {
                1.0 => 1
                1.00 => 2
                _ => 0
              }
            """,
        MatchRule.GuardedArmCannotClose => """
            match false {
                true => 1
                _ when false => 0
              }
            """,
        MatchRule.IllTypedLiteral => """
            match 1 {
                true => 1
                _ => 0
              }
            """,
        MatchRule.NothingCloses => """
            match 1 {
                1 => 1
                2 => 2
              }
            """,
        _ => throw new ArgumentOutOfRangeException(nameof(rule)),
    };

    private static string Render(MatchRule rule, LoweredPosition position)
    {
        var match = MatchOf(rule);
        var body = position switch
        {
            LoweredPosition.FunctionBody => $$"""
                /// Answers with a number.
                pure Pick(n: Integer): Integer
                {
                  return {{match}};
                }
                """,
            LoweredPosition.VerifyRow => $$"""
                /// Answers with a number.
                pure Pick(n: Integer): Integer
                  verify "the row carries the match" {
                    (0) == {{match}}
                  }
                {
                  return 1;
                }
                """,
            LoweredPosition.ExampleValue => $$"""
                /// A holder of a number.
                shape Holder {
                  Size: Integer

                  example Ex {
                    Size: {{match}}
                  }
                }
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(position)),
        };

        return $$"""
            module Grid.{{rule}}{{position}}

            /// A traffic signal.
            union Light {
              Red
              Green
            }

            {{body}}
            """;
    }

    public static TheoryData<MatchRule, LoweredPosition> Cells()
    {
        var data = new TheoryData<MatchRule, LoweredPosition>();
        foreach (var rule in Enum.GetValues<MatchRule>())
            foreach (var position in Enum.GetValues<LoweredPosition>())
                data.Add(rule, position);
        return data;
    }

    /// <summary>
    /// Each cell reports its rule, and reports nothing else from the rule axis.
    /// The expected set is MEASURED in the function-body position and compared
    /// with the cell's, so only one side of the comparison is written down.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cells))]
    public void EveryRule_ReportsInEveryLoweredPosition(MatchRule rule, LoweredPosition position)
    {
        var reference = RuleCodesOf(Render(rule, LoweredPosition.FunctionBody));

        Assert.Equal([CodeOf(rule)], reference);
        Assert.Equal(reference, RuleCodesOf(Render(rule, position)));
    }

    private static IReadOnlyList<string> RuleCodesOf(string source)
    {
        var module = TrulicParser.Parse(source);
        var axis = Enum.GetValues<MatchRule>().Select(CodeOf).ToHashSet(StringComparer.Ordinal);
        return [.. SemanticAnalyzer.Analyze([module]).Diagnostics
            .Select(d => d.Code)
            .Where(axis.Contains)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(code => code, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Codes the per-match rule layer reports that the grid does not cross, each
    /// with the reason. A new rule lands here or on the axis; it cannot land
    /// nowhere.
    /// </summary>
    private static readonly Dictionary<string, string> RuleLayerCodesNotCrossed =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [DiagnosticCodes.NonExhaustiveMatch] =
                "the comparison-pattern catch-all advisory (#289) is a warning about an OPEN "
                + "domain, not about text the emitter drops or mistypes",
        };

    /// <summary>
    /// The rule axis is every diagnostic code the per-match rule layer names.
    /// The population is read out of the IL of
    /// <c>TransitionAnalyzer.CheckMatch</c> and the <c>Check…</c> methods it
    /// reaches on the same analyzer — a bounded set the grid does not choose —
    /// so an eighth rule fails this test until it is crossed or recorded in
    /// <see cref="RuleLayerCodesNotCrossed"/>.
    /// </summary>
    [Fact]
    public void TheRuleAxis_IsEveryCodeThePerMatchRuleLayerReports()
    {
        var analyzer = typeof(TransitionAnalyzer);
        var entry = analyzer.GetMethod(
            "CheckMatch", BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException(
                "TransitionAnalyzer.CheckMatch not found — the derived axis has no subject.");

        // The per-match rule layer: the dispatcher and every `Check…` method it
        // reaches on the analyzer. Reading the edges out of the IL means a rule
        // added later joins the population without an edit here.
        var layer = new List<MethodBase>();
        var seen = new HashSet<MethodBase> { entry };
        var pending = new Queue<MethodBase>();
        pending.Enqueue(entry);
        while (pending.Count > 0)
        {
            var method = pending.Dequeue();
            layer.Add(method);
            foreach (var callee in IlProbe.Callees(method))
            {
                if (callee.DeclaringType != analyzer
                    || !callee.Name.StartsWith("Check", StringComparison.Ordinal)
                    || !seen.Add(callee))
                {
                    continue;
                }
                pending.Enqueue(callee);
            }
        }

        var reported = layer
            .SelectMany(IlProbe.LoadedStrings)
            .Where(s => s.StartsWith("TRULIC", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);

        // Non-vacuity: if the IL read stops finding codes, fail loudly rather
        // than certify an axis derived from nothing.
        Assert.Contains(DiagnosticCodes.GuardedArmCannotCloseMatch, reported);

        var axis = Enum.GetValues<MatchRule>().Select(CodeOf).ToHashSet(StringComparer.Ordinal);

        var uncrossed = reported
            .Where(code => !axis.Contains(code) && !RuleLayerCodesNotCrossed.ContainsKey(code))
            .OrderBy(code => code, StringComparer.Ordinal)
            .ToList();
        Assert.True(uncrossed.Count == 0,
            "The per-match rule layer reports code(s) this grid neither crosses nor records: "
            + string.Join(", ", uncrossed)
            + ". Add a MatchRule for each, or an entry to RuleLayerCodesNotCrossed with the reason.");

        var stale = axis
            .Where(code => !reported.Contains(code))
            .OrderBy(code => code, StringComparer.Ordinal)
            .ToList();
        Assert.True(stale.Count == 0,
            "This grid crosses code(s) the per-match rule layer no longer reports: "
            + string.Join(", ", stale));
    }

    /// <summary>
    /// The position axis is every emitted root a <c>match</c> can occupy. The
    /// fixture writes the same match once per position; the ROOT OWNER is asked
    /// how many of them it reaches, so a position the owner stops enumerating —
    /// or a new one it starts to — fails here rather than losing its cells in
    /// silence.
    /// </summary>
    [Fact]
    public void TheLoweredPositions_AreEveryMatchBearingEmittedRoot()
    {
        var module = TrulicParser.Parse("""
            module Grid.AllPositions

            /// A holder of a number.
            shape Holder {
              Size: Integer

              example Ex {
                Size: match 1 {
                  1 => 1
                  _ => 0
                }
              }
            }

            /// Answers with a number.
            pure Pick(n: Integer): Integer
              verify "the row carries a match" {
                (0) == match 1 {
                  1 => 1
                  _ => 0
                }
              }
            {
              return match 1 {
                1 => 1
                _ => 0
              };
            }
            """);

        var bearing = ExpressionRootEnumerator.EmittedRoots(module)
            .Count(root => ContainsMatch(root.Node));

        Assert.Equal(Enum.GetValues<LoweredPosition>().Length, bearing);
    }

    private static bool ContainsMatch(AstNode node) =>
        node is MatchExpr || AstWalk.Children(node).Any(ContainsMatch);
}
