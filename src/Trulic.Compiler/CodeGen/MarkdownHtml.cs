using System.Text;
using System.Text.RegularExpressions;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Renders the Markdown the doc emitters write as HTML for the single docs
/// page (#922, #165). It covers the subset those pages use — ATX headings,
/// paragraphs, block quotes, nested lists, pipe tables, fenced code (a
/// <c>mermaid</c> fence becomes a diagram) and the inline code, emphasis and
/// link forms, and a labelled check's <c>&lt;a id&gt;</c> anchor — and
/// escapes everything else as text, so a doc comment can never inject markup. The output is line-oriented: each block and each
/// table row or list item starts a line, so a docs diff shows the lines that
/// changed.
/// </summary>
internal static class MarkdownHtml
{
    /// <summary>What a converter call needs from its page.</summary>
    /// <param name="LinkTarget">Maps a relative link (<c>Foo.md</c>) to the page's anchor, or null to drop the link and keep its text.</param>
    /// <param name="Declaration">For a declaration anchor, or raw level-3 heading when no anchor exists, the block's attributes or null.</param>
    /// <param name="AnchorPrefix">Put before each <c>&lt;a id&gt;</c> anchor's id, so a check anchor stays unique across the pages of one document.</param>
    internal sealed record Options(
        Func<string, string?> LinkTarget,
        Func<string, string?>? Declaration = null,
        string AnchorPrefix = "");

    private static readonly Regex Heading = new(@"^(#{1,6})\s+(.*?)\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex ListItem = new(@"^( *)([-*+]|\d+[.)])\s+(.*)$", RegexOptions.CultureInvariant);
    private static readonly Regex TableSeparator = new(@"^\s*\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?\s*$", RegexOptions.CultureInvariant);
    private static readonly Regex Anchor = new(@"\G<a id=""([^""<>]*)""></a>", RegexOptions.CultureInvariant);
    private static readonly Regex Fence = new(@"^ {0,3}(`{3,}|~{3,})\s*([^`\s]*)", RegexOptions.CultureInvariant);

    /// <summary>The line that opens a function's collapsed source (#1384).
    /// It becomes an element only around one fenced block that
    /// <see cref="SourceClose"/> follows; anywhere else it is text.</summary>
    internal const string SourceOpen = "<details><summary>Source</summary>";

    /// <summary>The line that closes a function's collapsed source.</summary>
    internal const string SourceClose = "</details>";

    public static string Render(string markdown, Options options)
    {
        var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var output = new List<string>();
        var declarationOpen = false;
        RenderBlocks(lines, 0, lines.Length, options, output, ref declarationOpen, topLevel: true);
        if (declarationOpen)
            output.Add("</div>");
        return string.Join("\n", output) + "\n";
    }

