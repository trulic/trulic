using System.Text;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.CodeGen;

public static class MermaidEmitter
{
    internal const string StartNode = "__start";

    public static string Emit(DocTransitionGraph graph)
    {
        if (graph is null) throw new ArgumentNullException(nameof(graph));
        if (graph.WholeRecord || (graph.Transitions.Count == 0 && graph.Never.Count == 0 && graph.Handles.Count == 0))
            return string.Empty;

        var sb = new StringBuilder();
        sb.Append("flowchart LR\n");

        // A bare id declares a node, so a state no edge names still appears.
        foreach (var state in graph.States)
            sb.Append($"    {state}\n");

        var edgeIndex = 0;
        var neverEdges = new List<int>();

        if (graph.InitState is not null || graph.Transitions.Any(edge => edge.From == DocTransitionGraph.Entry))
            sb.Append($"    {StartNode}((\" \"))\n");
        if (graph.InitState is { } start)
        {
            sb.Append($"    {StartNode} --> {start}\n");
            edgeIndex++;
        }

        var drawn = new HashSet<string>(StringComparer.Ordinal);
        foreach (var transition in graph.Transitions.Where(edge => !edge.Unchanged))
        {
            var source = transition.From == DocTransitionGraph.Entry ? StartNode : transition.From;
            // A source pattern (#744 with #1241, D16) names what the guard reads.
            var name = transition.Pattern is { } pattern ? $"{transition.Name} from {pattern}" : transition.Name;
            var edge = $"    {source} -->|{EdgeLabel(name, transition.When)}| {transition.To}";
            if (!drawn.Add(edge))
                continue;
            sb.Append(edge).Append('\n');
            edgeIndex++;
        }

        foreach (var claim in graph.Never)
        {
            foreach (var from in claim.From)
            {
                var source = from == DocTransitionGraph.Entry ? StartNode : from;
                var kind = claim.Ever ? "never, by any route" : "never";
                var text = claim.Reason is null ? kind : $"{kind}: {claim.Reason}";
                sb.Append($"    {source} -.->|{Label(text)}| {claim.To}\n");
                neverEdges.Add(edgeIndex++);
            }
        }

        if (neverEdges.Count > 0)
            sb.Append($"    linkStyle {string.Join(",", neverEdges)} stroke:red,stroke-dasharray:5 5\n");

        return sb.ToString();

        static string Label(string text) =>
            "\"" + SanitizeLabel(text).Replace("\"", "#quot;").Replace("|", "#124;") + "\"";

        static string EdgeLabel(string name, string? when) =>
            when is null
                ? Label(name)
                : Label($"{name} when {when}").Replace("<", "#lt;").Replace(">", "#gt;");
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
