using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// The arrow graph of one <c>transitions</c> block, and the questions the
/// analyzer, the emitter and the docs ask of it: which states the entry
/// reaches, which states are final, and which route joins two states (#744).
/// Guards are ignored: an arrow is an edge whatever its <c>check</c> clauses
/// say. An arrow that keeps the state (<c>=&gt; unchanged</c>) adds no edge.
/// </summary>
public sealed class TransitionGraph
{
    /// <summary>The node name of the entry. A state is a variant name, which
    /// starts with an upper-case letter, so the name cannot collide.</summary>
    public const string Entry = "init";

    private readonly Dictionary<string, List<string>> _edges;

    /// <summary>The states a single-source <c>=&gt; unchanged</c> arrow keeps.</summary>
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

    /// <summary>The union's states, in declaration order.</summary>
    public IReadOnlyList<string> States { get; }

    /// <summary>The state the block starts in (<see cref="TransitionsBlock.StartState"/>), or null.</summary>
    public string? InitState { get; }

    /// <summary>The targets of the creation arrows (<c>init =&gt; …</c>), in order.</summary>
    public IReadOnlyList<string> CreationTargets { get; }

    /// <summary>Arrows whose target names no variant, so they add no edge.</summary>
    public IReadOnlyList<TransitionArrow> Unplaced { get; }

    /// <summary>Whether the block has an entry: a declared <c>init</c> or a creation arrow.</summary>
    public bool HasEntry => InitState is not null || CreationTargets.Count > 0;

    /// <summary>The states the entry enters: the declared <c>init</c> or the creation targets.</summary>
    public IReadOnlyList<string> StartStates =>
        InitState is not null ? [InitState] : CreationTargets.Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The states an edge leaves <paramref name="node"/> for.</summary>
    public IReadOnlyList<string> Successors(string node) =>
        _edges.TryGetValue(node, out var targets) ? targets : [];

    /// <summary>Whether an arrow goes from <paramref name="from"/> to <paramref name="to"/>.</summary>
    public bool HasEdge(string from, string to) => Successors(from).Contains(to, StringComparer.Ordinal);

    /// <summary>
    /// The final states: a state the entry or an arrow enters, its own
    /// self-arrow included, and no arrow leaves for another state (#936). A
    /// single-source <c>=&gt; unchanged</c> arrow enters its state as a
    /// self-arrow does. A state nothing enters is not final; it is
    /// unreachable or a start. With an entry, a state no route from it
    /// reaches is not final either.
    /// </summary>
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

    /// <summary>
    /// The shortest route of arrows from <paramref name="from"/> (a state or
    /// <see cref="Entry"/>) to <paramref name="to"/>, both ends included, or
    /// null when no route exists. A route has at least one arrow.
    /// </summary>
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

    /// <summary>The states a route from the entry reaches.</summary>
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

    /// <summary>Builds the graph of <paramref name="block"/> over the states of
    /// <paramref name="stateUnion"/>. A decorating block's graph is its
    /// union's (#744, Q5), so the union's creation transitions, which the
    /// shape does not take over, still make its entry.</summary>
    public static TransitionGraph Of(TransitionsBlock block, UnionDecl stateUnion) => Of(block, stateUnion, null);

    /// <remarks>A union's states are its cases, type cases first
    /// (<see cref="TransitionFacts.StatesOf"/>). A target that enters a type
    /// case is a value of its type, which <paramref name="entered"/> reads
    /// off the typed table (<see cref="TransitionTargets.EnteredBy"/>);
    /// without it such an arrow is unplaced.</remarks>
    internal static TransitionGraph Of(TransitionsBlock block, UnionDecl stateUnion, Func<AstNode, string?>? entered) =>
        Of(block, TransitionFacts.StatesOf(stateUnion),
            TransitionDecoration.Decorates(block) && stateUnion.Transitions is { } own && !ReferenceEquals(own, block)
                ? own.Entries.Where(entry => entry.IsCreation)
                : [],
            entered);

    /// <summary>Builds the graph of <paramref name="block"/> over <paramref name="states"/>.</summary>
    public static TransitionGraph Of(TransitionsBlock block, IReadOnlyList<string> states) => Of(block, states, [], null);

    private static TransitionGraph Of(
        TransitionsBlock block, IReadOnlyList<string> states, IEnumerable<TransitionEntry> lentCreation,
        Func<AstNode, string?>? entered)
    {
        // A target names its state (`Paid`, `Cancelled(reason)`), or is a
        // value of a type case's type, whose case the typed table reads.
        string? Entered(TransitionArrow arrow, AstNode target)
        {
            if (arrow.EnteredCase is { } annotated)
                return annotated;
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

        // The start: `init State`, or the case a field machine's seed enters,
        // read off the typed table where its spelling does not name it
        // (Codex 4404134725).
        var start = block.StartStateOf(entered);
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

        // A fact's arrow is an edge as a command's is (#744); `_` leaves
        // every state. An arm an earlier unguarded arrow takes first is no
        // arm of `Apply` (TRULIC2049), so it is no edge.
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

    /// <summary>
    /// The variant an arrow's target enters, or null when the target is not a
    /// variant reference. A bare name (<c>Confirmed</c>), a qualified name
    /// (<c>Status.Confirmed</c>) and a payload-carrying variant call
    /// (<c>Cancelled(reason)</c>) all name a variant (#494), and so does a
    /// record literal of a case (<c>Checking { Rid: rid, Nights: n }</c>,
    /// bare or qualified): the form ADR-0013 asks for two fields, which
    /// <c>compile fix</c> writes for a positional one where D45's subset holds
    /// (<see cref="VariantConstructionAnalyzer.CollectSites"/>; #744, local
    /// review N5).
    /// </summary>
    public static string? TargetName(AstNode target) => target switch
    {
        IdentifierExpr id => id.Name,
        QualifiedIdentifierExpr qid => qid.Parts[^1],
        CallExpr { Target: IdentifierExpr id } => id.Name,
        CallExpr { Target: QualifiedIdentifierExpr qid } => qid.Parts[^1],
        ConstructExpr { Type: { TypeArgs.Count: 0, Name: var name } } => name[(name.LastIndexOf('.') + 1)..],
        _ => null,
    };
}
