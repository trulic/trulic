using System.Text;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Result of a Mermaid diagram emission: the rendered diagram text and any
/// diagnostics produced during validation (e.g. unknown transition states).
/// </summary>
public record MermaidResult(string Diagram, IReadOnlyList<Diagnostic> Diagnostics);

/// <summary>
/// Emits a Mermaid.js <c>flowchart</c> of a transitions block (#744, #790): one
/// node per state, a start node when the block has an entry, one labelled edge
/// per arrow, and a dashed red edge per <c>never</c> claim. A flowchart, not a
/// <c>stateDiagram-v2</c>: only a flowchart can style an edge
/// (<c>linkStyle</c>), and a bare node id declares a state that no edge names.
/// </summary>
public static class MermaidEmitter
{
    /// <summary>The id of the start node; a state id starts with an upper-case letter.</summary>
    internal const string StartNode = "__start";

    /// <summary>
    /// Emit the diagram of a shape's transitions.
    /// Returns an empty diagram if the shape has no transitions.
    /// </summary>
    public static MermaidResult Emit(ShapeDecl shape, UnionDecl statusUnion) =>
        Emit(shape.Transitions, statusUnion);

    /// <summary>
    /// Emit the diagram of an entity's transitions.
    /// Returns an empty diagram if the entity has no transitions.
    /// </summary>
    public static MermaidResult Emit(EntityDecl entity, UnionDecl statusUnion) =>
        Emit(entity.Transitions, statusUnion);

    /// <summary>
    /// Emit the diagram of a union's own transitions.
    /// Returns an empty diagram if the union has no transitions.
    /// </summary>
    public static MermaidResult Emit(UnionDecl union) =>
        Emit(union.Transitions, union);

    /// <summary>
    /// Resolves the declared union that a transitions block targets: the type
    /// of the field named <see cref="TransitionsBlock.TargetField"/>, resolved
    /// in <paramref name="module"/>'s scope with its imports by
    /// <see cref="TransitionEmitter.GovernedUnion"/>, the resolver the
    /// generated <c>IsTerminal</c> uses. Returns an empty-variants placeholder
    /// when the union cannot be resolved (e.g. it lives in an unreferenced
    /// module) so the emitter can still produce a diagram without spurious
    /// validation warnings.
    /// </summary>
    public static UnionDecl ResolveStatusUnion(
        TransitionsBlock transitions,
        IReadOnlyList<FieldDecl> fields,
        ModuleDecl module,
        IReadOnlyDictionary<string, ModuleDecl> moduleLookup) =>
        TransitionEmitter.GovernedUnion(fields, transitions, module, moduleLookup)
            ?? new UnionDecl("__unknown__", Array.Empty<string>(), Array.Empty<UnionVariant>(), null, transitions.Location);

    /// <summary>
    /// Emit the diagram of <paramref name="transitions"/> over the states of
    /// <paramref name="statusUnion"/>. A nonempty diagram uses LF line endings,
    /// including its final newline, on every host.
    /// </summary>
    public static MermaidResult Emit(TransitionsBlock? transitions, UnionDecl statusUnion)
    {
        if (transitions is null)
            return new MermaidResult(string.Empty, []);

        // A decorating block draws its union's graph, from where the union's
        // creation transitions enter, as TransitionGraph.Of reads it (#744, Q5).
        transitions = Analysis.TransitionDecoration.Displayed(transitions, statusUnion, creation: true);

        // A whole record is one state: there is no graph to draw (#744, D6).
        if (transitions.WholeRecord
            || (transitions.Entries.Count == 0 && transitions.Never.Count == 0 && transitions.Handles.Count == 0))
            return new MermaidResult(string.Empty, []);

        // The states are the union's cases, a type case named by its type
        // (#744 with #1241, D8).
        var states = Analysis.TransitionFacts.StatesOf(statusUnion);
        var validVariants = new HashSet<string>(states, StringComparer.Ordinal);

        // When the union is a placeholder (no variants), skip validation to
        // avoid spurious warnings. This happens when callers synthesize a
        // fallback union because the real status union isn't in scope.
        var validate = validVariants.Count > 0;

        var diagnostics = new List<Diagnostic>();

        var sb = new StringBuilder();
        sb.Append("flowchart LR\n");

        // A bare id declares a node, so a state no edge names still appears.
        foreach (var state in states)
            sb.Append($"    {state}\n");

        // Edges are numbered in the order they are written; `linkStyle`
        // addresses the never edges by that number.
        var edgeIndex = 0;
        var neverEdges = new List<int>();

        // The start: `init State`, or the case a field machine's `init { … }`
        // seed enters (Codex 4404134725), as the graph reads it. Analysis
        // checks a seed; `init State` is checked here too.
        var start = transitions.StartState;
        var hasEntry = start is not null
            || transitions.Entries.Any(e => e.Arrows.Any(a => a.FromInit));
        if (hasEntry)
            sb.Append($"    {StartNode}((\" \"))\n");
        if (start is not null)
        {
            if (validate && transitions.InitState is { } init)
                ValidateState(init, "start", statusUnion.Name, transitions.InitLocation ?? transitions.Location, diagnostics);
            sb.Append($"    {StartNode} --> {start}\n");
            edgeIndex++;
        }

        // Overloads of one name over the same arrow draw it once: one edge
        // per source, target and label (#744).
        var drawn = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in transitions.Entries)
        {
            foreach (var arrow in entry.Arrows)
            {
                // `=> unchanged` keeps the state: no edge to draw.
                if (arrow.TargetVariant is not { } target)
                    continue;
                var targetName = arrow.EnteredCase ?? CommonEmitter.ResolveVariantName(target);

                if (validate)
                    ValidateState(targetName, "target", statusUnion.Name, arrow.Location, diagnostics);

                var sources = arrow.FromInit
                    ? arrow.SourceVariants.Prepend(StartNode)
                    : arrow.SourceVariants;
                foreach (var source in sources)
                {
                    if (validate && source != StartNode)
                        ValidateState(source, "source", statusUnion.Name, arrow.Location, diagnostics);

                    var edge = $"    {source} -->|{EdgeLabel(Labelled(entry.Name, arrow, source), arrow.Guard)}| {targetName}";
                    if (!drawn.Add(edge))
                        continue;
                    sb.Append(edge).Append('\n');
                    edgeIndex++;
                }
            }
        }