    private static void RenderBlocks(
        string[] lines, int start, int end, Options options, List<string> output, ref bool declarationOpen, bool topLevel)
    {
        var i = start;
        while (i < end)
        {
            var line = lines[i];
            if (line.Trim().Length == 0)
            {
                i++;
                continue;
            }

            if (line == SourceOpen && CollapsedSourceEnd(lines, i + 1, end) is { } close)
            {
                output.Add(SourceOpen);
                var inner = false;
                RenderBlocks(lines, i + 1, close, options, output, ref inner, topLevel: false);
                output.Add(SourceClose);
                i = close + 1;
                continue;
            }

            var fence = Fence.Match(line);
            if (fence.Success)
            {
                var marker = fence.Groups[1].Value;
                var language = fence.Groups[2].Value;
                var body = new List<string>();
                i++;
                while (i < end && !lines[i].TrimStart().StartsWith(marker, StringComparison.Ordinal))
                    body.Add(lines[i++]);
                i++;
                output.Add(language == "mermaid" ? "<pre class=\"mermaid\">" : $"<pre class=\"code\" data-lang=\"{Attribute(language)}\">");
                output.AddRange(body.Select(Text));
                output.Add("</pre>");
                continue;
            }

            var heading = Heading.Match(line);
            string? declarationAnchor = null;
            if (topLevel && Anchor.Match(line) is { Success: true } anchor
                && anchor.Length == line.Length
                && anchor.Groups[1].Value.StartsWith("/declarations/", StringComparison.Ordinal))
            {
                var following = i + 1;
                while (following < end && lines[following].Trim().Length == 0) following++;
                if (following < end && Heading.Match(lines[following]) is { Success: true } next
                    && next.Groups[1].Value.Length == 3)
                {
                    declarationAnchor = line;
                    heading = next;
                    i = following;
                }
            }
            if (heading.Success)
            {
                var level = heading.Groups[1].Value.Length;
                var raw = heading.Groups[2].Value;
                if (topLevel && level <= 3 && declarationOpen)
                {
                    output.Add("</div>");
                    declarationOpen = false;
                }
                if (topLevel && level == 3 && options.Declaration?.Invoke(declarationAnchor is null ? raw : Anchor.Match(declarationAnchor).Groups[1].Value) is { } attributes)
                {
                    output.Add($"<div class=\"decl\"{attributes}>");
                    declarationOpen = true;
                }
                if (declarationAnchor is not null)
                    output.Add("<p>" + Inline(declarationAnchor, options) + "</p>");
                output.Add($"<h{level}>{Inline(raw, options)}</h{level}>");
                i++;
                continue;
            }

            if (line.TrimStart().StartsWith(">", StringComparison.Ordinal))
            {
                var quoted = new List<string>();
                while (i < end && lines[i].TrimStart().StartsWith(">", StringComparison.Ordinal))
                {
                    var inner = lines[i].TrimStart().Substring(1);
                    quoted.Add(inner.StartsWith(" ", StringComparison.Ordinal) ? inner.Substring(1) : inner);
                    i++;
                }
                output.Add("<blockquote>");
                var nested = false;
                var quotedLines = quoted.ToArray();
                RenderBlocks(quotedLines, 0, quotedLines.Length, options, output, ref nested, topLevel: false);
                output.Add("</blockquote>");
                continue;
            }

            if (line.TrimStart().StartsWith("|", StringComparison.Ordinal)
                && i + 1 < end && TableSeparator.IsMatch(lines[i + 1]))
            {
                var header = Cells(line);
                var alignments = Cells(lines[i + 1]).Select(Alignment).ToList();
                i += 2;
                output.Add("<table>");
                output.Add("<thead>");
                output.Add("<tr>" + string.Concat(header.Select((c, k) => $"<th{AlignAt(alignments, k)}>{Inline(c, options, tableCell: true)}</th>")) + "</tr>");
                output.Add("</thead>");
                output.Add("<tbody>");
                while (i < end && lines[i].TrimStart().StartsWith("|", StringComparison.Ordinal))
                {
                    var cells = Cells(lines[i++]);
                    output.Add("<tr>" + string.Concat(cells.Select((c, k) => $"<td{AlignAt(alignments, k)}>{Inline(c, options, tableCell: true)}</td>")) + "</tr>");
                }
                output.Add("</tbody>");
                output.Add("</table>");
                continue;
            }

            if (ListItem.IsMatch(line))
            {
                var listEnd = i;
                while (listEnd < end
                       && lines[listEnd].Trim().Length > 0
                       && (ListItem.IsMatch(lines[listEnd]) || lines[listEnd].StartsWith(" ", StringComparison.Ordinal)))
                    listEnd++;
                RenderList(lines, i, listEnd, options, output);
                i = listEnd;
                continue;
            }

            var paragraph = new List<string>();
            while (i < end && lines[i].Trim().Length > 0 && !StartsBlock(lines, i, end))
                paragraph.Add(lines[i++].Trim());
            output.Add("<p>" + string.Join("\n", paragraph.Select(p => Inline(p, options))) + "</p>");
        }
    }

    /// <summary>The line of the <see cref="SourceClose"/> that ends the
    /// collapsed source starting at <paramref name="start"/>: one fenced
    /// block, then the close, with only blank lines between. Null when the
    /// lines hold anything else.</summary>
    private static int? CollapsedSourceEnd(string[] lines, int start, int end)
    {
        int NextText(int from)
        {
            while (from < end && lines[from].Trim().Length == 0)
                from++;
            return from;
        }
        var open = NextText(start);
        if (open >= end || Fence.Match(lines[open]) is not { Success: true } fence)
            return null;
        var marker = fence.Groups[1].Value;
        var closing = open + 1;
        while (closing < end && !lines[closing].TrimStart().StartsWith(marker, StringComparison.Ordinal))
            closing++;
        var after = NextText(closing + 1);
        return closing < end && after < end && lines[after] == SourceClose ? after : null;
    }

    private static bool StartsBlock(string[] lines, int i, int end)
    {
        var line = lines[i];
        return Fence.IsMatch(line)
            || Heading.IsMatch(line)
            || line.TrimStart().StartsWith(">", StringComparison.Ordinal)
            || ListItem.IsMatch(line)
            || (line.TrimStart().StartsWith("|", StringComparison.Ordinal) && i + 1 < end && TableSeparator.IsMatch(lines[i + 1]));
    }

