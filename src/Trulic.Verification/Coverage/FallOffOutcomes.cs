using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Lowering;

namespace Trulic.Verification.Coverage;

public static class FallOffOutcomes
{
    internal static IReadOnlySet<OutcomeKey> Of(
        FunctionDecl fn, ModuleAnalysis analysis, IReadOnlyList<EmittedBranchSite> sites)
    {
        ArgumentNullException.ThrowIfNull(fn);
        var keys = new HashSet<OutcomeKey>();
        if (fn.Body is not null) Visit(fn.Body, keys, analysis, sites);
        return keys;
    }

    private static void Visit(
        AstNode node, HashSet<OutcomeKey> keys, ModuleAnalysis analysis, IReadOnlyList<EmittedBranchSite> sites)
    {
        if (node is MatchExpr match) AddSides(match, keys, analysis, sites);
        foreach (var child in AstWalk.EvaluatedChildren(node))
            Visit(child, keys, analysis, sites);
    }

    private static void AddSides(
        MatchExpr match, HashSet<OutcomeKey> keys, ModuleAnalysis analysis, IReadOnlyList<EmittedBranchSite> sites)
    {
        var live = EmittedArms.Recorded(match, EmittedArms.SiteOf(match, sites))
            ?? MatchArmSubsumption.LiveArms(match, analysis);
        for (var i = 0; i < live.Count; i++)
            if (live[i].Arm.Guard is { } guard && NoLaterArmMatches(live, i))
                AddSides(guard, keys);
    }

    private static bool NoLaterArmMatches(IReadOnlyList<(MatchArm Arm, int Index)> live, int arm)
    {
        if (arm == live.Count - 1) return true;
        var variant = MatchArmSubsumption.VariantName(live[arm].Arm.Pattern);
        if (variant is null) return false;
        for (var j = arm + 1; j < live.Count; j++)
            if (MatchArmSubsumption.VariantName(live[j].Arm.Pattern) is not { } other
                || string.Equals(other, variant, StringComparison.Ordinal))
                return false;
        return true;
    }

    private static void AddSides(AstNode guard, HashSet<OutcomeKey> keys)
    {
        var leaf = 0;
        var (intoTheArm, _) = Sides(guard, ref leaf);
        for (var outcome = 0; outcome < 2 * leaf; outcome++)
            if (!intoTheArm.Contains(outcome))
                keys.Add(OutcomeKey.At(guard.Location, BranchSiteKind.Guard, outcome));
    }

    private static (HashSet<int> True, HashSet<int> False) Sides(AstNode node, ref int leaf)
    {
        if (node is BinaryExpr { Operator: "&&" or "||" } bin)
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