        // A fact's arrow (#744) is an edge labelled with its variant; `_`
        // leaves every state. An arm an earlier unguarded arrow takes first
        // is no arm of `Apply` (TRULIC2049), so it is not drawn.
        foreach (var (group, fact) in transitions.Handles.SelectMany(group => group.Facts.Select(fact => (group, fact))))
        {
            foreach (var arrow in fact.Arrows)
            {
                if (arrow.TargetVariant is not { } target)
                    continue;
                var targetName = arrow.EnteredCase ?? CommonEmitter.ResolveVariantName(target);
                if (validate)
                    ValidateState(targetName, "target", statusUnion.Name, arrow.Location, diagnostics);
                var sources = Analysis.TransitionChains.FactArmSources(group, fact.Name, arrow, states);
                foreach (var source in sources)
                {
                    var edge = $"    {source} -->|{EdgeLabel(Labelled(fact.Name, arrow, source), arrow.Guard)}| {targetName}";
                    if (!drawn.Add(edge))
                        continue;
                    sb.Append(edge).Append('\n');
                    edgeIndex++;
                }
            }
        }

        foreach (var claim in transitions.Never)
        {
            // Validate the target once per claim — not inside the inner
            // source loop, which would report the same target repeatedly.
            if (validate)
                ValidateState(claim.TargetVariant, "target", statusUnion.Name, claim.Location, diagnostics);

            var sources = claim.FromInit
                ? claim.SourceVariants.Prepend(StartNode)
                : claim.SourceVariants;
            foreach (var source in sources)
            {
                if (validate && source != StartNode)
                    ValidateState(source, "source", statusUnion.Name, claim.Location, diagnostics);

                var kind = claim.Ever ? "never, by any route" : "never";
                var text = claim.Because is null ? kind : $"{kind}: {claim.Because}";
                sb.Append($"    {source} -.->|{Label(text)}| {claim.TargetVariant}\n");
                neverEdges.Add(edgeIndex++);
            }
        }

        if (neverEdges.Count > 0)
            sb.Append($"    linkStyle {string.Join(",", neverEdges)} stroke:red,stroke-dasharray:5 5\n");

        return new MermaidResult(sb.ToString(), diagnostics);

        // An edge label is a quoted string, and `"` becomes `#quot;` so it
        // cannot end the string. `|` becomes `#124;`: the edge's `|…|`
        // delimiters close on it even inside the quotes, so a guard's
        // `a || b` or a `because` text with a pipe would end the label early.
        // A source pattern (#744 with #1241, D16) names what the guard reads.
        static string Labelled(string name, TransitionArrow arrow, string source) =>
            TransitionCoverage.SourcePattern(arrow, source) is { } pattern ? $"{name} from {pattern}" : name;

        static string Label(string text) =>
            "\"" + SanitizeLabel(text).Replace("\"", "#quot;").Replace("|", "#124;") + "\"";

        // A guarded edge (#744) carries its condition. `<` and `>` become
        // entity codes so Mermaid does not read them as markup.
        static string EdgeLabel(string entryName, AstNode? guard) =>
            guard is null
                ? Label(entryName)
                : Label($"{entryName} when {TrulicExpressionFormatter.Format(guard)}")
                    .Replace("<", "#lt;").Replace(">", "#gt;");

        void ValidateState(string name, string role, string unionName, SourceLocation location, List<Diagnostic> diags)
        {
            if (!validVariants.Contains(name))
                diags.Add(new Diagnostic(
                    DiagnosticCodes.UnknownTransitionState,
                    $"Transition {role} '{name}' is not a variant of union '{unionName}'.",
                    DiagnosticSeverity.Warning,
                    location));
        }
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
