using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Hir;
using Trulic.Verification.Coverage;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Mutation;

internal static class ControlPrerequisites
{
    internal sealed record Prerequisite(
        BranchSiteKind Kind, SourceLocation Site, SourceLocation From, SourceLocation To, IReadOnlyList<int> Outcomes);

    public static Dictionary<string, List<Prerequisite>> Of(
        IReadOnlyList<ParsedModule> modules, IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables)
    {
        var all = new Dictionary<string, List<Prerequisite>>(StringComparer.Ordinal);
        foreach (var module in modules)
            Collect(Smt.EngineModules.Bind(module, modules), branchTables, all);
        return all;
    }

    public static Dictionary<string, List<Prerequisite>> Of(
        IReadOnlyList<BoundModule> boundModules, IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables)
    {
        var all = new Dictionary<string, List<Prerequisite>>(StringComparer.Ordinal);
        foreach (var bound in boundModules)
            Collect(bound, branchTables, all);
        return all;
    }

    private static void Collect(
        BoundModule bound,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables,
        Dictionary<string, List<Prerequisite>> all)
    {
        foreach (var owner in BoundCheckOwner.Of(bound))
        {
            if (!owner.Evaluates) continue;
            var found = new List<Prerequisite>();
            foreach (var check in owner.Checks) Guard(check.Condition, found, BranchSiteKind.Check);
            if (owner.Body is { } body) Visit(body, found, branchTables.GetValueOrDefault(owner.Target));
            if (found.Count > 0) all[owner.Target] = found;
        }
    }

    private static void Visit(BoundNode node, List<Prerequisite> found, IReadOnlyList<EmittedBranchSite>? sites)
    {
        if (node is BoundExpr value)
            node = HirBinder.Unwrap(value);
        if (node is BoundBlock { Form: BoundBlockForm.Block } block) FallThrough(block, found, sites);
        var condition = node switch { BoundIf s => s.Condition, BoundConditional e => e.Condition, _ => null };
        if (condition is not null && HirBinder.Unwrap(condition) is BoundBinary { Operator: "&&" or "||" })
            Guard(condition, found, BranchSiteKind.Condition);
        if (node is BoundMatch match)
            foreach (var arm in match.Arms)
                if (arm.Guard is { } guard) Guard(guard, found);
        foreach (var child in HirWalk.Children(node)) Visit(child, found, sites);
    }

    private static void FallThrough(BoundBlock block, List<Prerequisite> found, IReadOnlyList<EmittedBranchSite>? sites)
    {
        if (block.End is not { } end) return;
        for (var i = 0; i < block.Statements.Length; i++)
        {
            if (block.Statements[i] is not BoundIf { Else: null } ifs
                || !EmittedArms.Exits(ifs.Then, match => EmittedArms.SiteOf(match, sites)))
                continue;
            BoundNode? next = i + 1 < block.Statements.Length ? block.Statements[i + 1] : block.Result;
            if (next is null) continue;
            // Outcome 0 is an if's false side (BranchSiteKind.If).
            found.Add(new Prerequisite(BranchSiteKind.If, ifs.Location, next.Location, end, [0]));
        }
    }

    private static void Guard(BoundExpr guard, List<Prerequisite> found, BranchSiteKind kind = BranchSiteKind.Guard)
    {
        var leaves = GuardLeaves.Of(guard);
        var index = new Dictionary<BoundExpr, int>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < leaves.Count; i++) index[leaves[i]] = i;
        Spine(guard, [], guard.Location, index, found, kind);
    }

    private static void Spine(
        BoundExpr node, List<int> needed, SourceLocation site, Dictionary<BoundExpr, int> index, List<Prerequisite> found, BranchSiteKind kind)
    {
        if (HirBinder.Unwrap(node) is BoundBinary { Operator: "&&" or "||" } bin)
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

    private static List<int>? Evaluates(BoundExpr node, bool value, Dictionary<BoundExpr, int> index)
    {
        if (HirBinder.Unwrap(node) is BoundBinary { Operator: "&&" or "||" } bin)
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
