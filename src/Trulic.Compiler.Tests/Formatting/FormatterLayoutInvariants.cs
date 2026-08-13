using System.Text;
using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// The layout rules a tree comparison cannot see. A format → re-parse → compare
/// gate ignores every break, indent, blank line and trailing comma by
/// construction, so a generated grid needs a second side that reads the TEXT.
/// <para>
/// No rule asks the printer. The independent sides are the options, the
/// delimiters the output itself carries, and the width the caller set. An
/// earlier revision read "can this line break?" off a second render, which
/// takes both sides of the comparison from the subject: a printer that loses a
/// break point loses it in both renders and the rule accepts the regression.
/// </para>
/// <para>
/// SCOPE. The width rule is not a general width invariant, and this class does
/// not claim one. It fires only where the TEXT shows a break opportunity, and
/// that test is coarser than the printer's own choices. Measured: over the
/// comparison-inverse grid it names nothing at width 100 and nothing at width
/// 40, because no cell exceeds either. At widths 24, 20 and 16 it names lines
/// the printer will not break — a parenthesized operand and a subject tuple.
/// Over the formatter's snapshot corpus and over <c>examples/</c> it names 3
/// lines at width 100, and at width 40 it also names prose lines of a
/// <c>rationale</c> block. Read a width fault as a question, not a verdict,
/// outside the two renderings the grid measures.
/// </para>
/// <para>
/// SCOPE of the trailing-comma rule, measured over the same two corpora: real
/// sources hold a broken parameter list, which takes no trailing comma, and a
/// <c>rationale</c> block, which holds prose and not entries. Both are excluded
/// below.
/// </para>
/// </summary>
internal static class FormatterLayoutInvariants
{
    /// <summary>
    /// Every rule <paramref name="rendered"/> breaks, named. An empty answer
    /// means the layout holds. The source is deliberately not a parameter: no
    /// rule may re-render it to learn what the printer would have done.
    /// </summary>
    public static List<string> Faults(string rendered, FormattingOptions options)
    {
        var faults = new List<string>();

        if (!rendered.EndsWith('\n') || rendered.EndsWith("\n\n", StringComparison.Ordinal))
            faults.Add("the output does not end in exactly one newline");

        var lines = rendered.Split('\n');
        var body = lines[..^1];
        if (body.Length == 0)
            return ["the output is empty"];

        var depth = new int[body.Length];
        for (var i = 0; i < body.Length; i++)
        {
            var line = body[i];

            if (line.Length != line.TrimEnd().Length)
                faults.Add($"line {i + 1} ends in whitespace: `{line}`");

            if (line.Length > options.LineWidth && CanBreak(line))
                faults.Add($"line {i + 1} is {line.Length} long and the width is {options.LineWidth}");

            var indent = line.Length - line.TrimStart(' ', '\t').Length;
            depth[i] = indent / options.IndentUnit.Length;
            if (!string.Equals(line[..indent], Repeat(options.IndentUnit, depth[i]), StringComparison.Ordinal))
                faults.Add($"line {i + 1} is not indented in whole `{options.IndentStyle}` units");
        }

        var pairs = Pairs(body);
        BlankLineFaults(body, faults);
        DepthFaults(body, depth, pairs, faults);
        TrailingCommaFaults(body, depth, pairs, faults);

        var again = Formatter.FormatOrThrow(rendered, options);
        if (!string.Equals(again, rendered, StringComparison.Ordinal))
            faults.Add("the format is not idempotent; a second pass gives:\n" + again);

        return faults;
    }

    private static string Repeat(string unit, int count)
    {
        var sb = new StringBuilder(unit.Length * count);
        for (var i = 0; i < count; i++)
            sb.Append(unit);
        return sb.ToString();
    }

    /// <summary>
    /// Whether the grammar allows a break inside <paramref name="line"/>: a
    /// comma that is not the last character, or a delimiter pair opened and
    /// closed on the line with content between. The answer comes from the TEXT
    /// and never from the printer. Re-rendering to ask "would you break this?"
    /// takes both sides of the comparison from the subject, so a printer that
    /// loses a break point loses it in both renders and excuses itself.
    /// </summary>
    private static bool CanBreak(string line)
    {
        var text = line.Trim();
        var open = new Stack<int>();
        var inString = false;

        for (var c = 0; c < text.Length; c++)
        {
            var ch = text[c];
            if (inString)
            {
                if (ch == '\\') c++;
                else if (ch == '"') inString = false;
                continue;
            }
            if (ch == '#' || (ch == '/' && c + 1 < text.Length && text[c + 1] == '/')) break;
            if (ch == '"') { inString = true; continue; }
            if (ch is '{' or '(' or '[') { open.Push(c); continue; }
            if (ch is '}' or ')' or ']')
            {
                if (open.Count > 0 && c - open.Pop() > 1) return true;
                continue;
            }
            if (ch == ',' && c < text.Length - 1) return true;
        }
        return false;
    }

    /// <summary>One delimiter pair the output carries. <c>Close</c> is
    /// <c>-1</c> when nothing closed it.</summary>
    private sealed record Pair(char Kind, int Open, int Close);

