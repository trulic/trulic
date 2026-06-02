using System.Text;

namespace Trulic.Compiler.Diagnostics;

/// <summary>
/// Renders diagnostics in rustc style: severity header, file location,
/// source snippet with caret, optional label and trailing help suggestion (#263).
/// <para>
/// Layout:
/// <code>
/// error[TRULIC1001]: expected `;` after expression
///   --> Pay.trulic:12:18
///    |
/// 12 |   return a + b
///    |              ^ expected `;` here
///    |
/// help: add a semicolon
/// </code>
/// </para>
/// <para>
/// Rendering rules: tabs expand to 4 spaces (carets stay aligned); lines longer
/// than <see cref="SnippetWidth"/> visible columns are windowed around the caret
/// with <c>...</c> markers; color is plain ANSI, opt-in via the <c>color</c>
/// parameter — TTY detection and <c>NO_COLOR</c> are the caller's concern.
/// </para>
/// </summary>
public static class DiagnosticRenderer
{
    /// <summary>Maximum visible columns of source rendered per snippet line.</summary>
    private const int SnippetWidth = 80;

    /// <summary>Number of spaces a tab character expands to in rendered snippets.</summary>
    private const int TabWidth = 4;

    private const string Reset = "\u001b[0m";
    private const string Bold = "\u001b[1m";
    private const string Red = "\u001b[31m";
    private const string Yellow = "\u001b[33m";
    private const string Blue = "\u001b[34m";
    private const string Cyan = "\u001b[36m";

    /// <summary>Renders a single diagnostic against its source text.</summary>
    public static string Render(
        Diagnostic diagnostic, string source, string? filePath = null, bool color = false)
    {
        if (diagnostic == null) throw new ArgumentNullException(nameof(diagnostic));
        source ??= string.Empty;

        var sb = new StringBuilder();
        var severityColor = SeverityColor(diagnostic.Severity);

        // --- Header: error[TRULIC1001]: message
        var severityText = SeverityText(diagnostic.Severity);
        if (color)
            sb.Append(Bold).Append(severityColor);
        sb.Append(severityText).Append('[').Append(diagnostic.Code).Append(']');
        if (color)
            sb.Append(Reset).Append(Bold);
        sb.Append(": ").Append(diagnostic.Message);
        if (color)
            sb.Append(Reset);

        var line = diagnostic.Location.Line;
        var column = diagnostic.Location.Column;

        // Unknown location: header only.
        if (line <= 0)
            return sb.ToString();

        // --- Location line: --> file:line:col
        sb.Append('\n');
        sb.Append("  --> ");
        if (!string.IsNullOrEmpty(filePath))
            sb.Append(filePath).Append(':');
        sb.Append(line).Append(':').Append(Math.Max(column, 1));

        // --- Snippet
        var sourceLine = GetLine(source, line);
        if (sourceLine == null)
            return sb.ToString();

        var gutter = line.ToString();
        var pad = new string(' ', gutter.Length);

        // Expand tabs and compute the caret's visible column.
        var (renderedLine, visibleCaretCol) = ExpandTabs(sourceLine, Math.Max(column, 1));

        // Clamp the caret to one past the end of the line (EOF-style errors).
        if (visibleCaretCol > renderedLine.Length + 1)
            visibleCaretCol = renderedLine.Length + 1;

        var caretWidth = Math.Max(diagnostic.Length, 1);

        // Window long lines around the caret.
        var (windowedLine, windowedCaretCol) = WindowLine(renderedLine, visibleCaretCol);

        sb.Append('\n').Append(pad).Append(" |");
        sb.Append('\n').Append(gutter).Append(" | ").Append(windowedLine);
        sb.Append('\n').Append(pad).Append(" | ");
        sb.Append(new string(' ', windowedCaretCol - 1));
        if (color)
            sb.Append(Bold).Append(severityColor);
        sb.Append(new string('^', Math.Min(caretWidth, Math.Max(windowedLine.Length - windowedCaretCol + 2, 1))));
        if (!string.IsNullOrEmpty(diagnostic.Label))
            sb.Append(' ').Append(diagnostic.Label);
        if (color)
            sb.Append(Reset);

        // --- Help
        if (!string.IsNullOrEmpty(diagnostic.Help))
        {
            sb.Append('\n').Append(pad).Append(" |");
            sb.Append('\n');
            if (color)
                sb.Append(Bold).Append(Cyan);
            sb.Append("help");
            if (color)
                sb.Append(Reset).Append(Bold);
            sb.Append(": ").Append(diagnostic.Help);
            if (color)
                sb.Append(Reset);
        }

        return sb.ToString();
    }