    /// <summary>Renders the list items in [start, end), nesting an item under
    /// the previous one when it is indented further.</summary>
    private static void RenderList(string[] lines, int start, int end, Options options, List<string> output)
    {
        var first = ListItem.Match(lines[start]);
        if (!first.Success)
        {
            // Indented text that follows an item's children, not an item.
            output.Add("<p>" + string.Join("\n", lines.Skip(start).Take(end - start).Select(l => Inline(l.Trim(), options))) + "</p>");
            return;
        }
        var indent = first.Groups[1].Value.Length;
        var ordered = char.IsDigit(first.Groups[2].Value[0]);
        output.Add(ordered ? "<ol>" : "<ul>");
        var i = start;
        while (i < end)
        {
            var item = ListItem.Match(lines[i]);
            var text = new List<string> { item.Success ? item.Groups[3].Value : lines[i].Trim() };
            i++;
            var childStart = i;
            while (i < end)
            {
                var next = ListItem.Match(lines[i]);
                if (next.Success && next.Groups[1].Value.Length <= indent) break;
                if (!next.Success && i == childStart)
                {
                    text.Add(lines[i].Trim());
                    childStart = ++i;
                    continue;
                }
                i++;
            }
            var body = string.Join("\n", text.Select(t => Inline(t, options)));
            if (childStart < i)
            {
                output.Add("<li>" + body);
                RenderList(lines, childStart, i, options, output);
                output.Add("</li>");
            }
            else
            {
                output.Add("<li>" + body + "</li>");
            }
        }
        output.Add(ordered ? "</ol>" : "</ul>");
    }

