using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Verification.Coverage;

namespace Trulic.Verification.Mutation;

/// <summary>
/// The outcomes code needs taken that no decision's span holds (Copilot
/// r4441051816, review N17), read from each function's body:
/// <list type="bullet">
///   <item>the statements after an <c>if</c> with no <c>else</c> whose then
///   block always leaves the function (a <c>return</c> or a <c>reject</c> on
///   every path) run only on its false side: <c>if (n &gt; 0) { return n + 1; }
///   return n - 1;</c>;</item>
///   <item>a leaf of a guard's <c>&amp;&amp;</c>/<c>||</c> spine runs only when
///   the operand before it let evaluation go on: the right of <c>a &amp;&amp;
///   b</c> needs <c>a</c> true, the right of <c>a || b</c> needs <c>a</c>
///   false. An operand that is itself an <c>&amp;&amp;</c> needs each of its
///   leaves true, an <c>||</c> each false; any other mix needs one of
///   several, which names no single outcome, so nothing.</item>
/// </list>
/// Each is a span of the source and the outcomes of one decision, named by
/// its kind and location, that every execution reaching the span took.
/// </summary>
internal static class ControlPrerequisites
{
    /// <summary>One span and what it needs.</summary>
    internal sealed record Prerequisite(
        BranchSiteKind Kind, SourceLocation Site, SourceLocation From, SourceLocation To, IReadOnlyList<int> Outcomes);

    /// <summary>The prerequisites of every function with a body, by
    /// <c>Module.Function</c>. Whether a then block exits is read from the
    /// arms the emitter kept, which <paramref name="branchTables"/> records
    /// (<see cref="EmittedArms"/>): an arm it drops never runs.</summary>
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

    /// <summary>Walks the spine under <paramref name="node"/>, every leaf of
    /// which needs <paramref name="needed"/>.</summary>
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

    /// <summary>The leaf outcomes that make <paramref name="node"/> evaluate
    /// to <paramref name="value"/>, when one set does; else null.</summary>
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
