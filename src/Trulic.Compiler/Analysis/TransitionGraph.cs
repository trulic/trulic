using Trulic.Compiler.Ast;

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
        IReadOnlyList<TransitionArrow> unplaced,
        HashSet<string> kept)
    {
        States = states;
        _edges = edges;
        _kept = kept;
        InitState = initState;
        CreationTargets = creationTargets;
        Unplaced = unplaced;
    }

    public IReadOnlyList<string> States { get; }

    public string? InitState { get; }

    public IReadOnlyList<string> CreationTargets { get; }

    public IReadOnlyList<TransitionArrow> Unplaced { get; }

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
            TransitionDecoration.Decorates(block) && stateUnion.Transitions is { } own && !ReferenceEquals(own, block)
                ? own.Entries.Where(entry => entry.IsCreation)
                : [],
            entered, cases);

    public static TransitionGraph Of(TransitionsBlock block, IReadOnlyList<string> states) => Of(block, states, [], null, null);

    /// <summary>The graph of the union's own <c>transitions</c> block; null when <paramref name="union"/> is not a union
    /// with one.</summary>
    internal static TransitionGraph? OfOwnTransitions(SymbolEntry union, TransitionTargets.EnteredCases? cases) =>
        union.Declaration is UnionDecl { Transitions: { } transitions } declared
            ? Of(transitions, declared, entered: null, cases)
            : null;

    private static TransitionGraph Of(
        TransitionsBlock block, IReadOnlyList<string> states, IEnumerable<TransitionEntry> lentCreation,
        Func<AstNode, string?>? entered, TransitionTargets.EnteredCases? cases)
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

        var start = cases?.StartStateOf(block) ?? block.StartStateOf(entered);
        if (start is not null)
            Add(Entry, start);

        var creationTargets = new List<string>();
        var unplaced = new List<TransitionArrow>();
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
                {
                    unplaced.Add(arrow);
                    continue;
                }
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
            {
                unplaced.Add(arrow);
                continue;
            }
            foreach (var source in sources)
                Add(source, targetName);
        }

        return new TransitionGraph(states, edges, start, creationTargets, unplaced, kept);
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

    public static string ResolveVariantName(AstNode? target) => target switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr qid when qid.Parts.Count > 0 => qid.Parts[qid.Parts.Count - 1],
        CallExpr call => ResolveVariantName(call.Target),
        ConstructExpr construct => TargetName(construct) ?? "Unknown",
        _ => "Unknown",
    };
}
