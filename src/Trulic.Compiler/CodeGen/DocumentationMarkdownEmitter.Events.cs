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
            var name = row.QualifiedName;
            var label = unions.TryGetValue((row.Module, row.Union), out var target)
                ? $"[{name}]({target.Module}.md#{target.Anchor})" : name;
            sb.Append("| ").Append(label).Append(" | ").Append(Emitters(row))
                .Append(" | ").Append(Handlers(row)).Append(" |\n");
        }
        sb.Append("\n## System diagram\n\n```mermaid\n").Append(MermaidEmitter.EventFlow(docs.Events));
        return sb.Append("```\n").ToString();
    }

    private static string EventLink(DocDeclarationTarget target) =>
        $"[{target.Module}.{target.Name}]({target.Module}.md#{target.Anchor})";

    private static string Emitters(DocEventCase row) =>
        row.Emitters.Count + row.PossibleEmitters.Count == 0
            ? row.HostSupplied ? "Host supplied" : "No emitter"
            : string.Join(", ", row.Emitters.Select(EventLink)
                .Concat(row.PossibleEmitters.Select(t => EventLink(t) + " (possible)")));

    private static string Handlers(DocEventCase row) =>
        row.Handlers.Count == 0 ? "No fact group" : string.Join(", ", row.Handlers.Select(EventLink));

    private static ILookup<(string Module, string Kind, string Name), DocEventCase> EventsByDeclaration(DocSystem docs) =>
        docs.Events.SelectMany(row => row.Emitters.Concat(row.PossibleEmitters).Concat(row.Handlers)
            .Select(t => (t.Module, t.Kind, t.Name)).Append((row.Module, "union", row.Union)).Distinct()
            .Select(key => (key, row))).ToLookup(e => e.key, e => e.row);

    private static void WriteEventLinks(StringBuilder sb, IEnumerable<DocEventCase> rows, DocDeclarationTarget target)
    {
        foreach (var row in rows)
        {
            var union = target.Kind == "union" && row.Module == target.Module && row.Union == target.Name;
            var takes = row.Handlers.Contains(target);
            var possible = row.PossibleEmitters.Contains(target);
            sb.Append("**Event** · [").Append(row.QualifiedName).Append("](EVENT-FLOW.md)");
            if (possible) sb.Append(" (possible)");
            if (union || takes)
                sb.Append(row.Emitters.Count + row.PossibleEmitters.Count == 0 ? " · " : " · Emitted by ").Append(Emitters(row));
            if (union || !takes)
                sb.Append(row.Handlers.Count == 0 ? " · " : " · Handled by ").Append(Handlers(row));
            sb.Append("\n\n");
        }
    }
}
