using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis;

public sealed class TransitionGraph
{
    public const string Entry = "init";

    private readonly Dictionary<string, List<string>> _edges;

    private readonly HashSet<string> _kept;

    private TransitionGraph(
        IReadOnlyList<string> states,
        Dictionary<string, List<string>> edges,
        string? initState,
        IReadOnlyList<string> creationTargets,
        HashSet<string> kept,
        IReadOnlyList<BoundTransitionArrow>? unplacedBound = null)
    {
        States = states;
        _edges = edges;
        _kept = kept;
        InitState = initState;
        CreationTargets = creationTargets;
        UnplacedBound = unplacedBound ?? [];
    }

    public IReadOnlyList<string> States { get; }

    public string? InitState { get; }

    public IReadOnlyList<string> CreationTargets { get; }

    internal IReadOnlyList<BoundTransitionArrow> UnplacedBound { get; }

    public bool HasEntry => InitState is not null || CreationTargets.Count > 0;

    public IReadOnlyList<string> StartStates =>
        InitState is not null ? [InitState] : CreationTargets.Distinct(StringComparer.Ordinal).ToList();

    public IReadOnlyList<string> Successors(string node) =>
        _edges.TryGetValue(node, out var targets) ? targets : [];

    public bool HasEdge(string from, string to) => Successors(from).Contains(to, StringComparer.Ordinal);

    public IReadOnlyList<string> FinalStates
    {
        get
        {
            var entered = new HashSet<string>(_edges.Values.SelectMany(targets => targets), StringComparer.Ordinal);
            entered.UnionWith(_kept);
            var reachable = HasEntry ? ReachableFromEntry() : null;
            return States
                .Where(s => entered.Contains(s)
                    && (reachable is null || reachable.Contains(s))
                    && Successors(s).All(t => string.Equals(t, s, StringComparison.Ordinal)))
                .ToList();
        }
    }

    public IReadOnlyList<string>? Route(string from, string to)
    {
        var previous = new Dictionary<string, string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        foreach (var next in Successors(from))
        {
            if (previous.ContainsKey(next))
                continue;
            previous[next] = from;
            queue.Enqueue(next);
        }

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (string.Equals(current, to, StringComparison.Ordinal))
            {
                var route = new List<string> { current };
                var step = current;
                do
                {
                    step = previous[step];
                    route.Add(step);
                }
                while (!string.Equals(step, from, StringComparison.Ordinal));
                route.Reverse();
                return route;
            }
            foreach (var next in Successors(current))
            {
                if (previous.ContainsKey(next))
                    continue;
                previous[next] = current;
                queue.Enqueue(next);
            }
        }

