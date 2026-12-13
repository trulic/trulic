using Trulic.Compiler.Ast;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>
/// The branch sites the evaluator records, numbered once over the whole program before it runs: each <c>if</c>,
/// conditional, decision, guard, compound condition and check condition of a function's body or of a check owner, and
/// each guard, check, arrow and <c>otherwise</c> of a transition or a fact, in a table keyed by the target the emitted
/// C# keys it by (ADR-0049). The ids are the evaluator's own, not the
/// emitted code's: a row's branch path reads against the tables of the run that recorded it.
/// </summary>
internal sealed class CoreBranchSites
{
    private readonly Dictionary<CoreNode, int> _sites = new(CoreInterpreter.ReferenceComparer<CoreNode>.Instance);
    private readonly Dictionary<CoreNode, int> _leaves = new(CoreInterpreter.ReferenceComparer<CoreNode>.Instance);
    private readonly Dictionary<string, IReadOnlyList<EmittedBranchSite>> _tables = new(System.StringComparer.Ordinal);
    private int _next;

    private CoreBranchSites()
    {
    }

    /// <summary>No site: a run records no branch, as a judgement before any row runs does not.</summary>
    public static CoreBranchSites None() => new();

    /// <summary>The branch tables, by target.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> Tables => _tables;

    /// <summary>The site id of <paramref name="node"/>, or -1 where no table records it.</summary>
    public int Of(CoreNode node) => _sites.TryGetValue(node, out var id) ? id : -1;

    /// <summary>The index of the guard leaf <paramref name="leaf"/> among its guard's leaves.</summary>
    public int LeafOf(CoreNode leaf) => _leaves.TryGetValue(leaf, out var index) ? index : 0;

    public static CoreBranchSites Of(CoreProgram program)
    {
        var sites = new CoreBranchSites();
        foreach (var module in program.Modules)
        {
            foreach (var declaration in module.Core.Declarations)
            {
                switch (declaration)
                {
                    case CoreTypeAlias { Checks.Length: > 0 } alias:
                        sites.Owner(CheckOwners.CheckTarget(module.Name, alias.Name), alias.Checks);
                        break;
                    case CoreRecordDecl record:
                        if (record.Checks.Length > 0)
                            sites.Owner(CheckOwners.CheckTarget(module.Name, record.Name), record.Checks);
                        if (record.Transitions is { } recordMachine)
                            sites.Machine(module, recordMachine);
                        break;
                    case CoreUnion { Transitions: { } unionMachine }:
                        sites.Machine(module, unionMachine);
                        break;
                    case CoreFunction function:
                        sites.Function($"{module.Name}.{function.Name}", function);
                        break;
                }
            }
        }
        return sites;
    }

    private void Owner(string target, IEnumerable<CoreCheck> checks)
    {
        var table = new List<EmittedBranchSite>();
        foreach (var check in checks)
            GuardSite(check.Condition, BranchSiteKind.Check, table);
        _tables[target] = table;
    }

    private void Function(string target, CoreFunction function)
    {
        var table = new List<EmittedBranchSite>();
        if (function.Body is { } body && function.Kind != FunctionKind.Extern)
        {
            foreach (var check in function.Checks)
            {
                GuardSite(check.Condition, BranchSiteKind.Check, table);
                Walk(check.Rejects, table);
            }
            Walk(body.Block, table);
        }
        _tables[target] = table;
    }

    /// <summary>The sites of a <c>transitions</c> block, as <c>TransitionEmitter</c> records them: one table for each
    /// transition and each <c>handles</c> group. A guard and a check are guard sites; an arrow and an <c>otherwise</c>
    /// have one outcome each, at the arrow (or at the arrow its decorating transition projects) and at the
    /// <c>otherwise</c>.</summary>
    private void Machine(CoreProgramModule module, CoreStateMachine machine)
    {
        if (TransitionsOf(module.Syntax, machine.Owner) is not { } block
            || machine.Operations.Length != block.Entries.Count
            || machine.Facts.Length != block.Handles.Count)
            return;
        var host = $"{module.Name}.{machine.Owner}";
        for (var i = 0; i < block.Entries.Count; i++)
        {
            var entry = block.Entries[i];
            var operation = machine.Operations[i];
            var table = new List<EmittedBranchSite>();
            var projected = entry.Arrows.Any(arrow => arrow.Inherited)
                ? TransitionOwners.ProjectedArrow(block, entry, entry.Arrows[0])
                : null;
            Arms(operation, entry.Arrows, projected, table);
            if (operation.OtherwiseRejects is { } rejects && entry.OtherwiseRejects is { } otherwise)
            {
                var at = entry.OtherwiseLocation ?? otherwise.Location;
                Outcome(operation, BranchSiteKind.Otherwise, at, otherwise.End, table);
                Walk(rejects, table);
            }
            _tables[TransitionOwners.CommandTarget(host, block, entry)] = table;
        }
        for (var i = 0; i < block.Handles.Count; i++)
        {
            var group = block.Handles[i];
            var dispatch = machine.Facts[i];
            var table = new List<EmittedBranchSite>();
            for (var k = 0; k < dispatch.Handlers.Length && k < group.Facts.Count; k++)
                Arms(dispatch.Handlers[k].Operation, group.Facts[k].Arrows, projected: null, table);
            _tables[TransitionOwners.FactTarget(host, group)] = table;
        }
    }

