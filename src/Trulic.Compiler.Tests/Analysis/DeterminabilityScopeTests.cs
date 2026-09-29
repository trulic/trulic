using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Compiler.Tests.Analysis;

/// <summary>
/// `RequiredTracesAreDetermined` and `RequiredDistinctTraces` must answer over
/// the SAME nodes. The count reads `MatchArmSubsumption.LiveArms`, so it skips
/// the arms that list drops; a determinability walk that visits more than
/// that reports a function undetermined because of a match whose typing the
/// count never consulted — and the caller then SKIPS a coverage obligation on a
/// legal program whose requirement was exactly computable.
/// <para>
/// That direction is invisible: no diagnostic fires either way, and the LSP's
/// partial module closure — the surface this PR fixes TRULIC3005 flapping on —
/// is precisely where an unresolved subject is normal. So the two answers come
/// from one traversal, and these are the differentials that hold it there.
/// </para>
/// </summary>
public class DeterminabilityScopeTests
{
    // The chain `Flag -> Bit -> Boolean` with `Probe.Deep` withheld, so the
    // subject's Boolean typing is genuinely unanswerable and the closure is
    // undetermined. Rewritten against the PARTIAL set, exactly as
    // `TraceCoverageChecker` rewrites what it is handed.
    private static ModuleDecl Mid() =>
        TrulicParser.Parse("module Probe.Mid\n\nimport Probe.Deep { Bit }\n\ntype Flag: Bit\n");

    private static FunctionDecl Rewritten(string appSource, string function)
    {
        var app = TrulicParser.Parse(appSource);
        var scope = new List<ModuleDecl> { Mid(), app };
        var rewritten = UfcsRewriter.RewriteModule(
            app, allModules: scope, moduleLookup: UfcsRewriter.BuildModuleLookup(scope));
        return rewritten.Declarations.OfType<FunctionDecl>().Single(f => f.Name == function);
    }

    /// <summary>
    /// The undetermined pair sits in an arm the wildcard above it already
    /// killed. `LiveArms` drops that arm, so the count never reads its typing —
    /// the requirement is fully determined and the caller must still check it.
    /// </summary>
    [Fact]
    public void AnUndeterminedClosureInADeadArm_LeavesTheRequirementDetermined()
    {
        var func = Rewritten(
            "module Probe.App\n\nimport Probe.Mid { Flag }\n\n"
            + "pure Pick(n: Integer, f: Flag): Integer\n"
            + "  verify \"row 1\" {\n    (1, true) == 0\n  }\n"
            + "{\n"
            + "  return match n {\n"
            + "    _ => 0\n"
            + "    1 => match f {\n"
            + "      true => 1\n"
            + "      false => 2\n"
            + "    }\n"
            + "  };\n"
            + "}\n",
            "Pick");

        Assert.True(ComplexityAnalyzer.RequiredTracesAreDetermined(func),
            "The undetermined match is in an arm LiveArms drops, so RequiredDistinctTraces never "
            + "consulted its typing. Reporting the function undetermined skips a coverage "
            + "obligation whose requirement was exactly computable.");
    }

    /// <summary>
    /// A lambda body is a counted position (#659): the count enters
    /// <c>LambdaExpr.Body</c>. The guard <c>p &amp;&amp; q</c> makes the two
    /// typings straddle the <c>/ 4</c> step (TCC 5 against 2), so the
    /// requirement itself turns on the unanswerable typing.
    /// </summary>
    [Fact]
    public void AnUndeterminedClosureInALambdaBody_LeavesTheRequirementUndetermined()
    {
        var func = Rewritten(LambdaPick("p && q"), "Pick");

        Assert.False(ComplexityAnalyzer.RequiredTracesAreDetermined(func),
            "The count enters the lambda body, and there the typing moves the requirement from 1 to 2.");
    }

    /// <summary>
    /// The control for the lambda fixture: the typings move the arm set and TCC
    /// (4 against 2), but both give one required trace, so the requirement is
    /// determined and the check must run.
    /// </summary>
    [Fact]
    public void AnUndeterminedClosureInALambdaBody_ThatMovesNoRequirement_LeavesItDetermined()
    {
        var func = Rewritten(LambdaPick("p"), "Pick");

        Assert.True(ComplexityAnalyzer.RequiredTracesAreDetermined(func),
            "Both typings give the same required trace count. Declining suppresses a check whose "
            + "answer was never in doubt.");
    }

    private const string AppHeader = "module Probe.App\n\nimport Probe.Mid { Flag }\n\n";

    private static string LambdaPick(string guard) =>
        AppHeader
        + "pure Pick(xs: List<Integer>, f: Flag, p: Boolean, q: Boolean): List<Integer>\n"
        + "  verify \"row 1\" {\n    ([1], true, false, false) == [1]\n  }\n"
        + "{\n"
        + "  return xs.map(x => match f {\n"
        + "    true => x\n"
        + "    false => x\n"
        + "    _ when " + guard + " => 0 - x\n"
        + "  });\n"
        + "}\n";

