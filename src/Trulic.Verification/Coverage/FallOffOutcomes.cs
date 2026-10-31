using System;
using System.Collections.Generic;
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
    // A guard of more leaves than this is not enumerated: every side of it
    // stays an outcome.
    private const int MaxEnumeratedLeaves = 12;

    /// <summary>The fall-off sides of every match in <paramref name="fn"/>'s body.</summary>
    public static IReadOnlySet<OutcomeKey> Of(FunctionDecl fn)
    {
        ArgumentNullException.ThrowIfNull(fn);
        var keys = new HashSet<OutcomeKey>();
        if (fn.Body is not null) Visit(fn.Body, keys);
        return keys;
    }

    private static void Visit(AstNode node, HashSet<OutcomeKey> keys)
    {
        if (node is MatchExpr match) AddSides(match, keys);
        foreach (var child in AstWalk.EvaluatedChildren(node))
            Visit(child, keys);
    }

    private static void AddSides(MatchExpr match, HashSet<OutcomeKey> keys)
    {
        var live = MatchArmSubsumption.LiveArms(match);
        for (var i = 0; i < live.Count; i++)
            if (live[i].Arm.Guard is { } guard && NoLaterArmMatches(live, i))
                AddSides(guard, keys);
    }

    private static bool NoLaterArmMatches(List<(MatchArm Arm, int Index)> live, int arm)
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
        var leaves = ExpressionEmitter.GuardLeaves(guard);
        if (leaves.Count > MaxEnumeratedLeaves) return;
        var intoTheArm = new HashSet<int>();
        for (var bits = 0; bits < 1 << leaves.Count; bits++)
        {
            var taken = new List<int>();
            var leaf = 0;
            if (Evaluate(guard, bits, taken, ref leaf))
                intoTheArm.UnionWith(taken);
        }
        for (var outcome = 0; outcome < 2 * leaves.Count; outcome++)
            if (!intoTheArm.Contains(outcome))
                keys.Add(OutcomeKey.At(guard.Location, BranchSiteKind.Guard, outcome));
    }

    // Short-circuit evaluation of the guard's spine with leaf i set to bit i
    // of `bits`, recording the side (2i false, 2i + 1 true) of each leaf it
    // evaluates, as the emitted RecordGuard does.
    private static bool Evaluate(AstNode node, int bits, List<int> taken, ref int leaf)
    {
        if (node is BinaryExpr { Operator: "&&" or "||" } bin)
        {
            var start = leaf;
            var left = Evaluate(bin.Left, bits, taken, ref leaf);
            if (bin.Operator == "&&" ? !left : left)
            {
                leaf = start + ExpressionEmitter.GuardLeaves(bin).Count;
                return left;
            }
            return Evaluate(bin.Right, bits, taken, ref leaf);
        }
        var value = ((bits >> leaf) & 1) == 1;
        taken.Add((2 * leaf) + (value ? 1 : 0));
        leaf++;
        return value;
    }
}
