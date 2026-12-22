using System.Text;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.CodeGen;

public static partial class DocumentationMarkdownEmitter
{
    private static bool HasFlows(DocSystem docs) => docs.Events.Any(row => row.Handlers.Any(h => h.By is not null))
        || docs.Modules.SelectMany(m => m.Entities).Any(e => e.TransitionGraph?.Verifications
            .Any(v => v.Assertions.Any(a => a.Flow is not null)) == true);

    public static string? EmitFlows(DocSystem docs)
    {
        if (!HasFlows(docs)) return null;
        var projects = docs.Modules.ToDictionary(m => m.Name, m => m.Project, StringComparer.Ordinal);
        var graphs = docs.Modules.SelectMany(m => m.Entities.Where(e => e.TransitionGraph is not null)
            .Select(e => (m.Name, Entity: e.Name, Graph: e.TransitionGraph!)))
            .ToDictionary(x => (x.Name, x.Entity), x => x.Graph);
        var links = docs.Events.SelectMany(row => row.Emitters.Concat(row.PossibleEmitters)
            .Where(s => s.Kind == "entity").Select(s => (Site: s, Event: row))).ToList();
        var outgoing = links.ToLookup(x => (x.Site.Module, x.Site.Name, x.Site.Command, x.Site.On), x => x.Event);
        var sb = new StringBuilder("# Flows\n\n");
        sb.Append("The tables show possible steps. Each diagram shows the deliveries in one example. ")
            .Append("An example cannot prove that every transaction follows that route.\n\n")
            .Append("The host supplies a snapshot and commits the states and events together. ")
            .Append("Each event goes to keyed groups in qualified name order. New events go to the back of the queue. ")
            .Append("A rejection, a required recipient that is absent or the delivery limit stops the transaction without a commit.\n\n")
            .Append("Only `init` can handle an absent recipient. `_` matches an existing instance. ")
            .Append("See [Event flow](EVENT-FLOW.md) for all sources and recipients.\n");
        foreach (var pair in graphs.OrderBy(g => g.Key.Name, StringComparer.Ordinal).ThenBy(g => g.Key.Entity, StringComparer.Ordinal))
        {
            var graph = pair.Value;
            var (module, entity) = pair.Key;
            var histories = graph.Verifications.SelectMany(v => v.Assertions.Where(a => a.Flow is not null)
                .Select(a => (v.Name, Row: a, Flow: a.Flow!))).ToList();
            var commands = links.Where(x => x.Site.Module == module && x.Site.Name == entity && x.Site.Command is not null)
                .Select(x => x.Site.Command!).Concat(histories.Select(h => h.Flow.Command)).Distinct(StringComparer.Ordinal);
            foreach (var command in commands)
            {
                var name = $"{module}.{entity}";
                sb.Append("\n## ").Append(InlineCode(name + "." + command)).Append("\n\n")
                    .Append("| Machine | Takes | Change | Emits | Checks |\n|---|---|---|---|---|\n");
                var start = links.FirstOrDefault(x => x.Site.Module == module && x.Site.Name == entity && x.Site.Command == command).Site;
                var machine = start is null ? InlineCode(name) : EventLink(start with { Command = null });
                var sources = new HashSet<string>(StringComparer.Ordinal);
                foreach (var edge in graph.Transitions.Where(e => e.Name == command))
                {
                    sources.Add(edge.From);
                    WriteStep(machine, command, $"{edge.Pattern ?? edge.From} => {edge.To}" +
                        (edge.When is null ? "" : " when " + edge.When), edge.Emits, edge.Checks);
                }
                foreach (var operation in graph.Commands.Where(c => c.Name == command))
                foreach (var arrow in operation.Arrows)
                    WriteStep(machine, command, arrow.Text, arrow.Emits, arrow.Checks);

                var queue = new Queue<DocEventCase>(outgoing[(module, entity, command, null)]);
                var seen = new HashSet<string>(StringComparer.Ordinal);
                while (queue.Count > 0)
                {
                    var current = queue.Dequeue();
                    if (!seen.Add(current.QualifiedName)) continue;
                    if (current.Handlers.Count == 0) WriteStep("Host", current.QualifiedName, "No fact group", [], []);
                    foreach (var site in current.Handlers)
                    {
                        if (site.By is null || !projects.TryGetValue(site.Module, out var project) || project != projects[module]
                            || !graphs.TryGetValue((site.Module, site.Name), out var target))
                        {
                            WriteStep(EventLink(site), current.QualifiedName, site.By is null ? "Host supplied" : "See referenced project", [], []);
                            continue;
                        }
                        var takes = $"{current.QualifiedName} by {site.By}";
                        var arrows = target.Handles.Where(g => g.Union == current.Union).SelectMany(g => g.Members)
                            .Where(f => f.Name == current.Case).SelectMany(f => f.Arrows).ToList();
                        foreach (var arrow in arrows)
                            WriteStep(EventLink(site), takes, arrow.Text, arrow.Emits, arrow.Checks);
                        if (!arrows.Any(a => a.From.Contains("init")))
                            WriteStep(EventLink(site), takes, "Missing recipient stops delivery", [], []);
                        foreach (var next in outgoing[(site.Module, site.Name, null, current.QualifiedName)]) queue.Enqueue(next);
                    }
                }
                var unavailable = graph.States.Except(sources).ToList();
                if (unavailable.Count > 0)
                    sb.Append("\nThe command is unavailable from ").Append(string.Join(", ", unavailable.Select(x => InlineCode(x)))).Append(".\n");
                foreach (var fallback in graph.Otherwise.Where(o => o.Name == command))
                    sb.Append("\nFrom ").Append(InlineCode(fallback.From)).Append(", if no guard holds, the command rejects ")
                        .Append(InlineCode(fallback.Rejects)).Append(".\n");

                var examples = histories.Where(h => h.Flow.Command == command).ToList();
                if (examples.Count == 0) sb.Append("\nNo transaction example covers this command.\n");
                foreach (var example in examples)
                {
                    sb.Append("\n### ").Append(EscapeInline(example.Name)).Append(" — ")
                        .Append(example.Row.Example?.Result.Label() ?? "not run").Append('\n');
                    var flow = example.Flow;
                    if (MermaidEmitter.DeliverySequence(name, command, flow.Deliveries) is { } sequence)
                        sb.Append("\n```mermaid\n").Append(sequence).Append("```\n");
                    WriteHistory(sb, flow);
                }
            }
        }
        return sb.ToString();

        void WriteStep(string machine, string input, string change, IReadOnlyList<DocArrowEvent> events, IReadOnlyList<DocCheck> checks)
        {
            sb.Append("| ").Append(machine).Append(" | ").Append(InlineCode(input)).Append(" | ").Append(InlineCode(change))
                .Append(" | ").Append(events.Count == 0 ? "None" : string.Join(", ", events.Select(e => InlineCode(e.Expression))))
                .Append(" | ").Append(checks.Count == 0 ? "None" : string.Join(", ", checks.Select(c => InlineCode($"{c.Condition} rejects {c.Rejects}"))))
                .Append(" |\n");
        }
    }

    private static void WriteHistory(StringBuilder sb, DocFlow flow)
    {
        foreach (var item in flow.Given) sb.Append("- Given ").Append(InlineCode(item)).Append('\n');
        foreach (var step in flow.Trace?.Split('\n') ?? [])
            if (step.Length > 0) sb.Append("- ").Append(InlineCode(step)).Append('\n');
        foreach (var item in flow.Expected) sb.Append("- Expect ").Append(InlineCode(item)).Append('\n');
    }
}
