using System.Text;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using static Trulic.Compiler.CodeGen.MarkdownHtml;

namespace Trulic.Compiler.CodeGen;

/// <summary>Offsets in generated Markdown keep reader controls out of the author's text.
/// Only the emitter can introduce a block of HTML.</summary>
internal sealed partial class ReaderPage(string id, DocEvidenceLinks links, string mark)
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

    /// <summary>Marks the element that starts at <paramref name="anchor"/> as a passage the guide search reads.
    /// Only a passage with its own result carries <paramref name="verdict"/>.</summary>
    public string Passage(string anchor, string kind, ClaimResult? verdict = null)
    {
        if (!_attributes.ContainsKey(anchor)) _attributes.Add(anchor, PassageData(kind, verdict));
        return Anchor(anchor);
    }

    private static string PassageData(string kind, ClaimResult? verdict) =>
        $" data-passage=\"{Attribute(kind)}\"" + (verdict is null ? "" : $" data-verdict=\"{Attribute(verdict.Label())}\"");

    private string PassageAt((string Anchor, string Kind)? passage) =>
        passage is { } p ? $" id=\"{Attribute(id + p.Anchor)}\"{PassageData(p.Kind, null)}" : "";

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

    public void Wrap(int start, int end, string kind, (string Anchor, string Kind)? passage = null)
    {
        Block(start, start, $"<section class=\"{kind}\"{PassageAt(passage)}>");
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
                renderHtml("</aside></details>");
            }
            offset = end;
        }
        renderText(markdown.Substring(offset));
    }

    public void Author(int start, int end, string label, string? anchor = null) =>
        Block(start, end, $"<details class=\"fold note\"><summary>{label}</summary><aside class=\"author\"{PassageAt(anchor is null ? null : (anchor, label))}>");

    /// <param name="rule">The anchor of the function's rule when the listing is the only place the page shows it.</param>
    public void Listing(int at, DocDeclarationLinks? links, string? rule = null)
    {
        if (links is null) return;
        var html = new StringBuilder("<details class=\"fold listing\"")
            .Append(PassageAt(rule is not null && links.Listing is not null ? (rule, "Rule") : null))
            .Append("><summary>Read the rule</summary>");
        if (links.Listing is { } tokens)
        {
            if (tokens.Any(t => t.Verification))
                html.Append("<label class=\"show-verify\"><input type=\"checkbox\"> Show verification blocks</label>");
            html.Append("<pre class=\"trulic\"><code>");
            var verification = false;
            foreach (var token in tokens)
            {
                if (verification != token.Verification)
                {
                    verification = token.Verification;
                    html.Append(verification ? "<span class=\"verify-block\">" : "</span>");
                }
                html.Append('\n', token.Lines).Append(' ', token.Spaces);
                var tag = token.Kind switch
                {
                    TokenKind.StringLiteral => "i",
                    TokenKind.IntegerLiteral or TokenKind.DecimalLiteral or TokenKind.HexLiteral => "span",
                    TokenKind.TypeIdentifier => "em",
                    >= TokenKind.Module and <= TokenKind.Away => "b",
                    _ => null,
                };
                if (tag is not null) html.Append('<').Append(tag).Append('>');
                html.Append(Text(token.Text));
                if (tag is not null) html.Append("</").Append(tag).Append('>');
            }
            if (verification) html.Append("</span>");
            html.Append("</code></pre>");
        }
        else
            html.Append("<p class=\"summary\">Full code withheld. This declaration or its dependencies may contain protected values.</p>");
        Block(at, at, html.Append("</details>").ToString());
    }

    public void Function(int at, DocFunction function)
    {
        Title(at, function.Name);
        HostInputs(at, function.Capabilities);
        if (function.Kind == DocFunctionKind.Extern)
            Block(at, at, "<p class=\"host\">The host supplies this implementation.</p>");
        if (function.Obligations is { IsMet: false } obligations)
            Block(at, at, $"<p class=\"gap\">{Text(obligations.Summary)}</p>");
    }

    public void Commands(int at, string anchorBase, DocTransitionGraph graph, DocTransitionCoverage? coverage)
    {
        HostInputs(at, graph.Capabilities);
        if (graph.WholeRecord) return;
        var signatures = graph.StateCommands.ToLookup(command => command.Name,
            command => DocumentationMarkdownEmitter.Signature(command.Name, command.Params), StringComparer.Ordinal);
        if (coverage is null)
        {
            foreach (var group in signatures)
                Block(at, at, Heading(anchorBase, group.Key) + Contract(group));
            return;
        }
        if (coverage.Rows.Count > 1)
        {
            var states = new StringBuilder("<label class=\"states\" hidden>From state <select><option value=\"\">All states</option>");
            foreach (var state in coverage.Rows)
                states.Append("<option>").Append(Text(state)).Append("</option>");
            Block(at, at, states.Append("</select><span role=\"status\"></span></label>").ToString());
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
                    html.Append("<p data-from=\"").Append(Attribute(cell.State)).Append('"')
                        .Append(PassageAt(arrow.Route.Length == 0 ? null : (arrow.Route, "Arrow"))).Append("><strong>").Append(Text(arrow.Pattern ?? cell.State))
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
                        {
                            html.Append(" · rejected");
                            if (row.Row is { Example.Result: ClaimResult.Verified, Expected: DocExpected.Rejects { Value: DocValue.Shown reason } })
                                html.Append(" with ").Append(Text(reason.Text));
                        }
                    }
                    html.Append("</p>");
                }
                if (cell.Otherwise is { } rejects)
                    html.Append("<p data-from=\"").Append(Attribute(cell.State)).Append('"')
                        .Append(PassageAt(($"{anchorBase}/transitions/{command}/{cell.State}/otherwise", "Rejection")))
                        .Append(">From ").Append(Text(cell.State)).Append(" when no guard holds, rejects <code>")
                        .Append(Text(rejects)).Append("</code>.</p>");
            }
            Block(at, at, html.Append("</section>").ToString());
        }
    }

    private static string Contract(IEnumerable<string> signatures) =>
        string.Concat(signatures.Select(s => $"<pre class=\"contract\">{Text(s)}</pre>"));

    private string Heading(string anchorBase, string name) =>
        $"<h4 id=\"{Attribute(id + anchorBase + "/command/" + name)}\" data-command=\"{Attribute(name)}\">{Text(name)}</h4>";
}
