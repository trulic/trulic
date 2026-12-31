using System.Text;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.CodeGen;

public static class MermaidEmitter
{
    internal const string StartNode = "__start";

    public static string Emit(DocTransitionGraph graph) => Emit(graph, null);

    internal static IReadOnlyList<string> Interactive(DocTransitionGraph graph)
    {
        var diagrams = new List<string>();
        var last = Emit(graph, diagrams);
        if (last.Length > 0) diagrams.Add(last);
        return diagrams;
    }

    private static string Emit(DocTransitionGraph graph, List<string>? diagrams)
    {
        var interactive = diagrams is not null;
        if (graph is null) throw new ArgumentNullException(nameof(graph));
        if (graph.WholeRecord || (graph.Transitions.Count == 0 && graph.Never.Count == 0 && graph.Handles.Count == 0))
            return string.Empty;

        var sb = new StringBuilder();
        const string header = "flowchart LR\n";
        sb.Append(header);

        // A bare id declares a node, so a state no edge names still appears.
        foreach (var state in graph.States)
            sb.Append($"    {state}").Append(StateLabel(graph.Reach, state) is { } label ? $"[{DiagramLabel(state + label)}]\n" : "\n");
        foreach (var state in graph.States.Where(state => graph.Reach?.Of(state) == DocReachAnswer.CannotOccur))
            sb.Append($"    style {state} stroke-dasharray:5 5\n");

        var edgeIndex = 0;
        var neverEdges = new List<int>();

        const string startNode = $"    {StartNode}((\" \"))\n";
        var hasStart = graph.InitState is not null || graph.Transitions.Any(edge => edge.From == DocTransitionGraph.Entry);
        if (hasStart) sb.Append(startNode);
        if (graph.InitState is { } start)
        {
            sb.Append($"    {StartNode} --> {start}\n");
            edgeIndex++;
        }

        var drawn = new HashSet<string>(StringComparer.Ordinal);
        // Mermaid keeps only the last self-loop at a node. Give parallel loops distinct paths.
        var parallel = interactive ? new HashSet<string>(graph.Transitions.Where(t => t.From == t.To)
            .GroupBy(t => t.From).Where(g => g.Count() > 1).Select(g => g.Key)) : null;
        for (var i = 0; i < graph.Transitions.Count; i++)
        {
            var transition = graph.Transitions[i];
            if (!interactive && transition.Unchanged && transition.Emits.Count == 0) continue;
            var source = transition.From == DocTransitionGraph.Entry ? StartNode : transition.From;
            // A source pattern (#744 with #1241, D16) names what the guard reads.
            var name = transition.Pattern is { } pattern ? $"{transition.Name} from {pattern}" : transition.Name;
            name += string.Concat(transition.Emits.Select(e => $", emits {e.Name}"));
            var key = interactive ? $"route{i}@" : "";
            if (interactive) name = RouteText.Symbols(transition) + " " + name;
            var loop = source == transition.To && parallel?.Contains(source) == true;
            var bend = loop ? $"    {source} bend{i}@--- __bend{i}@{{ shape: sm-circ }}\n" : "";
            if (loop) source = $"__bend{i}";
            var edge = $"    {source} {key}-->|{EdgeLabel(name, transition.When)}| {transition.To}";
            if (!interactive && !drawn.Add(edge)) continue;
            var count = loop ? 2 : 1;
            Reserve(source, count, bend.Length + edge.Length + 1);
            sb.Append(bend).Append(edge).Append('\n');
            edgeIndex += count;
        }

        foreach (var claim in graph.Never)
        {
            foreach (var from in claim.From)
            {
                var source = from == DocTransitionGraph.Entry ? StartNode : from;
                var kind = claim.Ever ? "never, by any route" : "never";
                var text = claim.Reason is null ? kind : $"{kind}: {claim.Reason}";
                var edge = $"    {source} -.->|{Label(text)}| {claim.To}\n";
                Reserve(source, 1, edge.Length);
                sb.Append(edge);
                neverEdges.Add(edgeIndex++);
            }
        }

        return Finish();

        string Finish()
        {
            if (neverEdges.Count > 0)
                sb.Append($"    linkStyle {string.Join(",", neverEdges)} stroke:red,stroke-dasharray:5 5\n");
            return sb.ToString();
        }

        void Reserve(string source, int count, int length)
        {
            if (diagrams is null) return;
            // Keep both halves of a loop together and leave room for linkStyle.
            if (edgeIndex + count > 500 || sb.Length + length + 4 * neverEdges.Count > 49_900)
            {
                diagrams.Add(Finish());
                sb.Clear().Append(header);
                edgeIndex = 0;
                neverEdges.Clear();
                hasStart = false;
            }
            if (!hasStart && source == StartNode)
            {
                sb.Append(startNode);
                hasStart = true;
            }
        }

        static string EdgeLabel(string name, string? when) =>
            DiagramLabel(when is null ? name : $"{name} when {when}");
    }

