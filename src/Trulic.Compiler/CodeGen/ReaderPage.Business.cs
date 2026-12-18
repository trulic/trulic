using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Trulic.Compiler.Docs;
using static Trulic.Compiler.CodeGen.DocumentationMarkdownEmitter;
using static Trulic.Compiler.CodeGen.MarkdownHtml;

namespace Trulic.Compiler.CodeGen;

internal sealed partial class ReaderPage
{
    private const int PreviewRows = 3;

    public void Fold(int start, int end, string label, string kind = "", (string Anchor, string Kind)? passage = null)
    {
        if (start == end) return;
        var css = kind.Length == 0 ? "fold" : "fold " + kind;
        Block(start, start, $"<details class=\"{css}\"{PassageAt(passage)}><summary>{Text(label)}</summary>");
        Block(end, end, "</details>");
    }

    private static readonly Regex WordBreak = new(@"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])",
        RegexOptions.CultureInvariant);

    internal static string Caption(string name)
    {
        if (name.Length == 0 || name.Contains('_')) return name;
        var words = WordBreak.Split(name);
        words[0] = char.ToUpperInvariant(words[0][0]) + words[0].Substring(1);
        for (var i = 1; i < words.Length; i++)
            if (words[i].Length > 1 && char.IsLower(words[i][1]))
                words[i] = char.ToLowerInvariant(words[i][0]) + words[i].Substring(1);
        return string.Join(" ", words);
    }

    public void Title(int at, string name) =>
        Block(at, at, $"<h4 class=\"rule-name\"><small>{Text(id.Substring(2))} · {Text(name)}</small>{Text(Caption(name))}</h4>");

    public bool Decision(int at, DocRule.Conditional rule, DocFunction function, IEnumerable<DocOutcomeOwner> owners, string anchor)
    {
        // Keep the full evidence table for indirect, mixed or incomplete evidence.
        if (rule is not { Test: { } test, Then: DocValue.Shown yes, Else: DocValue.Shown no }
            || yes.Text.Contains('\n') || no.Text.Contains('\n'))
            return false;
        var rows = function.Verifications.SelectMany(v => v.Assertions).ToList();
        if (rows.Count == 0 || function.Verifications.Any(b => b.Result is not ClaimResult.Verified)
            || rows.Any(row => row.Example is not { Result: ClaimResult.Verified, Execution: DocExecution.Returned }
            || row.Inputs.Count == 0 || row.Inputs.Any(input => input.Value is not DocValue.Shown))) return false;

        var table = new StringBuilder("<section class=\"policy\"").Append(PassageAt((anchor, "Rule"))).Append("><table><thead><tr><th>")
            .Append(Text(Caption(test.Parameter))).Append("</th><th>Result</th><th>Verified examples</th></tr></thead><tbody>");
        var credited = new HashSet<DocEvidenceReference>();
        bool Branch(DocOutcomeId outcome, string title, string result)
        {
            if (links.Outcome(outcome) is not { Evidence: DocCoverageKind.ByExample } evidence) return false;
            table.Append("<tr><td>").Append(Text(title)).Append("</td><td>").Append(Text(result)).Append("</td><td>");
            var count = 0;
            foreach (var reference in evidence.References)
            {
                if (reference.Target != outcome.Owner || reference.Kind != DocEvidenceReferenceKind.Row
                    || links.Find(reference) is not { Row: { Example.Result: ClaimResult.Verified } row } destination
                    || row.Taken?.Contains(outcome) != true || !credited.Add(reference)) return false;
                if (++count > PreviewRows) continue;
                if (count > 1) table.Append(", ");
                table.Append(Link(destination, InputBlock(row)));
            }
            if (count > PreviewRows) table.Append(" + ").Append(count - PreviewRows).Append(" more");
            table.Append("</td></tr>");
            return count > 0;
        }

        var (thenFirst, left, right) = Ranges(test);
        if (!Branch(thenFirst ? rule.ThenOutcome : rule.ElseOutcome, left, thenFirst ? yes.Text : no.Text)
            || !Branch(thenFirst ? rule.ElseOutcome : rule.ThenOutcome, right, thenFirst ? no.Text : yes.Text)
            || credited.Count != rows.Count) return false;
        table.Append("</tbody></table><p>").Append(rows.Count).Append(" examples passed. Both outcomes ran.</p>");
        foreach (var variant in owners.SelectMany(o => o.Evidence!.Variants ?? []))
        {
            if (function.Params.Count != 1 || variant is not { CaughtBy: [var reference] } || !credited.Contains(reference)
                || links.Find(reference) is not { Row: { } row } destination
                || ValueText(row.Inputs[0].Value) != test.Literal) continue;
            if (BoundaryEffect(function, variant) is not { } effect) continue;
            table.Append("<p class=\"boundary\">The example at ").Append(Link(destination, test.Literal))
                .Append(" caught a deliberate change. ").Append(effect).Append("</p>");
            break;
        }
        Block(at, at, table.Append("</section>").ToString());
        return true;
    }

