using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Verification.Coverage;

internal static class EmittedArms
{
    public static EmittedBranchSite? SiteOf(MatchExpr match, IEnumerable<EmittedBranchSite>? sites) =>
        sites?.FirstOrDefault(site => site.Kind == BranchSiteKind.Match
            && site.Location.Line == match.Location.Line && site.Location.Column == match.Location.Column);

    public static IReadOnlyList<(MatchArm Arm, int Index)>? Recorded(MatchExpr match, EmittedBranchSite? site) =>
        site is null ? null
            : [.. match.Arms.Select((arm, index) => (arm, index))
                .Where(entry => site.Outcomes.Any(outcome => outcome.OutcomeId == entry.index))];

    public static bool Exits(Block block, Func<MatchExpr, EmittedBranchSite?> siteOf) =>
        ExpressionEmitter.FallOff(block, analysis: null, match => Recorded(match, siteOf(match))) is null;
}
