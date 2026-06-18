using System.Globalization;
using System.Text;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// Golden-file tests that pin the lexer's entire token stream — kind, lexeme,
/// and 1-based start/end span of every token — for representative fixtures.
/// <para>
/// The mutation baseline (run #32) found <c>Lexer.cs</c> at 83/83 surviving
/// mutants: tokens were produced but their kind, value, and position were never
/// asserted, so any mutation to the scanner went undetected. Dumping the whole
/// stream means a wrong kind, a dropped/extra character in a lexeme, or an
/// off-by-one span fails this golden.
/// </para>
/// <para>Refresh after an intentional lexer change with <c>UPDATE_GOLDENS=1</c>.</para>
/// </summary>
public class TokenStreamGoldenTests
{
    private static readonly string FixturesDir =
        Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "Syntax", "Snapshots");

    [Theory]
    [InlineData("language-tour")]
    [InlineData("expressions")]
    public void TokenStream_MatchesGolden(string fixture)
    {
        // Normalize to LF so the golden is platform-independent: the
        // RationaleText token captures source verbatim, and the lexer counts
        // columns over raw characters, so a CRLF checkout would otherwise leak
        // \r into token values and shift spans relative to an LF checkout.
        var source = File.ReadAllText(Path.Combine(FixturesDir, fixture + ".trulic"))
            .Replace("\r\n", "\n", StringComparison.Ordinal);
        var result = Lexer.Tokenize(source);

        Assert.True(result.Diagnostics.Count == 0,
            "Lexer fixture produced diagnostics:\n" +
            string.Join("\n", result.Diagnostics.Select(d => $"  {d.Code}: {d.Message}")));

        var dump = Render(result.Tokens);
        GoldenFile.AssertMatches(
            Path.Combine(FixturesDir, fixture + ".tokens"),
            dump,
            $"Token stream drift for fixture '{fixture}'.");
    }

    private static string Render(IReadOnlyList<Token> tokens)
    {
        var sb = new StringBuilder();
        foreach (var t in tokens)
        {
            var span = string.Create(CultureInfo.InvariantCulture,
                $"{t.Line}:{t.Column}-{t.EndLine}:{t.EndColumn}");
            sb.Append(t.Kind.ToString().PadRight(16))
              .Append(' ').Append(Quote(t.Value))
              .Append(" @ ").Append(span)
              .Append('\n');
        }
        return sb.ToString();
    }

    private static string Quote(string s)
    {
        var escaped = s
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\r", "\\r", StringComparison.Ordinal)
            .Replace("\t", "\\t", StringComparison.Ordinal);
        return $"\"{escaped}\"";
    }
}
