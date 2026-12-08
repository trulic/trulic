namespace Trulic.Lsp;

public static class LspPositionConverter
{
    public static (int Line, int Column) ToTrulic(int lspLine, int lspCharacter) =>
        (lspLine + 1, lspCharacter + 1);

    public static (int Line, int Character) ToLsp(int trulicLine, int trulicColumn) =>
        (trulicLine - 1, trulicColumn - 1);
}
