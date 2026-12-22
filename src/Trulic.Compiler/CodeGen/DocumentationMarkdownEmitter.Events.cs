using System.Text;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.CodeGen;

public static partial class DocumentationMarkdownEmitter
{
    public static string? EmitEvents(DocSystem docs)
    {
        if (docs is null) throw new ArgumentNullException(nameof(docs));
        if (docs.Events.Count == 0) return null;
        var unions = docs.Modules.SelectMany(m => m.DeclarationLinks).Select(l => l.Target)
            .Where(t => t.Kind == "union").ToDictionary(t => (t.Module, t.Name));
        var sb = new StringBuilder("# Event flow\n\n");
        var routed = docs.Events.Any(e => e.Handlers.Any(h => h.By is not null));
        if (!routed) sb.Append("Functions can emit events directly or through calls. ");
        sb.Append("A rejection discards the events. ")
          .Append(routed ? "The queue delivers events to keyed groups in name order. The host supplies the other groups."
              : "The host supplies events to each fact group. A handler can leave the state unchanged.")
          .Append("\n\n");
        if (docs.Events.Any(e => e.PossibleEmitters.Count > 0))
            sb.Append("A dotted line marks a possible case. The compiler knows the union but cannot identify the case.\n\n");
        sb.Append("| Event case | ").Append(routed ? "Emitted by" : "Functions").Append(" | Fact groups |\n|---|---|---|\n");
        foreach (var row in docs.Events)
        {
            var name = EscapeInline(row.QualifiedName);
            var label = unions.TryGetValue((row.Module, row.Union), out var target)
                ? $"[{name}]({target.Module}.md#{target.Anchor})" : name;
            sb.Append("| ").Append(label).Append(" | ").Append(Emitters(row))
                .Append(" | ").Append(Handlers(row, routed)).Append(" |\n");
        }
        sb.Append("\n## System diagram\n");
        foreach (var diagram in MermaidEmitter.EventFlow(docs.Events))
            sb.Append("\n```mermaid\n").Append(diagram).Append("```\n");
        var first = true;
        foreach (var module in docs.Modules)
        foreach (var entity in module.Entities)
        foreach (var block in entity.TransitionGraph?.Verifications ?? [])
        foreach (var row in block.Assertions)
        {
            if (row.Flow is not { } flow) continue;
            if (first) sb.Append("\n## Observed histories\n\nEach history checks one example. It does not prove a rule for every transaction.\n");
            first = false;
            sb.Append("\n### ").Append(EscapeInline($"{module.Name}.{entity.Name}.{flow.Command} — {block.Name}")).Append("\n\n")
                .Append("Result: ").Append(row.Example?.Result.Label() ?? "not run").Append("\n\n");
            WriteHistory(sb, flow);
        }
        return sb.ToString();
    }

    private static string EventLink(DocEventSite target)
    {
        var name = EscapeInline(target.Label);
        return target.Anchor is null ? name : $"[{name}]({target.Module}.md#{target.Anchor})";
    }

    private static string Emitters(DocEventCase row) =>
        row.Emitters.Count + row.PossibleEmitters.Count == 0
            ? row.HostSupplied ? "Host supplied" : "No emitter"
            : string.Join(", ", row.Emitters.Select(EventLink)
                .Concat(row.PossibleEmitters.Select(t => EventLink(t) + " (possible)")));

    private static string Handlers(DocEventCase row, bool routed = false) =>
        row.Handlers.Count == 0 ? "No fact group" : string.Join(", ", row.Handlers.Select(site =>
            EventLink(site) + (site.By is { } key ? " by " + InlineCode(key) : routed ? " (host supplied)" : "")));

    private static Dictionary<(string Module, string Kind, string Name), List<DocEventCase>> EventsByDeclaration(
        DocSystem docs, string? onlyModule = null)
    {
        var index = new Dictionary<(string Module, string Kind, string Name), List<DocEventCase>>();
        void Add(string module, string kind, string name, DocEventCase row)
        {
            if (onlyModule is not null && onlyModule != module) return;
            var key = (module, kind, name);
            if (!index.TryGetValue(key, out var rows))
                index[key] = rows = [];
            // A union can handle its own events.
            if (rows.Count == 0 || !ReferenceEquals(rows[rows.Count - 1], row))
                rows.Add(row);
        }
        foreach (var row in docs.Events)
        {
            Add(row.Module, "union", row.Union, row);
            foreach (var t in row.Emitters) Add(t.Module, t.Kind, t.Name, row);
            foreach (var t in row.PossibleEmitters) Add(t.Module, t.Kind, t.Name, row);
            foreach (var t in row.Handlers) Add(t.Module, t.Kind, t.Name, row);
        }
        return index;
    }

    private static void WriteEventLinks(StringBuilder sb, IEnumerable<DocEventCase> rows, DocDeclarationTarget target)
    {
        foreach (var row in rows)
        {
            var union = target.Kind == "union" && row.Module == target.Module && row.Union == target.Name;
            bool Here(DocEventSite site) => site.Module == target.Module && site.Kind == target.Kind && site.Name == target.Name;
            var emits = row.Emitters.Any(Here) || row.PossibleEmitters.Any(Here);
            sb.Append("**Event** · [").Append(EscapeInline(row.QualifiedName)).Append("](EVENT-FLOW.md)");
            if (row.PossibleEmitters.Any(Here))
                sb.Append(" (possible)");
            if (union || row.Handlers.Any(Here))
                sb.Append(row.Emitters.Count + row.PossibleEmitters.Count == 0 ? " · " : " · Emitted by ").Append(Emitters(row));
            if (union || emits)
                sb.Append(row.Handlers.Count == 0 ? " · " : " · Handled by ").Append(Handlers(row));
            sb.Append("\n\n");
        }
    }
}
