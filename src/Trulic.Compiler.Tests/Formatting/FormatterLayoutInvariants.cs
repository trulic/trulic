using System.Text;
using Trulic.Compiler.Formatting;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// The layout rules a tree comparison cannot see. A format → re-parse → compare
/// gate ignores every break, indent and blank line by construction, so a
/// generated grid needs a second side that reads the TEXT.
/// <para>
/// Each rule is DERIVED from the output and from the options, so no expected
/// string is stored. The subject is the printer; the independent side is the
/// printer's own maximally broken render, the option's indent unit, and the
/// delimiters the output itself carries.
/// </para>
/// </summary>
internal static class FormatterLayoutInvariants
{
    /// <summary>
    /// Every rule <paramref name="rendered"/> breaks, named. An empty answer
    /// means the layout holds. <paramref name="source"/> is re-formatted twice:
    /// once at the narrowest width, to learn which text the printer cannot
    /// break, and once over its own output, for idempotence.
    /// </summary>
    public static List<string> Faults(string source, string rendered, FormattingOptions options)
    {
        var faults = new List<string>();

        if (!rendered.EndsWith('\n') || rendered.EndsWith("\n\n", StringComparison.Ordinal))
        {
            faults.Add("the output does not end in exactly one newline");
        }

        var lines = rendered.Split('\n');
        var body = lines[..^1];
        if (body.Length == 0)
            return ["the output is empty"];

        var depths = new int[body.Length];
        for (var i = 0; i < body.Length; i++)
        {
            var line = body[i];

            if (line.Length != line.TrimEnd().Length)
                faults.Add($"line {i + 1} ends in whitespace: `{line}`");

            var indent = line.Length - line.TrimStart(' ', '\t').Length;
            depths[i] = indent / options.IndentUnit.Length;
            var expected = Repeat(options.IndentUnit, depths[i]);
            if (!string.Equals(line[..indent], expected, StringComparison.Ordinal))
                faults.Add($"line {i + 1} is not indented in whole `{options.IndentStyle}` units");
        }

        BlankLineFaults(body, faults);
        DepthFaults(body, depths, faults);
        WidthFaults(source, body, options, faults);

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

    /// <summary>A blank line separates two items, so it never opens or closes
    /// the output and never follows another blank line.</summary>
    private static void BlankLineFaults(string[] body, List<string> faults)
    {
        if (body[0].Length == 0)
            faults.Add("the output opens with a blank line");
        if (body[^1].Length == 0)
            faults.Add("the output closes with a blank line");

        for (var i = 1; i < body.Length; i++)
        {
            if (body[i].Length == 0 && body[i - 1].Length == 0)
                faults.Add($"line {i + 1} is the second blank line in a row");
        }
    }

    /// <summary>
    /// Indent depth against the nesting the text carries. A delimiter pair that
    /// spans lines puts its closer back at the opener's depth, and every line
    /// between them deeper than both.
    /// </summary>
    private static void DepthFaults(string[] body, int[] depths, List<string> faults)
    {
        var open = new Stack<(char Closer, int Line)>();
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
                if (ch == '#') break;
                if (ch == '"') { inString = true; continue; }

                if (ch is '{' or '(' or '[')
                {
                    open.Push((ch == '{' ? '}' : ch == '(' ? ')' : ']', i));
                    continue;
                }
                if (ch is not ('}' or ')' or ']'))
                    continue;

                if (open.Count == 0)
                {
                    faults.Add($"line {i + 1} closes a `{ch}` that nothing opened");
                    continue;
                }

                var (closer, opener) = open.Pop();
                if (closer != ch)
                {
                    faults.Add($"line {i + 1} closes a `{ch}` where a `{closer}` was open");
                    continue;
                }
                if (opener == i)
                    continue;

                if (depths[i] != depths[opener])
                {
                    faults.Add($"line {i + 1} closes the `{ch}` opened on line {opener + 1} at "
                        + $"depth {depths[i]}, not at depth {depths[opener]}");
                }
                for (var inner = opener + 1; inner < i; inner++)
                {
                    if (body[inner].Length != 0 && depths[inner] <= depths[opener])
                    {
                        faults.Add($"line {inner + 1} sits inside the `{ch}` opened on line "
                            + $"{opener + 1} and is not indented under it");
                    }
                }
            }
        }

        if (open.Count > 0)
            faults.Add($"{open.Count} delimiter(s) are still open at the end of the output");
    }

    /// <summary>
    /// The width bound. A line may pass the width only when the printer cannot
    /// break it. The narrowest render answers that: it breaks at every place
    /// there is, so its own lines are exactly the text that has no break.
    /// </summary>
    private static void WidthFaults(
        string source, string[] body, FormattingOptions options, List<string> faults)
    {
        var over = body.Where(line => line.Length > options.LineWidth).ToList();
        if (over.Count == 0)
            return;

        var atoms = Formatter.FormatOrThrow(source, options with { LineWidth = 1 })
            .Split('\n')
            .Select(line => line.Trim())
            .ToHashSet(StringComparer.Ordinal);

        foreach (var line in over)
        {
            if (!atoms.Contains(line.Trim()))
                faults.Add($"`{line.Trim()}` passes the width of {options.LineWidth} and can break");
        }
    }
}
