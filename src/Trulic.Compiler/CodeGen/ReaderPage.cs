using System.Text;
using Trulic.Compiler.Docs;
using static Trulic.Compiler.CodeGen.MarkdownHtml;

namespace Trulic.Compiler.CodeGen;

/// <summary>Offsets in generated Markdown keep reader controls out of the author's text.
/// Only the emitter can introduce a block of HTML.</summary>
internal sealed class ReaderPage(string id, DocEvidenceLinks links, string mark)
{
    private readonly List<(int Start, int End, string Html)> _blocks = [];
    private readonly Dictionary<string, string> _attributes = new(StringComparer.Ordinal);

    public string Anchor(string anchor) => $"<a id=\"{mark}{anchor}\"></a>";

    public string? Identity(string token) =>
        token.StartsWith(mark, StringComparison.Ordinal) ? token.Substring(mark.Length) : null;

    public string RenderAnchor(string token, string raw)
    {
        if (Identity(token) is not { } anchor) return Text(raw);
        _attributes.TryGetValue(anchor, out var attributes);
        return $"<a id=\"{Attribute(id + anchor)}\"{attributes}></a>";
    }

    public string Command(string anchor, string name)
    {
        _attributes.Add(anchor, $" data-command=\"{Attribute(name)}\"");
        return Anchor(anchor);
    }

    public string Example(string anchor, DocAssertion row)
    {
        var input = DocumentationMarkdownEmitter.InputBlock(row);
        var result = row.Example?.Result.Label() ?? "no result";
        _attributes.Add(anchor, $" data-input=\"{Attribute(input)}\" data-result=\"{Attribute(result)}\"");
        return Anchor(anchor);
    }

    private void Block(int start, int end, string html) => _blocks.Add((start, end, html));

    public void Wrap(int start, int end, string kind)
    {
        Block(start, start, $"<section class=\"{kind}\">");
        Block(end, end, "</section>");
    }

    public void Render(string markdown, Action<string> renderText, Action<string> renderHtml, Action<string> renderAuthor)
    {
        var offset = 0;
        foreach (var (start, end, html) in _blocks)
        {
            if (start > offset)
                renderText(markdown.Substring(offset, start - offset));
            renderHtml(html);
            if (end > start)
            {
                renderAuthor(markdown.Substring(start, end - start));
                renderHtml("</aside>");
            }
            offset = end;
        }
        renderText(markdown.Substring(offset));
    }

    public void Author(int start, int end, string label) =>
        Block(start, end, $"<aside class=\"author\"><strong>{label}</strong>");

    public void Function(int at, DocFunction function)
    {
        Block(at, at, $"<h4 class=\"rule-name\"><small>{Text(id.Substring(2))}</small>{Text(function.Name)}</h4>");
        var rows = function.Verifications.SelectMany(v => v.Assertions).ToList();
        if (rows.Count > 0)
        {
            var summary = string.Join(" · ", rows.GroupBy(row => row.Example?.Result.Label() ?? "no result")
                .Select(group => $"{group.Count()} {group.Key}"));
            Block(at, at, $"<p class=\"summary\">Examples · {Text(summary)}</p>");
        }
        if (function.Kind == DocFunctionKind.Extern)
            Block(at, at, "<p class=\"host\">The host supplies this implementation.</p>");
        if (function.Obligations is { IsMet: false } obligations)
            Block(at, at, $"<p class=\"gap\">{Text(obligations.Summary)}</p>");
    }

