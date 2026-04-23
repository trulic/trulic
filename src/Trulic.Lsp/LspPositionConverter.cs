namespace Trulic.Lsp;

/// <summary>
/// Converts between LSP coordinates (0-based line and character) and
/// Trulic coordinates (1-based line and column).
/// </summary>
public static class LspPositionConverter
{
    public static (int Line, int Column) ToTrulic(int lspLine, int lspCharacter) =>
        (lspLine + 1, lspCharacter + 1);

    public static (int Line, int Character) ToLsp(int trulicLine, int trulicColumn) =>
        (trulicLine - 1, trulicColumn - 1);
}