    /// <summary>Renders a list of diagnostics, separated by blank lines.</summary>
    public static string RenderAll(
        IReadOnlyList<Diagnostic> diagnostics, string source, string? filePath = null, bool color = false)
    {
        if (diagnostics == null) throw new ArgumentNullException(nameof(diagnostics));
        if (diagnostics.Count == 0)
            return string.Empty;

        var sb = new StringBuilder();
        for (int i = 0; i < diagnostics.Count; i++)
        {
            if (i > 0)
                sb.Append("\n\n");
            sb.Append(Render(diagnostics[i], source, filePath, color));
        }
        return sb.ToString();
    }

    private static string SeverityText(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Error => "error",
        DiagnosticSeverity.Warning => "warning",
        _ => "note",
    };

    private static string SeverityColor(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Error => Red,
        DiagnosticSeverity.Warning => Yellow,
        _ => Blue,
    };

    /// <summary>
    /// Extracts a single 1-based line from the source, without its terminator.
    /// Returns null when the line does not exist.
    /// </summary>
    private static string? GetLine(string source, int line)
    {
        if (source.Length == 0)
            return null;

        int current = 1;
        int start = 0;
        for (int i = 0; ; i++)
        {
            var atEnd = i == source.Length;
            // A line ends at LF, at a lone CR (the lexer counts both as
            // newlines), or at the end of the source.
            var atLf = !atEnd && source[i] == '\n';
            var atLoneCr = !atEnd && source[i] == '\r'
                && (i + 1 == source.Length || source[i + 1] != '\n');
            if (!atEnd && !atLf && !atLoneCr)
                continue;

            if (current == line)
            {
                var end = i;
                // Strip the CR of a CRLF terminator.
                if (atLf && end > start && source[end - 1] == '\r')
                    end--;
                return source.Substring(start, end - start);
            }
            if (atEnd)
                return null;
            current++;
            start = i + 1;
        }
    }

    /// <summary>
    /// Expands tabs to <see cref="TabWidth"/> spaces and maps a 1-based source
    /// column (where a tab counts as one column) to its visible column in the
    /// expanded text.
    /// </summary>
    private static (string Expanded, int VisibleColumn) ExpandTabs(string line, int column)
    {
        if (line.IndexOf('\t') < 0)
            return (line, column);

        var sb = new StringBuilder(line.Length + 8);
        int visibleColumn = column;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '\t')
            {
                sb.Append(' ', TabWidth);
                // Each tab before the caret pushes it right by TabWidth-1 extra columns.
                if (i < column - 1)
                    visibleColumn += TabWidth - 1;
            }
            else
            {
                sb.Append(line[i]);
            }
        }
        return (sb.ToString(), visibleColumn);
    }

    /// <summary>
    /// Windows a long line around the caret so the rendered snippet stays within
    /// <see cref="SnippetWidth"/> visible columns. Returns the (possibly trimmed)
    /// line with <c>...</c> markers and the caret's column within it.
    /// </summary>
    private static (string Line, int CaretColumn) WindowLine(string line, int caretColumn)
    {
        if (line.Length <= SnippetWidth)
            return (line, caretColumn);

        const string marker = "...";

        // Keep the caret roughly centered in the window.
        var windowStart = Math.Max(0, caretColumn - 1 - SnippetWidth / 2);
        var windowEnd = Math.Min(line.Length, windowStart + SnippetWidth);
        // Pull the window back if it ran past the end.
        windowStart = Math.Max(0, windowEnd - SnippetWidth);

        var visible = line.Substring(windowStart, windowEnd - windowStart);
        var prefix = windowStart > 0 ? marker : string.Empty;
        var suffix = windowEnd < line.Length ? marker : string.Empty;

        var windowed = prefix + visible + suffix;
        var newCaret = caretColumn - windowStart + prefix.Length;

        // Clamp defensively — the caret must land inside the windowed text.
        newCaret = Math.Max(1, Math.Min(newCaret, windowed.Length + 1));
        return (windowed, newCaret);
    }
}