    private static string? StateLabel(DocReach? reach, string state) => reach?.Of(state) switch
    {
        _ when reach?.Search is null or DocReachSearch.NotRun => null,
        DocReachAnswer.CannotOccur => " · cannot occur",
        DocReachAnswer.NotReached => " · not reached",
        _ => null,
    };

    private static string Label(string text) =>
        "\"" + SanitizeLabel(text).Replace("\"", "#quot;").Replace("|", "#124;") + "\"";

    private static string DiagramLabel(string text) => Label(text).Replace("<", "#lt;").Replace(">", "#gt;");

    internal static string? DeliverySequence(string owner, string command, IReadOnlyList<DocDelivery> steps)
    {
        if (steps.Count is 0 or > 499) return null;
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var sb = new StringBuilder("sequenceDiagram\n    participant H as Host\n");
        foreach (var entity in new[] { owner }.Concat(steps.SelectMany(s => new[] { s.Sender, s.Recipient })).Distinct())
        {
            var id = $"m{names.Count}";
            names.Add(entity, id);
            sb.Append("    participant ").Append(id).Append(" as ").Append(entity).Append('\n');
        }
        sb.Append("    H->>").Append(names[owner]).Append(": ").Append(DiagramLabel(command)).Append('\n');
        foreach (var step in steps)
            sb.Append("    ").Append(names[step.Sender]).Append("-->>").Append(names[step.Recipient])
                .Append(": ").Append(step.Event).Append('\n');
        return sb.Length <= 50_000 ? sb.ToString() : null;
    }

    internal static List<string> EventFlow(IReadOnlyList<DocEventCase> events)
    {
        // The bundled Mermaid parser limits each graph to 500 edges and 50,000 characters.
        const string header = "flowchart LR\n";
        const int maxLength = 50_000;
        static string EventLabel(string name, string id)
        {
            var label = DiagramLabel(name);
            // Two labels, their ids and the edge must fit even in an empty graph.
            if (label.Length <= (maxLength - 128) / 2) return label;
            var start = char.IsHighSurrogate(name[31]) ? 31 : 32;
            var end = name.Length - 16;
            if (char.IsLowSurrogate(name[end])) end++;
            return DiagramLabel($"{name.Substring(0, start)}…{name.Substring(end)} ({id})");
        }

        var graphs = new List<string>();
        var graph = new StringBuilder(header);
        var ids = new Dictionary<DocEventSite, string>();
        var drawn = new HashSet<string>(StringComparer.Ordinal);
        var edges = 0;
        for (var i = 0; i < events.Count; i++)
        {
            var row = events[i];
            var id = $"e{i}";
            var label = $"    {id}([{EventLabel(row.QualifiedName, id)}])\n";
            if (row.Emitters.Count + row.PossibleEmitters.Count + row.Handlers.Count == 0)
                Add(null, null);
            if (row.HostSupplied) Add(null, "-->");
            foreach (var emitter in row.Emitters) Add(emitter, "-->");
            foreach (var emitter in row.PossibleEmitters) Add(emitter, "-.->");
            foreach (var handler in row.Handlers) Add(handler, "-->", incoming: false);

            void Add(DocEventSite? site, string? arrow, bool incoming = true)
            {
                var node = "host";
                if (site is not null && !ids.TryGetValue(site, out node))
                    ids[site] = node = $"n{ids.Count}";
                var declaration = site is null ? "    host[\"Host\"]\n" : $"    {node}[{EventLabel(site.Label, node)}]\n";
                var edge = arrow is null ? "" : incoming ? $"    {node} {arrow} {id}\n" : $"    {id} {arrow} {node}\n";
                if (edges == 500 || graph.Length + label.Length + declaration.Length + edge.Length > maxLength)
                {
                    graphs.Add(graph.ToString());
                    graph.Clear().Append(header);
                    drawn.Clear();
                    edges = 0;
                }
                if (drawn.Add(id)) graph.Append(label);
                if (arrow is null) return;
                if (drawn.Add(node)) graph.Append(declaration);
                graph.Append(edge);
                edges++;
            }
        }
        if (drawn.Count > 0) graphs.Add(graph.ToString());
        return graphs;
    }

    internal static string SanitizeLabel(string label)
    {
        var result = new StringBuilder(label.Length);
        foreach (var c in label)
        {
            switch (c)
            {
                case '\r':
                    break; // drop carriage returns outright
                case '`':
                    result.Append('\''); // backtick -> prime: cannot close the fence
                    break;
                default:
                    result.Append(char.IsControl(c) ? ' ' : c);
                    break;
            }
        }
        return result.ToString();
    }
}
