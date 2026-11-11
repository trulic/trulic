using System.Text;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Draws a <see cref="DocTransitionGraph"/> as a Mermaid.js <c>flowchart</c>
/// (#744, #790): one node per state, a start node when the block has an
/// entry, one labelled edge per arrow, and a dashed red edge per <c>never</c>
/// claim. A flowchart, not a <c>stateDiagram-v2</c>: only a flowchart can
/// style an edge (<c>linkStyle</c>), and a bare node id declares a state that
/// no edge names. It reads the model only (#1381); the model's builder
/// reports a state that is not a case of the governed union.
/// </summary>
public static class MermaidEmitter
{
    /// <summary>The id of the start node; a state id starts with an upper-case letter.</summary>
    internal const string StartNode = "__start";

    /// <summary>
    /// The diagram of <paramref name="graph"/>, or the empty string for a
    /// whole record, which is one state, and for a block with nothing to
    /// draw. A diagram uses LF line endings, its final newline included, on
    /// every host.
    /// </summary>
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

        // Edges are numbered in the order they are written; `linkStyle`
        // addresses the never edges by that number.
        var edgeIndex = 0;
        var neverEdges = new List<int>();

        // The start: `init State`, or the case a field machine's seed
        // enters, and the edges a creation transition draws from it.
        if (graph.InitState is not null || graph.Transitions.Any(edge => edge.From == TransitionGraph.Entry))
            sb.Append($"    {StartNode}((\" \"))\n");
        if (graph.InitState is { } start)
        {
            sb.Append($"    {StartNode} --> {start}\n");
            edgeIndex++;
        }

        // Overloads of one name over the same arrow draw it once: one edge
        // per source, target and label (#744). An arrow that keeps the state
        // (`=> unchanged`) draws no edge.
        var drawn = new HashSet<string>(StringComparer.Ordinal);
        foreach (var transition in graph.Transitions.Where(edge => !edge.Unchanged))
        {
            var source = transition.From == TransitionGraph.Entry ? StartNode : transition.From;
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
                var source = from == TransitionGraph.Entry ? StartNode : from;
                var kind = claim.Ever ? "never, by any route" : "never";
                var text = claim.Reason is null ? kind : $"{kind}: {claim.Reason}";
                sb.Append($"    {source} -.->|{Label(text)}| {claim.To}\n");
                neverEdges.Add(edgeIndex++);
            }
        }

        if (neverEdges.Count > 0)
            sb.Append($"    linkStyle {string.Join(",", neverEdges)} stroke:red,stroke-dasharray:5 5\n");

        return sb.ToString();

        // An edge label is a quoted string, and `"` becomes `#quot;` so it
        // cannot end the string. `|` becomes `#124;`: the edge's `|…|`
        // delimiters close on it even inside the quotes, so a guard's
        // `a || b` or a `because` text with a pipe would end the label early.
        static string Label(string text) =>
            "\"" + SanitizeLabel(text).Replace("\"", "#quot;").Replace("|", "#124;") + "\"";

        // A guarded edge (#744) carries its condition. `<` and `>` become
        // entity codes so Mermaid does not read them as markup.
        static string EdgeLabel(string name, string? when) =>
            when is null
                ? Label(name)
                : Label($"{name} when {when}").Replace("<", "#lt;").Replace(">", "#gt;");
    }

    /// <summary>
    /// A <c>because</c> string as one line with no backtick (#503). The text
    /// is user or AI authored and reaches a Mermaid edge inside a
    /// <c>```mermaid</c> fence, and the Markdown never list beside it. A
    /// newline breaks the diagram, and a raw newline, a closing fence and a
    /// heading inject Markdown into the committed <c>docs/generated/**</c>
    /// artifact. Every control character (newline, CR, tab) collapses to a
    /// single space and a backtick becomes a prime, so neither the diagram
    /// nor the enclosing fence can be escaped.
    /// </summary>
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