        return null;
    }

    public HashSet<string> ReachableFromEntry()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        queue.Enqueue(Entry);
        while (queue.Count > 0)
            foreach (var next in Successors(queue.Dequeue()))
                if (seen.Add(next))
                    queue.Enqueue(next);
        return seen;
    }

    public static TransitionGraph Of(TransitionsBlock block, UnionDecl stateUnion) => Of(block, stateUnion, entered: null);

    internal static TransitionGraph Of(TransitionsBlock block, UnionDecl stateUnion, TransitionTargets.EnteredCases cases) =>
        Of(block, stateUnion, entered: null, cases);

    internal static TransitionGraph Of(
        TransitionsBlock block, UnionDecl stateUnion, Func<AstNode, string?>? entered,
        TransitionTargets.EnteredCases? cases = null) =>
        Of(block, TransitionFacts.StatesOf(stateUnion),
            block.Decorating && stateUnion.Transitions is { } own && !ReferenceEquals(own, block)
                ? own.Entries.Where(entry => entry.IsCreation)
                : [],
            entered, cases);

    internal static TransitionGraph Of(
        BoundTransitions block, UnionDecl stateUnion, TransitionTargets.EnteredCases? cases = null) =>
        Of(block.Written, TransitionFacts.StatesOf(stateUnion),
            block.Decorating && stateUnion.Transitions is { } own && !ReferenceEquals(own, block.Written)
                ? own.Entries
                : [],
            entered: null, cases, startOverride: block.StartState);

    public static TransitionGraph Of(
        Syntax.Views.TransitionsBlockSyntax block, Syntax.Views.UnionDeclarationSyntax stateUnion) =>
        Of(block, TransitionFacts.StatesOf(stateUnion));

    public static TransitionGraph Of(Syntax.Views.TransitionsBlockSyntax block, IReadOnlyList<string> states)
    {
        var edges = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Add(string from, string to)
        {
            if (!edges.TryGetValue(from, out var targets))
                edges[from] = targets = [];
            if (!targets.Contains(to, StringComparer.Ordinal))
                targets.Add(to);
        }

        var start = TransitionTargets.StartStateOf(block);
        if (start is not null)
            Add(Entry, start);

        var creationTargets = new List<string>();
        var kept = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in block.Entries)
        {
            foreach (var arrow in entry.Arrows)
            {
                var arrowSources = TransitionPatterns.SourceStates(arrow);
                if (arrow.TargetVariant is not { } target)
                {
                    if (!arrow.FromInit && arrowSources is [var only] && only != "_")
                        kept.Add(only);
                    continue;
                }
                if (TargetName(target) is not { } targetName)
                    continue;
                if (arrow.FromInit)
                {
                    Add(Entry, targetName);
                    creationTargets.Add(targetName);
                }
                foreach (var source in arrowSources)
                    Add(source, targetName);
            }
        }

        foreach (var group in block.Handles)
        foreach (var fact in group.Facts)
        {
            if (TransitionPatterns.StateName(fact.HeadPattern) is not { } variant)
                continue;
            foreach (var arrow in fact.Arrows)
            {
                var sources = TransitionChains.FactArmSources(group, variant, arrow, states);
                if (arrow.TargetVariant is not { } target)
                {
                    if (!arrow.FromAny && TransitionPatterns.SourceStates(arrow) is [_] && sources is [var only])
                        kept.Add(only);
                    continue;
                }
                if (TargetName(target) is not { } targetName)
                    continue;
                foreach (var source in sources)
                    Add(source, targetName);
            }
        }

        return new TransitionGraph(states, edges, start, creationTargets, kept);
    }

    /// <summary>The graph of the union's own <c>transitions</c> block; null when <paramref name="union"/> declares none.</summary>
    public static TransitionGraph? OfOwnTransitions(Syntax.Views.UnionDeclarationSyntax union) =>
        union.Transitions is { } transitions ? Of(transitions, union) : null;

    internal static TransitionGraph Of(
        BoundTransitions transitions, BoundUnionDecl union, TransitionTargets.EnteredCases? entered = null) =>
        Of(transitions, union, entered: (Func<BoundExpr, string?>?)null, cases: entered);

    internal static TransitionGraph Of(
        BoundTransitions transitions, BoundUnionDecl union, Func<BoundExpr, string?>? entered,
        TransitionTargets.EnteredCases? cases = null)
    {
        IEnumerable<BoundTransitionEntry> lent = [];
        if (transitions.Decorating && union.Transitions is { } own && !ReferenceEquals(own, transitions))
        {
            lent = transitions.Entries.Any(entry => entry.Arrows.Any(arrow => arrow.Inherited))
                ? own.Entries.Where(entry => entry.IsCreation)
                : own.Entries;
        }
        return Of(transitions, union.States, lent, entered, cases);
    }

    internal static TransitionGraph Of(
        BoundTransitions transitions, IReadOnlyList<string> states, TransitionTargets.EnteredCases? entered = null) =>
        Of(transitions, states, [], null, entered);

    /// <summary>The graph of the union's own <c>transitions</c> block; null when <paramref name="union"/> is not a union
    /// with one.</summary>
    internal static TransitionGraph? OfOwnTransitions(SymbolEntry union, TransitionTargets.EnteredCases? cases) =>
        union.Declaration is UnionDecl { Transitions: { } transitions } declared
            ? Of(transitions, declared, entered: null, cases)
            : null;

    /// <summary>The graph of the union's own <c>transitions</c> block; null when <paramref name="union"/> declares none.</summary>
    internal static TransitionGraph? OfOwnTransitions(BoundUnionDecl union, TransitionTargets.EnteredCases? cases = null) =>
        union.Transitions is { } transitions
            ? Of(transitions, union, entered: (Func<BoundExpr, string?>?)null, cases: cases)
            : null;

    private static TransitionGraph Of(
        BoundTransitions block, IReadOnlyList<string> states, IEnumerable<BoundTransitionEntry> lentEntries,
        Func<BoundExpr, string?>? entered, TransitionTargets.EnteredCases? cases)
    {
        string? Entered(BoundTransitionArrow arrow, BoundExpr target)
        {
            if (cases?.Of(arrow) is { } read)
                return read;
            var named = TargetName(target);
            if (named is not null && states.Contains(named, StringComparer.Ordinal))
                return named;
            return entered?.Invoke(target) ?? TransitionTargets.CaseOf(target) ?? named;
        }

        var edges = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Add(string from, string to)
        {
            if (!edges.TryGetValue(from, out var targets))
                edges[from] = targets = [];
            if (!targets.Contains(to, StringComparer.Ordinal))
                targets.Add(to);
        }

        var start = block.StartState ?? cases?.StartStateOf(block) ?? TransitionTargets.StartStateOf(block, entered);
        if (start is not null)
            Add(Entry, start);

        var creationTargets = new List<string>();
        var unplacedBound = new List<BoundTransitionArrow>();
        var kept = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in block.Entries.Concat(lentEntries))
        {
            foreach (var arrow in entry.Arrows)
            {
                if (arrow.Target is not { } target)
                {
                    if (!arrow.FromInit && arrow.Sources is [var only] && only != "_")
                        kept.Add(only);
                    continue;
                }
                if (Entered(arrow, target) is not { } targetName)
                {
                    unplacedBound.Add(arrow);
                    continue;
                }
                if (arrow.FromInit)
                {
                    Add(Entry, targetName);
                    creationTargets.Add(targetName);
                }
                foreach (var source in arrow.Sources)
                    Add(source, targetName);
            }
        }

        foreach (var group in block.Handles)
        foreach (var fact in group.Facts)
        foreach (var arrow in fact.Arrows)
        {
            var sources = TransitionChains.FactArmSources(group, fact.Name, arrow, states);
            if (arrow.Target is not { } target)
            {
                if (!arrow.FromAny && arrow.Sources is [_] && sources is [var only])
                    kept.Add(only);
                continue;
            }
            if (Entered(arrow, target) is not { } targetName)
            {
                unplacedBound.Add(arrow);
                continue;
            }
            foreach (var source in sources)
                Add(source, targetName);
        }

        return new TransitionGraph(states, edges, start, creationTargets, kept, unplacedBound);
    }

    private static TransitionGraph Of(
        TransitionsBlock block, IReadOnlyList<string> states, IEnumerable<TransitionEntry> lentCreation,
        Func<AstNode, string?>? entered, TransitionTargets.EnteredCases? cases, string? startOverride = null)
    {
        string? Entered(TransitionArrow arrow, AstNode target)
        {
            if (cases?.Of(arrow) is { } read)
                return read;
            var named = TargetName(target);
            if (named is not null && states.Contains(named, StringComparer.Ordinal))
                return named;
            return entered?.Invoke(target) ?? named;
        }

        var edges = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        void Add(string from, string to)
        {
            if (!edges.TryGetValue(from, out var targets))
                edges[from] = targets = [];
            if (!targets.Contains(to, StringComparer.Ordinal))
                targets.Add(to);
        }

        var start = startOverride ?? cases?.StartStateOf(block) ?? block.StartStateOf(entered);
        if (start is not null)
            Add(Entry, start);

        var creationTargets = new List<string>();
        var kept = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in block.Entries.Concat(lentCreation))
        {
            foreach (var arrow in entry.Arrows)
            {
                if (arrow.TargetVariant is not { } target)
                {
                    if (!arrow.FromInit && arrow.SourceVariants is [var only] && only != "_")
                        kept.Add(only);
                    continue;
                }
                if (Entered(arrow, target) is not { } targetName)
                    continue;
                if (arrow.FromInit)
                {
                    Add(Entry, targetName);
                    creationTargets.Add(targetName);
                }
                foreach (var source in arrow.SourceVariants)
                    Add(source, targetName);
            }
        }

        foreach (var group in block.Handles)
        foreach (var fact in group.Facts)
        foreach (var arrow in fact.Arrows)
        {
            var sources = TransitionChains.FactArmSources(group, fact.Name, arrow, states);
            if (arrow.TargetVariant is not { } target)
            {
                if (!arrow.FromAny && arrow.SourceVariants is [_] && sources is [var only])
                    kept.Add(only);
                continue;
            }
            if (Entered(arrow, target) is not { } targetName)
                continue;
            foreach (var source in sources)
                Add(source, targetName);
        }

        return new TransitionGraph(states, edges, start, creationTargets, kept);
    }

    public static string? TargetName(AstNode target) => target switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr qid => qid.Parts[^1],
        CallExpr { Target: IdentifierExpr id } => id.Name,
        CallExpr { Target: QualifiedIdentifierExpr qid } => qid.Parts[^1],
        ConstructExpr { Type: { TypeArgs.Count: 0, Name: var name } } => name[(name.LastIndexOf('.') + 1)..],
        _ => null,
    };

    public static string? TargetName(Syntax.Views.SyntaxView? target) => target switch
    {
        Syntax.Views.NameExpressionSyntax id => id.Name,
        Syntax.Views.QualifiedNameExpressionSyntax { Parts.Count: > 0 } qid => qid.Parts[qid.Parts.Count - 1],
        Syntax.Views.CallExpressionSyntax { Target: Syntax.Views.NameExpressionSyntax id } => id.Name,
        Syntax.Views.CallExpressionSyntax { Target: Syntax.Views.QualifiedNameExpressionSyntax { Parts.Count: > 0 } qid } =>
            qid.Parts[qid.Parts.Count - 1],
        Syntax.Views.ConstructExpressionSyntax { Type: { TypeArgs.Count: 0, Name: { } name } } =>
            name.Substring(name.LastIndexOf('.') + 1),
        _ => null,
    };

    internal static string? TargetName(BoundExpr target) => HirBinder.Unwrap(target) switch
    {
        BoundReference { WrittenName: { } name } => name,
        BoundFieldReference { WrittenWithSelf: true, SelfObject: null, Name: var field } => field,
        BoundPath { Parts.Length: > 0 } qid => qid.Parts[qid.Parts.Length - 1],
        BoundCall { DottedTarget: not null, Callee: var callee } when HirBinder.Unwrap(callee) is BoundMemberAccess member => member.Member,
        BoundCall { Callee: var callee } when HirBinder.Unwrap(callee) is BoundReference { WrittenName: { } name } => name,
        BoundCall { Callee: var callee } when HirBinder.Unwrap(callee) is BoundFieldReference { WrittenWithSelf: true, SelfObject: null, Name: var field } => field,
        BoundCall { Callee: var callee } when HirBinder.Unwrap(callee) is BoundPath { Parts.Length: > 0 } qid => qid.Parts[qid.Parts.Length - 1],
        BoundRecord { Written: { Arity: 0, Head: var name } } => name.Substring(name.LastIndexOf('.') + 1),
        _ => null,
    };

    public static string ResolveVariantName(AstNode? target) => target switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr qid when qid.Parts.Count > 0 => qid.Parts[qid.Parts.Count - 1],
        CallExpr call => ResolveVariantName(call.Target),
        ConstructExpr construct => TargetName(construct) ?? "Unknown",
        _ => "Unknown",
    };

    public static string ResolveVariantName(Syntax.Views.SyntaxView? target) => target switch
    {
        Syntax.Views.NameExpressionSyntax { Name: { } name } => name,
        Syntax.Views.QualifiedNameExpressionSyntax { Parts.Count: > 0 } qid => qid.Parts[qid.Parts.Count - 1],
        Syntax.Views.CallExpressionSyntax call => ResolveVariantName(call.Target),
        Syntax.Views.ConstructExpressionSyntax construct => TargetName(construct) ?? "Unknown",
        _ => "Unknown",
    };

    internal static string ResolveVariantName(BoundExpr? target) =>
        target is null ? "Unknown" : HirBinder.Unwrap(target) switch
        {
            BoundReference { WrittenName: { } name } => name,
            BoundFieldReference { WrittenWithSelf: true, SelfObject: null, Name: var field } => field,
            BoundPath { Parts.Length: > 0 } qid => qid.Parts[qid.Parts.Length - 1],
            BoundCall { DottedTarget: not null, Callee: var callee } when HirBinder.Unwrap(callee) is BoundMemberAccess member => member.Member,
            BoundCall call => ResolveVariantName(call.Callee),
            BoundRecord record => TargetName(record) ?? "Unknown",
            _ => "Unknown",
        };
}
