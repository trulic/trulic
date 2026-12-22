using System.Text;
using Trulic.Compiler.Docs;
using static Trulic.Compiler.CodeGen.DocumentationMarkdownEmitter;
using static Trulic.Compiler.CodeGen.MarkdownHtml;

namespace Trulic.Compiler.CodeGen;

internal sealed partial class ReaderPage
{
    // A disclosure needs a whole table cell or block. Only the emitter can supply a marked fragment.
    private readonly Dictionary<string, string> _fragments = new(StringComparer.Ordinal);

    public string? Fragment(string text) =>
        text.StartsWith(mark, StringComparison.Ordinal) && _fragments.TryGetValue(text, out var html) ? html : null;

    public string ShownBy(string module, DocOutcomeEvidence? outcome, bool standalone)
    {
        var html = new StringBuilder("<div class=\"shown-by\">");
        if (standalone) html.Append("<span class=\"summary\">Shown by</span>");
        if (outcome is null)
            html.Append("No outcome recorded");
        else
            WriteReferences(html, module, outcome);
        var key = mark + _fragments.Count;
        _fragments.Add(key, html.Append("</div>").ToString());
        return key;
    }

    private void WriteReferences(StringBuilder html, string module, DocOutcomeEvidence outcome)
    {
        var rows = new List<DocEvidenceLinks.Destination>();
        var other = new List<DocEvidenceReference>();
        foreach (var reference in outcome.References)
        {
            if (reference.Kind == DocEvidenceReferenceKind.Row && links.Find(reference) is { Row.Example: not null } row)
                rows.Add(row);
            else
                other.Add(reference);
        }

        if (outcome.References.All(reference => reference.Kind != DocEvidenceReferenceKind.Row))
            html.Append(outcome.Evidence == DocCoverageKind.Dead ? "Proved unreachable" : "No example");

        var local = rows.Where(row => Target(row) == outcome.Id.Owner)
            .OrderBy(row => row.Block).ThenBy(row => row.Index).ToList();
        var visible = Math.Max(PreviewRows, local.FindLastIndex(row => !Verified(row)) + 1);
        WriteLinks(html, local.Take(visible));
        if (local.Count > visible)
        {
            html.Append("<details><summary>").Append(local.Count - visible).Append(" more verified ")
                .Append(local.Count - visible == 1 ? "example" : "examples").Append("</summary>");
            WriteLinks(html, local.Skip(visible));
            html.Append("</details>");
        }

        var callers = rows.Where(row => Target(row) != outcome.Id.Owner).ToList();
        WriteCallers(html, module, callers.Where(row => !Verified(row)));
        var passed = callers.Where(Verified).ToList();
        if (passed.Count > 0)
        {
            html.Append("<details><summary>").Append(passed.Count)
                .Append(passed.Count == 1 ? " verified example from another rule" : " verified examples from other rules")
                .Append("</summary>");
            WriteCallers(html, module, passed);
            html.Append("</details>");
        }
        foreach (var reference in other)
        {
            if (reference.Protected == true)
                html.Append("<span>").Append(reference.ProtectedLabel).Append("</span>");
            else if (links.Find(reference) is { } claim)
                html.Append(Link(claim, claim.Text));
            else
                html.Append("<span class=\"gap\">").Append(Text($"{DocJson.NameOf(reference.Kind)} {reference.Target}.{reference.Entry}"))
                    .Append(" · link unavailable</span>");
        }
    }

    private static string Target(DocEvidenceLinks.Destination row) => row.Row!.Example!.Reference.Target;

    private static bool Verified(DocEvidenceLinks.Destination row) => row.Row!.Example!.Result is ClaimResult.Verified;

    private static void WriteCallers(StringBuilder html, string module, IEnumerable<DocEvidenceLinks.Destination> rows)
    {
        foreach (var group in rows.GroupBy(Target, StringComparer.Ordinal))
        {
            var name = group.First().Module == module && group.Key.StartsWith(module + ".", StringComparison.Ordinal)
                ? group.Key.Substring(module.Length + 1) : group.Key;
            html.Append("<div class=\"via\"><strong>").Append(Text(name)).Append("</strong><div class=\"via-links\">");
            WriteLinks(html, group.OrderBy(row => row.Block).ThenBy(row => row.Index));
            html.Append("</div></div>");
        }
    }

    private static void WriteLinks(StringBuilder html, IEnumerable<DocEvidenceLinks.Destination> rows)
    {
        foreach (var row in rows)
            ExampleLink(html, "m-" + row.Module + row.Anchor, row.Row!, row.Block, row.Index);
    }

    private static void ExampleLink(StringBuilder html, string anchor, DocAssertion row, int block, int index)
    {
        var result = row.Example?.Result.Label() ?? "no result";
        var verified = row.Example?.Result is ClaimResult.Verified;
        var target = row.Example?.Reference.Target;
        var position = $"Example {block}.{index}";
        html.Append("<a class=\"example-link ").Append(DocumentationHtmlEmitter.BadgeClass(result))
            .Append("\" href=\"#").Append(Attribute(anchor))
            .Append("\" title=\"").Append(Attribute(InputBlock(row)))
            .Append("\" aria-description=\"").Append(Attribute($"{target} · {position} · {result}")).Append("\">");
        if (row.From is not null)
            html.Append(Text(InputBlock(row)));
        else
        {
            if (row.Inputs.Count == 0) html.Append("No inputs");
            for (var i = 0; i < row.Inputs.Count; i++)
            {
                if (i > 0) html.Append(" · ");
                var input = row.Inputs[i];
                var name = input.Path ?? (row.Inputs.Count > 1 ? input.Parameter : null);
                if (name is not null) html.Append("<span>").Append(Text(Caption(name))).Append("</span> ");
                html.Append(CompactValue(input.Value));
            }
        }
        foreach (var capability in row.Capabilities.Where(c => c.Input is null))
            html.Append(" · <span>").Append(Text(capability.Name)).Append("</span> ")
                .Append(capability.VerificationDefault is { } value ? Text(value) + " (default)" : "omitted");

        if (row.Expected is DocExpected.Compares { Op: DocComparison.Equal, Emits: null } eq)
            html.Append(verified ? " → " : " · expected ").Append("<strong>").Append(CompactValue(eq.Value)).Append("</strong>");
        else
            html.Append(verified ? " · " : " · expected ").Append(Text(FormatExpected(row.Expected)));

        if (row.Inputs.Any(input => input.Value is DocValue.Redacted) || row.Expected is DocExpected.Compares { Value: DocValue.Redacted })
            html.Append(" · ").Append(position);
        if (!verified) html.Append(" · ").Append(Text(result));
        html.Append("</a>");
    }

    private static string CompactValue(DocValue value)
    {
        var text = ValueText(value);
        if (value is DocValue.Shown { Type: { } type } && type.StartsWith("Map<", StringComparison.Ordinal)
            && text.StartsWith(type + " {", StringComparison.Ordinal))
            text = text.Substring(type.Length + 1);
        return Text(text);
    }
}
