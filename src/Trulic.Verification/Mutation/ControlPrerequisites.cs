using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Verification.Coverage;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.CodeGen;

namespace Trulic.Verification.Mutation;

internal static class ControlPrerequisites
{
    internal sealed record Prerequisite(
        BranchSiteKind Kind, SourceLocation Site, SourceLocation From, SourceLocation To, IReadOnlyList<int> Outcomes);

    public static Dictionary<string, List<Prerequisite>> Of(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables)
    {
        var all = new Dictionary<string, List<Prerequisite>>(StringComparer.Ordinal);
        foreach (var module in modules)
            foreach (var fn in CheckOwners.Functions(module))
            {
                if (fn.Body is null) continue;
                var found = new List<Prerequisite>();
                foreach (var check in fn.Checks) Guard(check.Condition, found, BranchSiteKind.Check);
                var sites = branchTables.GetValueOrDefault(CheckOwners.Target(module, fn));
                Visit(fn.Body, found, sites);
                if (found.Count > 0) all[CheckOwners.Target(module, fn)] = found;
            }
        return all;
    }

    private static void Visit(AstNode node, List<Prerequisite> found, IReadOnlyList<EmittedBranchSite>? sites)
    {
        if (node is Block block) FallThrough(block, found, sites);
        var condition = node switch { IfStatement s => s.Condition, IfExpr e => e.Condition, _ => null };
        if (condition is BinaryExpr { Operator: "&&" or "||" }) Guard(condition, found, BranchSiteKind.Condition);
        if (node is MatchExpr match)
            foreach (var arm in match.Arms)
                if (arm.Guard is { } guard) Guard(guard, found);
        foreach (var child in AstWalk.Children(node)) Visit(child, found, sites);
    }

    private static void FallThrough(Block block, List<Prerequisite> found, IReadOnlyList<EmittedBranchSite>? sites)
    {
        if (block.End is not { } end) return;
        for (var i = 0; i < block.Statements.Count; i++)
        {
            if (block.Statements[i] is not IfStatement { ElseBlock: null } ifs
                || !EmittedArms.Exits(ifs.ThenBlock, match => EmittedArms.SiteOf(match, sites)))
                continue;
            AstNode? next = i + 1 < block.Statements.Count ? block.Statements[i + 1] : block.TrailingExpr;
            if (next is null) continue;
            // Outcome 0 is an if's false side (BranchSiteKind.If).
            found.Add(new Prerequisite(BranchSiteKind.If, ifs.Location, next.Location, end, [0]));
        }
    }

    private static void Guard(AstNode guard, List<Prerequisite> found, BranchSiteKind kind = BranchSiteKind.Guard)
    {
        var leaves = ExpressionEmitter.GuardLeaves(guard);
        var index = new Dictionary<AstNode, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < leaves.Count; i++) index[leaves[i]] = i;
        Spine(guard, [], guard.Location, index, found, kind);
    }

    private static void Spine(
        AstNode node, List<int> needed, SourceLocation site, Dictionary<AstNode, int> index, List<Prerequisite> found, BranchSiteKind kind)
    {
        if (node is BinaryExpr { Operator: "&&" or "||" } bin)
        {
            Spine(bin.Left, needed, site, index, found, kind);
            // Leaf i reports 2i when false and 2i + 1 when true.
            var goOn = bin.Operator == "&&";
            var left = Evaluates(bin.Left, goOn, index);
            Spine(bin.Right, left is null ? needed : [.. needed, .. left], site, index, found, kind);
            return;
        }
        if (needed.Count > 0 && node.End is { } end)
            found.Add(new Prerequisite(kind, site, node.Location, end, needed));
    }

    private static List<int>? Evaluates(AstNode node, bool value, Dictionary<AstNode, int> index)
    {
        if (node is BinaryExpr { Operator: "&&" or "||" } bin)
        {
            // `x && y` is true only when both are; `x || y` false only when both are.
            if ((bin.Operator == "&&") != value) return null;
            var left = Evaluates(bin.Left, value, index);
            var right = Evaluates(bin.Right, value, index);
            return left is null || right is null ? null : [.. left, .. right];
        }
        return index.TryGetValue(node, out var leaf) ? [(2 * leaf) + (value ? 1 : 0)] : null;
    }
}
