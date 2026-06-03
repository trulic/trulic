using Spectre.Console;

namespace Trulic.Cli.Output;

/// <summary>
/// Centralized output-mode handling for the CLI (#325).
/// <para>
/// Spectre.Console renders rich markup and box-drawing tables assuming an
/// interactive terminal. When stdout is not a TTY — a pipe, a redirect, or a
/// CI log — Spectre has no detectable terminal width and collapses output to
/// the overflow ellipsis (<c>…</c>) or nothing at all, hiding the diagnostics
/// that explain *why* a command failed.
/// </para>
/// <para>
/// This helper detects the non-interactive case (or an explicit
/// <c>--plain</c>) and (a) reconfigures the ambient <see cref="AnsiConsole"/>
/// so markup/color are stripped and a wide profile prevents truncation, and
/// (b) renders summaries as plain <c>Label: Value</c> lines instead of tables.
/// Interactive TTY rendering is left untouched.
/// </para>
/// </summary>
internal static class CliOutput
{
    // Redirected stdout exposes no terminal width, so Spectre falls back to a
    // zero/narrow profile and collapses grids (help text, parse errors) to the
    // overflow ellipsis. Pin a generously wide profile so they render in full;
    // 200 comfortably fits diagnostics and help without the runaway trailing
    // whitespace a multi-thousand-column profile would pad onto every line.
    private const int PlainProfileWidth = 200;

    /// <summary>
    /// A single row of a summary block: a label, its value, and an optional
    /// Spectre color name applied to the label in rich (TTY) rendering only.
    /// </summary>
    public readonly record struct SummaryRow(string Label, string Value, string? Color = null);

    /// <summary>
    /// Resolves whether output should fall back to plain text, given the
    /// <c>--plain</c> flag plus the ambient stdout redirection and
    /// <c>NO_COLOR</c> state. Pure overload, kept internal for exhaustive
    /// testing of the decision table.
    /// <para>
    /// <c>NO_COLOR</c> follows the standard (https://no-color.org/): its mere
    /// presence disables color regardless of value, so an empty string still
    /// counts. <paramref name="noColor"/> is null only when the variable is
    /// unset.
    /// </para>
    /// </summary>
    internal static bool IsPlain(bool plainFlag, bool outputRedirected, string? noColor) =>
        plainFlag
        || outputRedirected
        || noColor is not null;

    /// <summary>
    /// Resolves plain mode from the <c>--plain</c> flag and the current
    /// process environment: stdout redirection or a set <c>NO_COLOR</c>
    /// variable both force plain text, matching the rustc heuristic already
    /// used for parse-diagnostic snippets.
    /// </summary>
    public static bool IsPlain(bool plainFlag) =>
        IsPlain(plainFlag, Console.IsOutputRedirected, Environment.GetEnvironmentVariable("NO_COLOR"));

    /// <summary>
    /// Reconfigures the ambient <see cref="AnsiConsole"/> for plain output:
    /// no ANSI, no color, non-interactive, written to stdout, with a wide
    /// profile so nothing truncates. A no-op in rich mode, leaving the default
    /// terminal console (colors, tables) in place.
    /// </summary>
    public static void Configure(bool plain)
    {
        if (!plain)
            return;

        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.No,
            ColorSystem = ColorSystemSupport.NoColors,
            Interactive = InteractionSupport.No,
            Out = new AnsiConsoleOutput(Console.Out),
        });
        console.Profile.Width = PlainProfileWidth;
        AnsiConsole.Console = console;
    }

    /// <summary>
    /// Writes a two-column summary. In plain mode each row is a borderless
    /// <c>Label: Value</c> line (no markup, no box-drawing, no ellipsis); in
    /// rich mode it is a rounded-border <see cref="Table"/> with the label
    /// optionally colored.
    /// </summary>
    public static void WriteSummary(
        IAnsiConsole console,
        bool plain,
        string labelHeader,
        string valueHeader,
        IReadOnlyList<SummaryRow> rows)
    {
        ArgumentNullException.ThrowIfNull(console);
        ArgumentNullException.ThrowIfNull(rows);

        if (plain)
        {
            // WriteLine writes raw text — no markup parsing — so labels and
            // values appear verbatim regardless of any '[' they contain.
            foreach (var row in rows)
                console.WriteLine($"{row.Label}: {row.Value}");
            return;
        }

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn(labelHeader);
        table.AddColumn(new TableColumn(valueHeader).RightAligned());
        foreach (var row in rows)
        {
            var label = row.Color is null
                ? Markup.Escape(row.Label)
                : $"[{row.Color}]{Markup.Escape(row.Label)}[/]";
            table.AddRow(label, Markup.Escape(row.Value));
        }
        console.Write(table);
    }
}
