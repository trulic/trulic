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
        sb.Append("Functions can emit events directly or through calls. A rejection discards the events. ")
          .Append("The host supplies events to each fact group. A handler can leave the state unchanged.\n\n");
        if (docs.Events.Any(e => e.PossibleEmitters.Count > 0))
            sb.Append("A dotted line marks a possible case. The compiler knows the union but cannot identify the case.\n\n");
        sb.Append("| Event case | Functions | Fact groups |\n|---|---|---|\n");
        foreach (var row in docs.Events)
        {
            var name = EscapeInline(row.QualifiedName);
            var label = unions.TryGetValue((row.Module, row.Union), out var target)
                ? $"[{name}]({target.Module}.md#{target.Anchor})" : name;
            sb.Append("| ").Append(label).Append(" | ").Append(Emitters(row))
                .Append(" | ").Append(Handlers(row)).Append(" |\n");
        }
        sb.Append("\n## System diagram\n");
        foreach (var diagram in MermaidEmitter.EventFlow(docs.Events))
            sb.Append("\n```mermaid\n").Append(diagram).Append("```\n");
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

    private static string Handlers(DocEventCase row) =>
        row.Handlers.Count == 0 ? "No fact group" : string.Join(", ", row.Handlers.Select(EventLink));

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