    public void Commands(int at, string anchorBase, DocTransitionGraph graph, DocTransitionCoverage? coverage)
    {
        if (graph.WholeRecord) return;
        var signatures = graph.StateCommands.ToLookup(command => command.Name,
            command => DocumentationMarkdownEmitter.Signature(command.Name, command.Params), StringComparer.Ordinal);
        if (coverage is null)
        {
            foreach (var group in signatures)
                Block(at, at, Heading(anchorBase, group.Key) + Contract(group));
            return;
        }
        var cells = coverage.Cells.Where(c => c.Allowed).ToLookup(c => c.Command, StringComparer.Ordinal);
        foreach (var command in coverage.Commands)
        {
            var html = new StringBuilder("<section class=\"route\">").Append(Heading(anchorBase, command))
                .Append(Contract(signatures[command]));
            if (signatures[command].Skip(1).Any())
                html.Append("<p class=\"gap\">This command has multiple signatures. The state table groups them by name. Check each example for the arguments used.</p>");
            foreach (var cell in cells[command])
            {
                foreach (var arrow in cell.Arrows)
                {
                    html.Append("<p><strong>").Append(Text(arrow.Pattern ?? cell.State))
                        .Append(arrow.Unchanged ? " keeps " : " → ").Append(Text(arrow.To)).Append("</strong>");
                    if (arrow.When is { } when)
                        html.Append(" when <code>").Append(Text(when)).Append("</code>");
                    if (cell.Uncertified)
                        html.Append(" · uncertified");
                    foreach (var check in arrow.Checks)
                    {
                        html.Append("<br>Requires <code>").Append(Text(check.Condition))
                            .Append("</code>. Otherwise rejects <code>").Append(Text(check.Rejects)).Append("</code>.");
                        if (check.Because is { } reason)
                            html.Append("<br><span class=\"author\">Author’s reason · ").Append(Text(reason)).Append("</span>");
                    }
                    var rows = arrow.References.Select(links.Find).OfType<DocEvidenceLinks.Destination>()
                        .Where(d => d.Row?.Example is not null).ToList();
                    if (!rows.Any(r => r.Row!.Example!.Result is ClaimResult.Verified))
                        html.Append("<br><span class=\"gap\">Allowed by the rule · no verified example</span>");
                    else if (!rows.Any(r => r.Row!.Example is { Result: ClaimResult.Verified, Execution: DocExecution.Returned }))
                        html.Append("<br><span class=\"gap\">No verified return recorded</span>");
                    foreach (var row in rows)
                    {
                        var input = DocumentationMarkdownEmitter.InputBlock(row.Row!);
                        html.Append("<br><a href=\"#").Append(Attribute("m-" + row.Module + row.Anchor))
                            .Append("\">").Append(Text(input)).Append("</a> · ").Append(Text(row.Row!.Example!.Result.Label()));
                        if (row.Row.Example.Execution == DocExecution.Rejected)
                            html.Append(" · rejected");
                    }
                    html.Append("</p>");
                }
                if (cell.Otherwise is { } rejects)
                    html.Append("<p>From ").Append(Text(cell.State)).Append(" when no guard holds, rejects <code>")
                        .Append(Text(rejects)).Append("</code>.</p>");
            }
            Block(at, at, html.Append("</section>").ToString());
        }
    }

    public void Mutations(int at, IEnumerable<DocOutcomeOwner> owners)
    {
        foreach (var variant in owners.SelectMany(o => o.Evidence!.Variants ?? []).Distinct())
        {
            if (variant.Verdict == DocMutationVerdict.Indistinguishable)
            {
                Block(at, at, $"<p class=\"gap\">Change not caught · <code>{Text(variant.Edit)}</code> (occurrence {variant.Occurrence})</p>");
                if (variant.Row is { } suggestion)
                    Block(at, at, $"<p class=\"assurance\">Proposed example · <code>{Text(suggestion)}</code></p>");
            }
        }
    }

    private static string Contract(IEnumerable<string> signatures) =>
        string.Concat(signatures.Select(s => $"<pre class=\"contract\">{Text(s)}</pre>"));

    private string Heading(string anchorBase, string name) =>
        $"<h4 id=\"{Attribute(id + anchorBase + "/command/" + name)}\" data-command=\"{Attribute(name)}\">{Text(name)}</h4>";
}