    private static (bool ThenFirst, string Left, string Right) Ranges(DocParameterTest test)
    {
        var n = test.Literal;
        if (n is "true" or "false") return (n == "true", "True", "False");
        return test.Operator switch
        {
            DocComparison.Greater or DocComparison.LessOrEqual =>
                (test.Operator == DocComparison.LessOrEqual, $"{n} or less", $"Over {n}"),
            DocComparison.GreaterOrEqual or DocComparison.Less =>
                (test.Operator == DocComparison.Less, $"Under {n}", $"{n} or more"),
            DocComparison.Equal or DocComparison.NotEqual =>
                (test.Operator == DocComparison.Equal, $"Exactly {n}", $"Except {n}"),
            _ => throw new ArgumentOutOfRangeException(nameof(test)),
        };
    }

    private static string Link(DocEvidenceLinks.Destination destination, string label) =>
        $"<a href=\"#m-{Attribute(destination.Module + destination.Anchor)}\">{Text(label)}</a>";

    private void HostInputs(int at, IReadOnlyList<string> names)
    {
        if (names.Count == 0) return;
        static string Describe(string name) => name switch
        {
            "Moment" => " (a fixed instant)",
            "CauseId" => " (the cause identifier)",
            "Collation" => " (the text sort order)",
            _ => "",
        };
        var parts = names.Select(name => $"<strong>{Text(name)}</strong>{Describe(name)}");
        Block(at, at, $"<p class=\"context\" data-capabilities=\"{Attribute(string.Join(" ", names))}\">The host supplies {string.Join(" and ", parts)}.</p>");
    }

    private static string Context(DocAssertion row) =>
        string.Join("<br>", row.Capabilities.Select(cap =>
        {
            var label = row.Capabilities.Count == 1 ? "" : $"<span>{Text(cap.Name)}</span> ";
            return label + (cap.Input is { } index ? Text(ValueText(row.Inputs[index].Value))
                : cap.VerificationDefault is { } value ? Text(value) + "<span> · verification default</span>"
                : "Omitted");
        }));

    private static string Inputs(DocAssertion row, IReadOnlyList<DocParam>? parameters)
    {
        if (row.From is not null || row.Inputs.Count < 2) return Text(InputBlock(row));
        var positional = parameters?.Count == row.Inputs.Count && row.Inputs.All(input => input.Path is null);
        return string.Join("<br>", row.Inputs.Select((input, i) =>
        {
            var name = input.Path ?? (positional || i == 0 && parameters is { Count: > 0 } ? parameters![i].Name : null);
            var label = name is null ? "" : $"<span>{Text(Caption(name))}</span> ";
            return label + Text(ValueText(input.Value));
        }));
    }

