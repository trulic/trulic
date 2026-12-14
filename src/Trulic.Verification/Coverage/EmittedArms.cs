using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;

namespace Trulic.Verification.Coverage;

/// <summary>The arms of a <c>match</c> its emitted branch site records, and whether a block exits when a <c>match</c>
/// takes only those arms.</summary>
internal static class EmittedArms
{
    /// <summary>The emitted branch site of <paramref name="match"/>, or null when <paramref name="sites"/> records
    /// none.</summary>
    public static EmittedBranchSite? SiteOf(BoundMatch match, IEnumerable<EmittedBranchSite>? sites) =>
        sites?.FirstOrDefault(site => site.Kind == BranchSiteKind.Match
            && site.Location.Line == match.Location.Line && site.Location.Column == match.Location.Column);

    /// <summary>The arms of <paramref name="match"/> <paramref name="site"/> records an outcome for, each with its
    /// written index, or null without a site.</summary>
    public static IReadOnlyList<(BoundMatchArm Arm, int Index)>? Recorded(BoundMatch match, EmittedBranchSite? site) =>
        site is null ? null
            : [.. match.Arms.Select((arm, index) => (arm, index))
                .Where(entry => site.Outcomes.Any(outcome => outcome.OutcomeId == entry.index))];

    /// <summary>Whether every path through <paramref name="block"/> returns or rejects, when each <c>match</c> takes the
    /// arms its emitted site records.</summary>
    public static bool Exits(BoundBlock block, Func<BoundMatch, EmittedBranchSite?> siteOf) =>
        BodyFlow.FallOff(block, hir: null, match => Recorded(match, siteOf(match))) is null;
}
