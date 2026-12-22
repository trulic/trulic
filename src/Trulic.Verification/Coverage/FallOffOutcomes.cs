using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;

namespace Trulic.Verification.Coverage;

public static class FallOffOutcomes
{
    internal static IReadOnlySet<OutcomeKey> Of(
        BoundBlock? body, BoundModule hir, IReadOnlyList<EmittedBranchSite> sites)
    {
        var keys = new HashSet<OutcomeKey>();
        if (body is not null)
        {
            var scratch = new List<BoundNode>(32);
            Visit(body, keys, hir, sites, scratch);
        }
        return keys;
    }

    internal static void AddFromMatches(
        IEnumerable<BoundMatch> matches, HashSet<OutcomeKey> keys, BoundModule hir, IReadOnlyList<EmittedBranchSite> sites)
    {
        foreach (var match in matches)
            AddSides(match, keys, hir, sites);
    }

    private static void Visit(
        BoundNode node, HashSet<OutcomeKey> keys, BoundModule hir, IReadOnlyList<EmittedBranchSite> sites, List<BoundNode> scratch)
    {
        if (node is BoundExpr value)
            node = HirBinder.Unwrap(value);
        if (node is BoundMatch match) AddSides(match, keys, hir, sites);
        var start = scratch.Count;
        BoundDecisionSites.AppendEvaluatedChildren(node, scratch);
        var end = scratch.Count;
        for (var i = start; i < end; i++)
            Visit(scratch[i], keys, hir, sites, scratch);
        scratch.RemoveRange(start, end - start);
    }

    private static void AddSides(
        BoundMatch match, HashSet<OutcomeKey> keys, BoundModule hir, IReadOnlyList<EmittedBranchSite> sites)
    {
        var live = EmittedArms.Recorded(match, EmittedArms.SiteOf(match, sites))
            ?? hir.LiveArms(match);
        for (var i = 0; i < live.Count; i++)
            if (live[i].Arm.Guard is { } guard && NoLaterArmMatches(live, i))
                AddSides(guard, keys);
    }

    private static bool NoLaterArmMatches(IReadOnlyList<(BoundMatchArm Arm, int Index)> live, int arm)
    {
        if (arm == live.Count - 1) return true;
        var variant = MatchArmSubsumption.VariantName(live[arm].Arm.Pattern.Syntax);
        if (variant is null) return false;
        for (var j = arm + 1; j < live.Count; j++)
            if (MatchArmSubsumption.VariantName(live[j].Arm.Pattern.Syntax) is not { } other
                || string.Equals(other, variant, StringComparison.Ordinal))
                return false;
        return true;
    }

    private static void AddSides(BoundExpr guard, HashSet<OutcomeKey> keys)
    {
        var leaf = 0;
        var (intoTheArm, _) = Sides(guard, ref leaf);
        for (var outcome = 0; outcome < 2 * leaf; outcome++)
            if (!intoTheArm.Contains(outcome))
                keys.Add(OutcomeKey.At(guard.Location, BranchSiteKind.Guard, outcome));
    }

    private static (HashSet<int> True, HashSet<int> False) Sides(BoundExpr node, ref int leaf)
    {
        if (HirBinder.Unwrap(node) is BoundBinary { Operator: "&&" or "||" } bin)
        {
            var (leftTrue, leftFalse) = Sides(bin.Left, ref leaf);
            var (rightTrue, rightFalse) = Sides(bin.Right, ref leaf);
            var (shortCircuit, goesOn, rightSame, rightOther) = bin.Operator == "&&"
                ? (leftFalse, leftTrue, rightTrue, rightFalse)
                : (leftTrue, leftFalse, rightFalse, rightTrue);
            var same = new HashSet<int>(goesOn);
            same.UnionWith(rightSame);
            var other = new HashSet<int>(shortCircuit);
            other.UnionWith(goesOn);
            other.UnionWith(rightOther);
            return bin.Operator == "&&" ? (same, other) : (other, same);
        }
        var index = leaf++;
        return ([(2 * index) + 1], [2 * index]);
    }
}
