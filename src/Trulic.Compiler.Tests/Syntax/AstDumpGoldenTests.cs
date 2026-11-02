using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// Golden-file tests that pin the full parsed AST — every node kind, field
/// value, and source span — for representative fixtures, via <see cref="AstDump"/>.
/// <para>
/// The mutation baseline (run #32) found <c>Parser.Declarations.cs</c> at 267
/// surviving mutants and <c>Parser.Expressions.cs</c> at 72, almost all with
/// full coverage: the parser ran, but tests only asserted "no diagnostics", so
/// a mutation that built the wrong node, dropped a field, or mis-set a span
/// survived. Dumping the whole tree turns each of those into a golden diff.
/// </para>
/// <para>Refresh after an intentional parser change with <c>UPDATE_GOLDENS=1</c>.</para>
/// </summary>
public class AstDumpGoldenTests
{
    private static readonly string FixturesDir =
        Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "Syntax", "Snapshots");

    [Theory]
    [InlineData("language-tour")]
    [InlineData("expressions")]
    [InlineData("compound-comparison-row")]
    // A union's own transitions block, every member form (#744).
    [InlineData("union-transitions")]
    // NFD identifiers: every AST name must be the canonical NFC value (#579).
    [InlineData("unicode-identifiers")]
    // `private` on every kind that takes it, with its span (#1247).
    [InlineData("private-modifier")]
    public void Ast_MatchesGolden(string fixture)
    {
        // Normalize to LF so spans and verbatim-captured text (e.g. rationale
        // bodies) don't depend on the checkout's line endings.
        var source = File.ReadAllText(Path.Combine(FixturesDir, fixture + ".trulic"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        var (module, diagnostics) = TrulicParser.TryParse(source);

        Assert.True(diagnostics.Count == 0,
            "Parser fixture produced diagnostics:\n" +
            string.Join("\n", diagnostics.Select(d => $"  {d.Code}: {d.Message}")));
        Assert.NotNull(module);

        var dump = AstDump.Render(module!);
        GoldenFile.AssertMatches(
            Path.Combine(FixturesDir, fixture + ".ast"),
            dump,
            $"AST drift for fixture '{fixture}'.");
    }
}
