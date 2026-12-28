using System.Text;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.CodeGen;

public static partial class DocumentationMarkdownEmitter
{
    public const string DecisionLog = "DECISIONS";

    public static string? EmitDecisions(DocSystem docs)
    {
        if (docs is null) throw new ArgumentNullException(nameof(docs));
        if (docs.Decisions.Count == 0) return null;
        var sb = new StringBuilder("# Decision log\n\n");
        foreach (var group in docs.Decisions.GroupBy(d => d.Status).OrderBy(g => g.Key))
        {
            sb.Append(group.Key == DocDecisionStatus.Open ? "## Open questions\n\n" : "## Decision records\n\n");
            foreach (var entry in group)
            {
                if (entry.Restricted)
                {
                    sb.Append("- Restricted decision · ").Append(entry.Status).Append("\n\n");
                    continue;
                }
                sb.Append("<a id=\"/decision/").Append(entry.Id).Append("\"></a>\n\n### ")
                    .Append(EscapeInline(entry.Question!)).Append("\n\n");
                sb.Append(InlineCode(entry.Id!)).Append(" · ").Append(Location(docs, entry.Definition!)).Append("\n\n");
                foreach (var field in entry.Fields)
                {
                    var text = EscapeInline(field.Text);
                    var destination = FieldDestination(docs, entry, field);
                    sb.Append("- **").Append(char.ToUpperInvariant(field.Kind[0])).Append(field.Kind.Substring(1)).Append("** ");
                    sb.Append(destination is null ? text : $"[{text}]({destination})");
                    if (field.Reason is { } reason) sb.Append(" — ").Append(EscapeInline(reason));
                    sb.Append('\n');
                }
                if (entry.Fields.Count > 0) sb.Append('\n');
                foreach (var target in entry.Targets)
                {
                    var at = target.Location;
                    sb.Append("- [").Append(TargetName(target)).Append("](").Append(at.Module).Append(".md#")
                        .Append(TargetAnchor(at)).Append(") · ").Append(Location(docs, at)).Append('\n');
                }
                sb.Append('\n');
            }
        }
        return sb.ToString();
    }

    private static string TargetName(DocDecisionTarget target) =>
        (target.Declaration ?? target.Location.Module) + " · " +
        System.Text.RegularExpressions.Regex.Replace(target.Kind, "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();

    private static string TargetAnchor(DocDecisionLocation at) => $"/target/{at.Line}-{at.Column}";

    private static string DecisionLink(DocSystem docs, string id) => ViewFile(docs, DecisionLog) + "#/decision/" + id;

    private static string Location(DocSystem docs, DocDecisionLocation at)
    {
        var label = $"{at.Module} ({at.Line},{at.Column})";
        return LocationUrl(docs, at) is { } url ? $"[{label}]({url})" : label;
    }

    private static string? LocationUrl(DocSystem docs, DocDecisionLocation at) =>
        docs.Modules.FirstOrDefault(m => m.Name == at.Module) is { } module && SourceUrl(module) is { } url
            ? url + "#L" + at.Line : null;

    private static string? FieldDestination(DocSystem docs, DocDecision entry, DocDecisionField field)
    {
        if (field.Decision is { } id)
            return docs.Decisions.Any(d => d.Id == id) ? DecisionLink(docs, id) : null;
        if (field.Destination is not { } destination) return null;
        if (Uri.TryCreate(destination, UriKind.Absolute, out var url))
            return url.Scheme is "http" or "https" ? url.AbsoluteUri.Replace("(", "%28").Replace(")", "%29") : null;
        var project = docs.Modules.FirstOrDefault(m => m.Name == entry.Definition?.Module)?.Project;
        var path = project is null ? destination : project + "/" + destination;
        return "../../" + string.Join("/", path.Split('/').Select(Uri.EscapeDataString));
    }

    internal static HashSet<string> DecisionUrls(DocSystem docs)
    {
        var urls = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in docs.Decisions.Where(d => !d.Restricted))
        {
            foreach (var target in entry.Targets.Select(t => t.Location).Append(entry.Definition!))
                if (LocationUrl(docs, target) is { } source) urls.Add(source);
            foreach (var field in entry.Fields)
                if (field.Decision is null && FieldDestination(docs, entry, field) is { } url) urls.Add(url);
        }
        return urls;
    }

    private static void WriteTargets(DocSystem docs, Page page)
    {
        var targets = docs.Decisions.SelectMany(d => d.Targets.Select(t => (Target: t, Decision: d)))
            .Where(item => item.Target.Location.Module == page.Module).GroupBy(item => item.Target)
            .OrderBy(g => g.Key.Location.Line).ThenBy(g => g.Key.Location.Column);
        var first = true;
        foreach (var group in targets)
        {
            if (first) page.Builder.Append("## Business decisions\n\n");
            first = false;
            page.Builder.Append("- ").Append(page.Anchor(TargetAnchor(group.Key.Location)))
                .Append(TargetName(group.Key)).Append(" · ").Append(Location(docs, group.Key.Location));
            foreach (var (_, entry) in group) AppendDecision(page.Builder, docs, entry);
            page.Builder.Append('\n');
        }
        if (!first) page.Builder.Append('\n');
    }

    private static void AppendDecision(StringBuilder sb, DocSystem docs, DocDecision entry) =>
        sb.Append(" · ").Append(entry.Status).Append(" [").Append(EscapeInline(entry.Question!)).Append("](")
            .Append(DecisionLink(docs, entry.Id!)).Append(')');
}