    /// <summary>Every delimiter pair, in the order the openers appear. Text
    /// inside a string literal or a comment is not scanned.</summary>
    private static List<Pair> Pairs(string[] body)
    {
        var pairs = new List<Pair>();
        var open = new Stack<(char Closer, int Slot)>();
        var inString = false;

        for (var i = 0; i < body.Length; i++)
        {
            var line = body[i];
            for (var c = 0; c < line.Length; c++)
            {
                var ch = line[c];
                if (inString)
                {
                    if (ch == '\\') c++;
                    else if (ch == '"') inString = false;
                    continue;
                }
                if (ch == '#' || (ch == '/' && c + 1 < line.Length && line[c + 1] == '/')) break;
                if (ch == '"') { inString = true; continue; }

                if (ch is '{' or '(' or '[')
                {
                    pairs.Add(new Pair(ch, i, -1));
                    open.Push((ch == '{' ? '}' : ch == '(' ? ')' : ']', pairs.Count - 1));
                    continue;
                }
                if (ch is not ('}' or ')' or ']') || open.Count == 0)
                    continue;

                var (closer, slot) = open.Pop();
                if (closer == ch)
                    pairs[slot] = pairs[slot] with { Close = i };
            }
        }
        return pairs;
    }

    /// <summary>A blank line separates two items, so it never opens the output
    /// and never follows another blank line. A blank line at the END needs no
    /// clause: it makes the render close in two newlines, which the rule above
    /// names.</summary>
    private static void BlankLineFaults(string[] body, List<string> faults)
    {
        if (body[0].Length == 0)
            faults.Add("the output opens with a blank line");

        for (var i = 1; i < body.Length; i++)
        {
            if (body[i].Length == 0 && body[i - 1].Length == 0)
                faults.Add($"line {i + 1} is the second blank line in a row");
        }
    }

    /// <summary>
    /// Indent depth against the nesting the text carries, as an EQUALITY. A
    /// delimiter pair that spans lines puts its closer back at the opener's
    /// depth, and every line it owns exactly one level deeper.
    /// <para>
    /// A declaration's specification block is a hanging indent with no
    /// delimiter, so the text holds no exact number for the lines no pair owns.
    /// Those are bounded instead: each one opens at most one level below the
    /// one before it, and the first and the last sit at depth 0.
    /// </para>
    /// </summary>
    private static void DepthFaults(string[] body, int[] depth, List<Pair> pairs, List<string> faults)
    {
        var spanning = pairs.Where(p => p.Close > p.Open).ToList();
        var previousUnowned = -1;

        for (var i = 0; i < body.Length; i++)
        {
            if (body[i].Length == 0)
                continue;

            foreach (var p in spanning.Where(p => p.Close == i))
            {
                if (depth[i] != depth[p.Open])
                {
                    faults.Add($"line {i + 1} closes the `{p.Kind}` opened on line {p.Open + 1} at "
                        + $"depth {depth[i]}, not at depth {depth[p.Open]}");
                }
            }

            var owner = spanning
                .Where(p => p.Open < i && i < p.Close)
                .OrderByDescending(p => p.Open)
                .FirstOrDefault();

            if (owner is not null)
            {
                if (depth[i] != depth[owner.Open] + 1)
                {
                    faults.Add($"line {i + 1} sits in the `{owner.Kind}` opened on line "
                        + $"{owner.Open + 1} at depth {depth[i]}, not at depth {depth[owner.Open] + 1}");
                }
                continue;
            }

            if (previousUnowned < 0 && depth[i] != 0)
                faults.Add($"line {i + 1} is the first line and is not at depth 0");
            else if (previousUnowned >= 0 && depth[i] > depth[previousUnowned] + 1)
                faults.Add($"line {i + 1} opens {depth[i] - depth[previousUnowned]} levels at once");
            previousUnowned = i;
        }

        if (previousUnowned >= 0 && depth[previousUnowned] != 0)
            faults.Add($"line {previousUnowned + 1} is the last line and is not at depth 0");
    }

    /// <summary>
    /// The trailing comma a break adds. The parser reads that comma as the
    /// author's request to break, so a printer that stops writing it changes
    /// the program a re-format produces. The tree comparison cannot see it: the
    /// grid drops the flag, because the SOURCE and the output disagree on it by
    /// design.
    /// <para>
    /// The rule holds the entries of one broken pair to each other. A comma at
    /// the pair's own level means the pair separates entries with commas, and
    /// then its LAST entry must carry one too. A pair with no comma at its own
    /// level — a <c>match</c> arm block, a statement body — is left alone.
    /// </para>
    /// <para>
    /// Two exclusions, both measured on real sources. A broken parameter list
    /// takes no trailing comma. A <c>rationale</c> block holds prose, and a
    /// sentence may end in a comma.
    /// </para>
    /// </summary>
    private static void TrailingCommaFaults(
        string[] body, int[] depth, List<Pair> pairs, List<string> faults)
    {
        foreach (var pair in pairs.Where(p => p.Close > p.Open && p.Kind is '{' or '['))
        {
            if (pair.Kind == '{' && body[pair.Open].TrimEnd().EndsWith("rationale {", StringComparison.Ordinal))
                continue;

            var entries = new List<int>();
            for (var i = pair.Open + 1; i < pair.Close; i++)
            {
                if (body[i].Length != 0 && depth[i] == depth[pair.Open] + 1)
                    entries.Add(i);
            }
            if (entries.Count == 0)
                continue;

            var ends = entries.Select(i => body[i].TrimEnd().EndsWith(',')).ToList();
            if (ends.Any(e => e) && !ends[^1])
            {
                faults.Add($"the `{pair.Kind}` opened on line {pair.Open + 1} separates entries with "
                    + $"commas, and line {entries[^1] + 1} is its last entry without one");
            }
        }
    }
}
