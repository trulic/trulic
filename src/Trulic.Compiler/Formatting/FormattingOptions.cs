namespace Trulic.Compiler.Formatting;

public sealed record FormattingOptions(
    int LineWidth = 100,
    IndentStyle IndentStyle = IndentStyle.Spaces4)
{
    public static readonly FormattingOptions Default = new();

    public string IndentUnit => IndentStyle switch
    {
        IndentStyle.Tab => "\t",
        IndentStyle.Spaces2 => "  ",
        _ => "    ",
    };
}