    private void Arms(CoreOperation operation, IReadOnlyList<TransitionArrow> arrows, TransitionArrow? projected, List<EmittedBranchSite> table)
    {
        foreach (var arm in operation.Arms)
        {
            if (arm.ArrowIndex < 0 || arm.ArrowIndex >= arrows.Count)
                continue;
            var arrow = arrows[arm.ArrowIndex];
            if (arm.Guard is { } guard)
                GuardSite(guard, BranchSiteKind.Guard, table);
            var source = arrow.Inherited && projected is not null ? projected : arrow;
            Outcome(arm, BranchSiteKind.Arrow, source.Location, source.End, table);
            foreach (var check in arm.Checks)
            {
                GuardSite(check.Condition, BranchSiteKind.Check, table);
                Walk(check.Rejects, table);
            }
            Walk(arm.NextState, table);
        }
    }

    private void Outcome(CoreNode node, BranchSiteKind kind, SourceLocation at, SourceLocation? end, List<EmittedBranchSite> table)
    {
        var id = _next++;
        _sites[node] = id;
        table.Add(new EmittedBranchSite(id, kind, at, [new BranchOutcome(0, at, end)]));
    }

    /// <summary>The <c>transitions</c> block of the declaration <paramref name="owner"/> of <paramref name="module"/>.</summary>
    internal static TransitionsBlock? TransitionsOf(ModuleDecl module, string owner)
    {
        foreach (var declaration in module.Declarations)
        {
            var (name, block) = declaration switch
            {
                ShapeDecl shape => (shape.Name, shape.Transitions),
                EntityDecl entity => (entity.Name, entity.Transitions),
                UnionDecl union => (union.Name, union.Transitions),
                _ => ((string?)null, (TransitionsBlock?)null),
            };
            if (block is not null && string.Equals(name, owner, System.StringComparison.Ordinal))
                return block;
        }
        return null;
    }

    private void GuardSite(CoreExpr guard, BranchSiteKind kind, List<EmittedBranchSite> table)
    {
        var id = _next++;
        var leaves = GuardLeaves.Of(guard);
        for (var i = 0; i < leaves.Count; i++)
            _leaves[leaves[i]] = i;
        _sites[guard] = id;
        table.Add(new EmittedBranchSite(id, kind, guard.Origin.Location,
        [
            .. leaves.SelectMany((leaf, i) => new[]
            {
                new BranchOutcome(2 * i, leaf.Origin.Location, leaf.Origin.End),
                new BranchOutcome((2 * i) + 1, leaf.Origin.Location, leaf.Origin.End),
            }),
        ]));
        foreach (var leaf in leaves)
            Walk(leaf, table);
    }

    private void Condition(CoreExpr condition, List<EmittedBranchSite> table)
    {
        if (condition is CoreBinary { Operator: CoreBinaryOperator.And or CoreBinaryOperator.Or })
            GuardSite(condition, BranchSiteKind.Condition, table);
        else
            Walk(condition, table);
    }

    private void Walk(CoreNode node, List<EmittedBranchSite> table)
    {
        switch (node)
        {
            case CoreIf @if:
            {
                var id = _next++;
                _sites[@if] = id;
                table.Add(new EmittedBranchSite(id, BranchSiteKind.If, @if.Origin.Location,
                [
                    new BranchOutcome(1, @if.Then.Origin.Location, @if.Then.Origin.End),
                    new BranchOutcome(0, @if.Else?.Origin.Location ?? @if.Origin.Location, @if.Else?.Origin.End),
                ]));
                Condition(@if.Condition, table);
                Walk(@if.Then, table);
                if (@if.Else is { } otherwise)
                    Walk(otherwise, table);
                return;
            }
            case CoreConditional conditional:
            {
                var id = _next++;
                _sites[conditional] = id;
                table.Add(new EmittedBranchSite(id, BranchSiteKind.If, conditional.Origin.Location,
                [
                    new BranchOutcome(1, conditional.Then.Origin.Location, conditional.Then.Origin.End),
                    new BranchOutcome(0, conditional.Else.Origin.Location, conditional.Else.Origin.End),
                ]));
                Condition(conditional.Condition, table);
                Walk(conditional.Then, table);
                Walk(conditional.Else, table);
                return;
            }
            case CoreDecision decision:
            {
                var id = _next++;
                _sites[decision] = id;
                var live = decision.Branches.Where(branch => !branch.Shadowed).ToList();
                table.Add(new EmittedBranchSite(id,
                    decision.Kind == CoreDecisionKind.Match ? BranchSiteKind.Match : BranchSiteKind.Table, decision.Origin.Location,
                    [.. live.Select(branch => new BranchOutcome(branch.SourceIndex, branch.Body.Origin.Location, branch.Body.Origin.End))]));
                foreach (var scrutinee in decision.Scrutinees)
                    Walk(scrutinee.Value, table);
                foreach (var branch in live)
                {
                    Walk(branch.Test, table);
                    foreach (var binding in branch.Bindings)
                        Walk(binding.Value, table);
                    if (branch.Guard is { } guard)
                        GuardSite(guard, BranchSiteKind.Guard, table);
                    Walk(branch.Body, table);
                }
                return;
            }
        }
        foreach (var child in CoreWalk.Children(node))
            Walk(child, table);
    }
}