    private static List<string> Cells(string row)
    {
        var trimmed = row.Trim();
        if (trimmed.StartsWith("|", StringComparison.Ordinal)) trimmed = trimmed.Substring(1);
        if (trimmed.EndsWith("|", StringComparison.Ordinal) && !trimmed.EndsWith("\\|", StringComparison.Ordinal))
            trimmed = trimmed.Substring(0, trimmed.Length - 1);
        var cells = new List<string>();
        var cell = new StringBuilder();
        for (var k = 0; k < trimmed.Length; k++)
        {
            var c = trimmed[k];
            if (c == '\\' && k + 1 < trimmed.Length && IsEscapable(trimmed[k + 1]))
            {
                cell.Append(c).Append(trimmed[++k]);
                continue;
            }
            if (c == '`')
            {
                var run = RunLength(trimmed, k, '`');
                var close = FindRun(trimmed, k + run, '`', run);
                if (close >= 0)
                {
                    cell.Append(trimmed, k, close + run - k);
                    k = close + run - 1;
                    continue;
                }
                cell.Append(trimmed, k, run);
                k += run - 1;
                continue;
            }
            if (c == '|')
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
                continue;
            }
            cell.Append(c);
        }
        cells.Add(cell.ToString().Trim());
        return cells;
    }

    private static string? Alignment(string separator)
    {
        var s = separator.Trim();
        var left = s.StartsWith(":", StringComparison.Ordinal);
        var right = s.EndsWith(":", StringComparison.Ordinal);
        return left && right ? "center" : right ? "right" : null;
    }

    private static string AlignAt(List<string?> alignments, int index) =>
        index < alignments.Count && alignments[index] is { } align ? $" style=\"text-align:{align}\"" : "";

    /// <summary>Renders inline Markdown: code spans, links, strong and
    /// emphasis, and backslash escapes. Everything else is escaped text.</summary>
    internal static string Inline(string text, Options options, bool tableCell = false)
    {
        var sb = new StringBuilder(text.Length + 16);
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '\\' && i + 1 < text.Length && IsEscapable(text[i + 1]))
            {
                sb.Append(Text(text[i + 1].ToString()));
                i += 2;
                continue;
            }
            if (c == '`')
            {
                var run = RunLength(text, i, '`');
                var close = FindRun(text, i + run, '`', run);
                if (close >= 0)
                {
                    var code = text.Substring(i + run, close - i - run);
                    if (code.Length >= 2 && code[0] == ' ' && code[code.Length - 1] == ' ' && code.Trim().Length > 0)
                        code = code.Substring(1, code.Length - 2);
                    sb.Append("<code>").Append(Text(tableCell ? code.Replace("\\|", "|") : code)).Append("</code>");
                    i = close + run;
                    continue;
                }
                sb.Append(Text(text.Substring(i, run)));
                i += run;
                continue;
            }
            // The one raw HTML form the emitters write: a labelled check's anchor (#210).
            if (c == '<' && Anchor.Match(text, i) is { Success: true } anchor)
            {
                sb.Append("<a id=\"").Append(Attribute(options.AnchorPrefix + anchor.Groups[1].Value)).Append("\"></a>");
                i += anchor.Length;
                continue;
            }
            if (c == '[' && TryLink(text, i, options, tableCell, out var link, out var after))
            {
                sb.Append(link);
                i = after;
                continue;
            }
            if (c == '*' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var close = FindDelimiter(text, i + 2, "**");
                if (close > i + 2)
                {
                    sb.Append("<strong>").Append(Inline(text.Substring(i + 2, close - i - 2), options, tableCell)).Append("</strong>");
                    i = close + 2;
                    continue;
                }
            }
            if ((c == '_' || c == '*')
                && (i == 0 || !char.IsLetterOrDigit(text[i - 1]))
                && i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1]))
            {
                var close = FindDelimiter(text, i + 1, c.ToString());
                while (close > 0 && close + 1 < text.Length && char.IsLetterOrDigit(text[close + 1]))
                    close = FindDelimiter(text, close + 1, c.ToString());
                if (close > i + 1 && !char.IsWhiteSpace(text[close - 1]))
                {
                    sb.Append("<em>").Append(Inline(text.Substring(i + 1, close - i - 1), options, tableCell)).Append("</em>");
                    i = close + 1;
                    continue;
                }
            }
            sb.Append(Text(c.ToString()));
            i++;
        }
        return sb.ToString();
    }

    private static bool TryLink(string text, int start, Options options, bool tableCell, out string html, out int after)
    {
        html = "";
        after = start;
        var close = FindDelimiter(text, start + 1, "]");
        if (close < 0 || close + 1 >= text.Length || text[close + 1] != '(') return false;
        var end = ClosingParen(text, close + 2);
        if (end < 0) return false;
        var label = Inline(text.Substring(start + 1, close - start - 1), options, tableCell);
        var url = text.Substring(close + 2, end - close - 2).Trim();
        after = end + 1;
        var target = Target(url, options);
        html = target is null ? label : $"<a href=\"{Attribute(target)}\">{label}</a>";
        return true;
    }

    /// <summary>The <c>)</c> that closes a link destination opened just
    /// before <paramref name="from"/>, counting nested parentheses, or -1.</summary>
    private static int ClosingParen(string text, int from)
    {
        var depth = 0;
        for (var i = from; i < text.Length; i++)
        {
            if (text[i] == '(') depth++;
            else if (text[i] == ')' && depth-- == 0) return i;
        }
        return -1;
    }

    /// <summary>Where a link may point: the web, mail, a fragment, or the
    /// page's anchor for a relative page link. Any other scheme is dropped.</summary>
    private static string? Target(string url, Options options)
    {
        if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("#", StringComparison.Ordinal))
            return url;
        if (url.IndexOf(':') >= 0) return null;
        return options.LinkTarget(url);
    }

    /// <summary>The next <paramref name="delimiter"/> at or after
    /// <paramref name="from"/> outside a code span, or -1.</summary>
    private static int FindDelimiter(string text, int from, string delimiter)
    {
        var i = from;
        while (i < text.Length)
        {
            if (text[i] == '\\') { i += 2; continue; }
            if (text[i] == '`')
            {
                var run = RunLength(text, i, '`');
                var close = FindRun(text, i + run, '`', run);
                i = close >= 0 ? close + run : i + run;
                continue;
            }
            if (string.CompareOrdinal(text, i, delimiter, 0, delimiter.Length) == 0) return i;
            i++;
        }
        return -1;
    }

    private static int RunLength(string text, int start, char c)
    {
        var n = 0;
        while (start + n < text.Length && text[start + n] == c) n++;
        return n;
    }

    private static int FindRun(string text, int from, char c, int length)
    {
        var i = from;
        while (i < text.Length)
        {
            if (text[i] == c)
            {
                var run = RunLength(text, i, c);
                if (run == length) return i;
                i += run;
                continue;
            }
            i++;
        }
        return -1;
    }

    private static bool IsEscapable(char c) => "\\`*_{}[]()#+-.!|<>".IndexOf(c) >= 0;

    /// <summary>Escapes text for an element's content.</summary>
    internal static string Text(string text) =>
        text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    /// <summary>Escapes text for a double-quoted attribute value.</summary>
    internal static string Attribute(string text) =>
        Text(text).Replace("\"", "&quot;");
}