    /// <summary>
    /// A TERMINAL unguarded <c>true</c>/<c>false</c> pair — nothing after it.
    /// The two typings give different CLOSING BOUNDARIES (the pair's index
    /// versus <c>-1</c>), but identical <c>LiveArms</c>, because no arm sits
    /// past the boundary for the closer to drop. The requirement is therefore
    /// exactly known and the check must run.
    /// <para>
    /// The boundary is a proxy; the count consumes the arm set. Declining on a
    /// difference in the proxy suppresses TRULIC3005 on a fully determined
    /// obligation.
    /// </para>
    /// </summary>
    [Fact]
    public void ATerminalBooleanPair_LeavesTheRequirementDetermined()
    {
        var func = Rewritten(
            "module Probe.App\n\nimport Probe.Mid { Flag }\n\n"
            + "pure Pick(f: Flag): Integer\n"
            + "  verify \"row 1\" {\n    (true) == 1\n  }\n"
            + "{\n"
            + "  return match f {\n"
            + "    true => 1\n"
            + "    false => 2\n"
            + "  };\n"
            + "}\n",
            "Pick");

        Assert.True(ComplexityAnalyzer.RequiredTracesAreDetermined(func),
            "Both typings yield the same live-arm set, so the arm-derived count is identical "
            + "either way. Declining here suppresses a check whose answer was never in doubt.");
    }

    /// <summary>
    /// The anti-vacuity control, and the direction the decline exists for.
    /// The subject's Boolean typing is unanswerable, and it decides the
    /// requirement: TCC 5 (two required traces) if the guarded arm is live,
    /// TCC 2 (one) if the pair closes the match.
    /// </summary>
    [Fact]
    public void AnUndeterminedClosureInACountedPosition_LeavesTheRequirementUndetermined()
    {
        var func = Rewritten(CountedPick("p && q", table: false), "Pick");

        Assert.False(ComplexityAnalyzer.RequiredTracesAreDetermined(func),
            "The typing moves the requirement from 1 to 2. This is the shape the decline is for.");
    }

    /// <summary>
    /// The typing moves the arm set, but not the requirement: TCC 4 or 2 both
    /// give one trace. Determinability is a property of the requirement, not of
    /// the arm set it is computed from.
    /// </summary>
    [Fact]
    public void AnUndeterminedClosureThatMovesNoRequirement_LeavesItDetermined()
    {
        var func = Rewritten(CountedPick("p", table: false), "Pick");

        Assert.True(ComplexityAnalyzer.RequiredTracesAreDetermined(func),
            "Both typings give the same required trace count.");
    }

    /// <summary>
    /// The consequence at the diagnostic altitude. The table demands three
    /// traces under either typing, so a false decline would also drop that
    /// independent obligation. With one row, TRULIC3005 must fire from the
    /// partial module set.
    /// </summary>
    [Fact]
    public void AnIndependentTableObligation_SurvivesAnUndeterminedClosure()
    {
        var app = TrulicParser.Parse(CountedPick("p", table: true));
        var errors = SemanticAnalyzer.Analyze([Mid(), app]).Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToList();

        Assert.Contains(errors, d => d.Code == DiagnosticCodes.InsufficientHappyPathDistinctTraces
            && d.Message.Contains("requires 3 distinct", System.StringComparison.Ordinal));
    }

    private static string CountedPick(string guard, bool table) =>
        AppHeader
        + "pure Pick(f: Flag, p: Boolean, q: Boolean, n: Integer): Integer\n"
        + "  verify \"row 1\" {\n    (true, false, false, 1) == 1\n  }\n"
        + "{\n"
        + "  let k = match f {\n"
        + "    true => 1\n"
        + "    false => 2\n"
        + "    _ when " + guard + " => 3\n"
        + "  };\n"
        + (table
            ? "  let t = table (n) {\n    (> 5) => n - 5\n    (> 0) => n\n    (_) => 0 - n\n  };\n  return t + k;\n"
            : "  return k;\n")
        + "}\n";

    /// <summary>
    /// The same three shapes crossed against the resolved set: with
    /// `Probe.Deep` present every subject types, so every one of them is
    /// determined. Pins that the fixtures' undeterminedness comes from the
    /// withheld module and not from something structural in the shapes.
    /// </summary>
    [Theory]
    [InlineData("dead-arm")]
    [InlineData("lambda")]
    [InlineData("counted")]
    public void WithTheChainResolved_EveryShapeIsDetermined(string shape)
    {
        var body = shape switch
        {
            "dead-arm" =>
                "pure Pick(n: Integer, f: Flag): Integer\n"
                + "  verify \"row 1\" {\n    (1, true) == 0\n  }\n"
                + "{\n  return match n {\n    _ => 0\n    1 => match f {\n"
                + "      true => 1\n      false => 2\n    }\n  };\n}\n",
            "lambda" => LambdaPick("p && q")[AppHeader.Length..],
            _ => CountedPick("p && q", table: false)[AppHeader.Length..],
        };

        var deep = TrulicParser.Parse("module Probe.Deep\n\ntype Bit: Boolean\n");
        var app = TrulicParser.Parse(
            "module Probe.App\n\nimport Probe.Mid { Flag }\n\n" + body);
        var scope = new List<ModuleDecl> { deep, Mid(), app };
        var rewritten = UfcsRewriter.RewriteModule(
            app, allModules: scope, moduleLookup: UfcsRewriter.BuildModuleLookup(scope));
        var func = rewritten.Declarations.OfType<FunctionDecl>().Single();

        Assert.True(ComplexityAnalyzer.RequiredTracesAreDetermined(func));
    }
}
