using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

namespace Trulic.Verification.Coverage;

/// <summary>
/// The guard sides that leave a match with no arm (#302): a side of a guarded
/// arm that no evaluation through it ends with the guard true, where no later
/// arm can match what the arm's pattern matched — the arm is the last, or
/// every later arm names another variant of the union. The match's
/// exhaustiveness claim proves no input takes one, and the build is red on
/// that claim whenever it does not hold, so coverage counts these sides as
/// dead outcomes: they are left out of the report's totals and owe no row.
/// No TRULIC3022 names one: there is no written code to remove, and the
/// exhaustiveness proof is the evidence. A side that can still lead into the
/// arm is an outcome like any other.
/// </summary>
public static class FallOffOutcomes
{
    /// <summary>The fall-off sides of every match in <paramref name="fn"/>'s body. A
    /// match reads the arms its emitted site in <paramref name="sites"/> records,
    /// which are the arms the emitter keeps; a match with no site reads
    /// <see cref="MatchArmSubsumption.LiveArms(MatchExpr, ModuleAnalysis)"/>.</summary>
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
        var site = sites.FirstOrDefault(site => site.Kind == BranchSiteKind.Match
            && site.Location.Line == match.Location.Line && site.Location.Column == match.Location.Column);
        IReadOnlyList<(MatchArm Arm, int Index)> live = site is null
            ? MatchArmSubsumption.LiveArms(match, analysis)
            : [.. match.Arms.Select((arm, index) => (arm, index))
                .Where(entry => site.Outcomes.Any(outcome => outcome.OutcomeId == entry.index))];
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

    // The leaf sides (2i false, 2i + 1 true, as the emitted RecordGuard
    // records them) that some short-circuit evaluation of `node` takes on its
    // way to true, and those on its way to false, with the leaves read as
    // free: each leaf can be either value, so every subexpression can end
    // either way and an evaluation of `a && b` that ends true is one of `a`
    // ending true followed by one of `b` ending true. Linear in the leaves.
    private static (HashSet<int> True, HashSet<int> False) Sides(AstNode node, ref int leaf)
    {
        if (node is BinaryExpr { Operator: "&&" or "||" } bin)
        {
            var (leftTrue, leftFalse) = Sides(bin.Left, ref leaf);
            var (rightTrue, rightFalse) = Sides(bin.Right, ref leaf);
            // `&&`: true is left true then right true; false is left false,
            // or left true then right false. `||` is the mirror.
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