    private static string Expectation(DocExpected expected) => expected switch
    {
        DocExpected.Matches { Items.Count: > 0 } match when match.Items.All(item => item is DocPatternItem.Field) =>
            string.Join("<br>", match.Items.OfType<DocPatternItem.Field>().Select(field =>
                $"<span>{Text(Caption(field.Path))}</span> <strong>{Text(ValueText(field.Value))}</strong>")),
        DocExpected.Compares { Op: DocComparison.Equal, SpelledIs: false, Emits: null, Tagged: null } comparison =>
            Text(ValueText(comparison.Value)),
        _ => Text(FormatExpected(expected)),
    };

    public void Examples(int start, int end, IReadOnlyList<DocVerification> blocks, string anchorBase, bool preview,
        IReadOnlyList<DocParam>? parameters = null)
    {
        var rows = blocks.SelectMany(b => b.Assertions).ToList();
        if (rows.Count == 0) return;
        var passed = rows.Count(row => row.Example?.Result is ClaimResult.Verified);
        if (passed != rows.Count || passed == 0 || blocks.Any(b => b.Result is not ClaimResult.Verified))
        {
            var results = rows.GroupBy(r => r.Example?.Result.Label() ?? "no result")
                .Select(g => $"{g.Count()} {g.Key}");
            Block(start, start, $"<p class=\"summary\">Examples · {Text(string.Join(" · ", results))}</p>");
            if (rows.Count > 8 && passed > 0 && passed < rows.Count)
            {
                var issues = new StringBuilder("<p class=\"business gap\">");
                for (var b = 0; b < blocks.Count; b++)
                {
                    for (var i = 0; i < blocks[b].Assertions.Count; i++)
                    {
                        var row = blocks[b].Assertions[i];
                        if (row.Example?.Result is ClaimResult.Verified) continue;
                        var anchor = id + DocEvidenceLinks.RowAnchor(anchorBase, b, i);
                        ExampleLink(issues, anchor, row, b + 1, i + 1);
                        issues.Append("<br>");
                    }
                }
                Block(start, start, issues.Append("</p>").ToString());
                Fold(start, end, $"All {rows.Count.ToString(CultureInfo.InvariantCulture)} examples", "examples");
            }
            return;
        }

        if (preview && rows.All(row => row.Inputs.All(input => input.Value is DocValue.Shown)))
        {
            var context = rows[0].Capabilities;
            var contextual = context.Count > 0 && rows.All(row => row.Capabilities.Count == context.Count);
            var input = contextual && parameters is [var parameter] ? Text(Caption(parameter.Name)) : "Input";
            var html = new StringBuilder(contextual ? "<table class=\"business checked contextual\">" : "<table class=\"business checked\">");
            html.Append("<thead><tr><th>").Append(input).Append("</th>");
            if (contextual)
                html.Append("<th>").Append(context.Count == 1 ? Text(context[0].Name) : "Capabilities").Append("</th>");
            html.Append("<th>Verified expectation</th></tr></thead><tbody>");
            var count = 0;
            for (var b = 0; b < blocks.Count && count < PreviewRows; b++)
            {
                for (var i = 0; i < blocks[b].Assertions.Count && count < PreviewRows; i++, count++)
                {
                    var row = blocks[b].Assertions[i];
                    var anchor = id + DocEvidenceLinks.RowAnchor(anchorBase, b, i);
                    var subject = contextual ? row with
                    {
                        Inputs = row.Inputs.Where((_, index) => !row.Capabilities.Any(cap => cap.Input == index)).ToList(),
                    } : row;
                    html.Append("<tr><td><a href=\"#").Append(Attribute(anchor)).Append("\">")
                        .Append(Inputs(subject, parameters)).Append("</a></td>");
                    if (contextual) html.Append("<td>").Append(Context(row)).Append("</td>");
                    html.Append("<td>").Append(Expectation(row.Expected)).Append("</td></tr>");
                }
            }
            Block(start, start, html.Append("</tbody></table>").ToString());
        }
        Fold(start, end, passed > PreviewRows ? $"All {passed.ToString(CultureInfo.InvariantCulture)} examples" : "Example details", "examples");
    }
}
