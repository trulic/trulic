using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Verification.Coverage;

/// <summary>
/// The arms of a match the emitter keeps, read from its emitted branch site,
/// which records one outcome per kept arm by its written index
/// (<see cref="BranchSiteKind.Match"/>). A reader that holds the written
/// tree asks here: an arm the emitter drops after a Boolean pair or a numeric
/// cover never runs, and only the rewritten tree or the site tells it is
/// dropped (§6.6.2).
/// </summary>
internal static class EmittedArms
{
    /// <summary>The site in <paramref name="sites"/> that instruments
    /// <paramref name="match"/>, or null.</summary>
    public static EmittedBranchSite? SiteOf(MatchExpr match, IEnumerable<EmittedBranchSite>? sites) =>
        sites?.FirstOrDefault(site => site.Kind == BranchSiteKind.Match
            && site.Location.Line == match.Location.Line && site.Location.Column == match.Location.Column);

    /// <summary>The arms of <paramref name="match"/> that <paramref name="site"/>
    /// records an outcome for, with their written index; null when there is no site.</summary>
    public static IReadOnlyList<(MatchArm Arm, int Index)>? Recorded(MatchExpr match, EmittedBranchSite? site) =>
        site is null ? null
            : [.. match.Arms.Select((arm, index) => (arm, index))
                .Where(entry => site.Outcomes.Any(outcome => outcome.OutcomeId == entry.index))];

    /// <summary>
    /// Whether <paramref name="block"/> returns or rejects on every path as
    /// it is emitted (<see cref="ExpressionEmitter.FallOff"/>):
    /// each match exits when every arm its site records exits. A match with
    /// no site reads the arms its text keeps (<see cref="MatchArmSubsumption.LiveArms(MatchExpr)"/>).
    /// </summary>
    public static bool Exits(Block block, Func<MatchExpr, EmittedBranchSite?> siteOf) =>
        ExpressionEmitter.FallOff(block, analysis: null, match => Recorded(match, siteOf(match))) is null;
}
