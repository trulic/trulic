namespace Trulic.Compiler.Formatting;

/// <summary>
/// The complete, deliberately tiny set of formatter knobs (#217). Two options:
/// the target <see cref="LineWidth"/> the printer reflows against, and the
/// <see cref="IndentStyle"/> emitted at each indent level. Every other layout
/// decision — blank-line policy, alignment, trailing-comma break, import sort,
/// brace placement, quote style — is hardcoded.
/// </summary>
public sealed record FormattingOptions(
    int LineWidth = 100,
    IndentStyle IndentStyle = IndentStyle.Spaces4)
{
    /// <summary>The defaults applied when no <c>trulic.json</c> overrides them.</summary>
    public static readonly FormattingOptions Default = new();

    /// <summary>The literal string emitted for a single indent level.</summary>
    public string IndentUnit => IndentStyle switch
    {
        IndentStyle.Tab => "\t",
        IndentStyle.Spaces2 => "  ",
        _ => "    ",
    };
}
