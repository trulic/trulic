namespace Trulic.Lsp.Tests;

public class LspPositionConverterTests
{
    [Theory]
    [InlineData(0, 0, 1, 1)]
    [InlineData(5, 10, 6, 11)]
    [InlineData(100, 200, 101, 201)]
    public void ToTrulic_shifts_to_one_based(int lspLine, int lspChar, int expectedLine, int expectedCol)
    {
        var (line, col) = LspPositionConverter.ToTrulic(lspLine, lspChar);
        Assert.Equal(expectedLine, line);
        Assert.Equal(expectedCol, col);
    }

    [Theory]
    [InlineData(1, 1, 0, 0)]
    [InlineData(6, 11, 5, 10)]
    [InlineData(101, 201, 100, 200)]
    public void ToLsp_shifts_to_zero_based(int trulicLine, int trulicCol, int expectedLine, int expectedChar)
    {
        var (line, character) = LspPositionConverter.ToLsp(trulicLine, trulicCol);
        Assert.Equal(expectedLine, line);
        Assert.Equal(expectedChar, character);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(5, 10)]
    [InlineData(42, 99)]
    public void ToTrulic_then_ToLsp_round_trips(int lspLine, int lspChar)
    {
        var (trulicLine, trulicCol) = LspPositionConverter.ToTrulic(lspLine, lspChar);
        var (roundTripLine, roundTripChar) = LspPositionConverter.ToLsp(trulicLine, trulicCol);
        Assert.Equal(lspLine, roundTripLine);
        Assert.Equal(lspChar, roundTripChar);
    }
}
