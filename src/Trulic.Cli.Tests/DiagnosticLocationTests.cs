using System.IO;
using Trulic.Cli;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;
using Xunit;

namespace Trulic.Cli.Tests;

/// <summary>
/// Where a rendered diagnostic says it points. One decision serves the two
/// console renderers and the abort artifact's diagnostic lines, so a
/// diagnostic that carries no position cannot be given one by whichever
/// surface renders it. `(0,0)` is the shape that mattered: it names a place
/// no file has, and
/// <see cref="Trulic.Compiler.Diagnostics.DiagnosticRenderer"/> already reads
/// a line at or below zero as "unknown location".
/// </summary>
public sealed class DiagnosticLocationTests
{
    private static Diagnostic At(int line, int column) =>
        new("TRULIC4001", "JSON parse error", DiagnosticSeverity.Error, new SourceLocation(line, column));

    [Theory]
    [InlineData(7, 14, "trulic.json", " trulic.json(7,14)")]
    [InlineData(7, 14, null, " (7,14)")]
    // An unknown location names the file it belongs to and no position.
    [InlineData(0, 0, "trulic.json", " trulic.json")]
    // With neither a file nor a position there is nothing to say.
    [InlineData(0, 0, null, "")]
    // A negative line is the same claim as zero.
    [InlineData(-1, 3, null, "")]
    public void Location_NamesAPositionOnlyWhenTheDiagnosticCarriesOne(
        int line, int column, string? sourceFile, string expected)
    {
        Assert.Equal(expected, DiagnosticOutput.Location(At(line, column), sourceFile));
    }

    [Fact]
    public void PlainRenderer_OmitsAnUnknownPosition()
    {
        // The rendered line, not only the segment: the plain renderer is what
        // `--format json` runs writes to standard error.
        var writer = new StringWriter();
        DiagnosticOutput.WriteDiagnosticLinePlain(At(0, 0), "trulic.json", writer);

        Assert.Equal("  ERR TRULIC4001 trulic.json: JSON parse error", writer.ToString().TrimEnd());
    }

    [Fact]
    public void PlainRenderer_KeepsAKnownPosition()
    {
        var writer = new StringWriter();
        DiagnosticOutput.WriteDiagnosticLinePlain(At(7, 14), "trulic.json", writer);

        Assert.Equal("  ERR TRULIC4001 trulic.json(7,14): JSON parse error", writer.ToString().TrimEnd());
    }
}
