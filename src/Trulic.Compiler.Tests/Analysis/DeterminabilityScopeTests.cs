using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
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
    /// <c>LambdaExpr.Body</c>, so an undetermined closure there makes the
    /// requirement undetermined, exactly as it does outside the lambda.
    /// </summary>
    [Fact]
    public void AnUndeterminedClosureInALambdaBody_LeavesTheRequirementUndetermined()
    {
        var func = Rewritten(
            "module Probe.App\n\nimport Probe.Mid { Flag }\n\n"
            + "pure Pick(xs: List<Integer>, f: Flag, p: Boolean): List<Integer>\n"
            + "  verify \"row 1\" {\n    ([1], true, false) == [1]\n  }\n"
            + "{\n"
            + "  return xs.map(x => match f {\n"
            + "    true => x\n"
            + "    false => x\n"
            + "    _ when p => 3\n"
            + "  });\n"
            + "}\n",
            "Pick");

        Assert.False(ComplexityAnalyzer.RequiredTracesAreDetermined(func),
            "The count enters the lambda body, so the arm count there turns on the subject's "
            + "unanswerable Boolean typing, as it does in the counted position outside a lambda.");
    }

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
    /// Without it, both assertions above would be satisfied by a method that
    /// answered "determined" unconditionally.
    /// </summary>
    [Fact]
    public void AnUndeterminedClosureInACountedPosition_LeavesTheRequirementUndetermined()
    {
        var func = Rewritten(
            "module Probe.App\n\nimport Probe.Mid { Flag }\n\n"
            + "pure Pick(f: Flag, p: Boolean): Integer\n"
            + "  verify \"row 1\" {\n    (true, false) == 1\n  }\n"
            + "{\n"
            + "  return match f {\n"
            + "    true => 1\n"
            + "    false => 2\n"
            + "    _ when p => 3\n"
            + "  };\n"
            + "}\n",
            "Pick");

        Assert.False(ComplexityAnalyzer.RequiredTracesAreDetermined(func),
            "The subject's Boolean typing is unanswerable from this module set and the pair WOULD "
            + "close the match, so the arm count turns on it. This is the shape the decline is for.");
    }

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
            "lambda" =>
                "pure Pick(xs: List<Integer>, f: Flag, p: Boolean): List<Integer>\n"
                + "  verify \"row 1\" {\n    ([1], true, false) == [1]\n  }\n"
                + "{\n  return xs.map(x => match f {\n    true => x\n    false => x\n    _ when p => 3\n  });\n}\n",
            _ =>
                "pure Pick(f: Flag, p: Boolean): Integer\n"
                + "  verify \"row 1\" {\n    (true, false) == 1\n  }\n"
                + "{\n  return match f {\n    true => 1\n    false => 2\n    _ when p => 3\n  };\n}\n",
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
