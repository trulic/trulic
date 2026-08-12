using System.IO;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Formatting;

/// <summary>
/// The formatter's snapshot corpus: every <c>*.input.trulic</c> under
/// <c>Formatting/Snapshots/</c>, plus the parse of each one. Three gates read
/// this same corpus: the per-rule golden
/// (<see cref="FormatterSnapshotTests"/>), the round-trip
/// (<see cref="FormatterCorpusRoundTripTests"/>) and the node-kind convergence
/// gate (<see cref="FormatterNodeKindCoverageTests"/>). A fixture added for one
/// gate is thus exercised by all three.
/// </summary>
internal static class FormatterCorpus
{
    public static string SnapshotsDir =>
        Path.Combine(GoldenFile.RepoRoot(), "src", "Trulic.Compiler.Tests", "Formatting", "Snapshots");

    /// <summary>Every fixture's path, relative to <see cref="SnapshotsDir"/>.</summary>
    public static IEnumerable<string> RelativeInputs()
    {
        var dir = SnapshotsDir;
        if (!Directory.Exists(dir))
            yield break;
        foreach (var input in Directory.GetFiles(dir, "*.input.trulic", SearchOption.AllDirectories)
                     .OrderBy(f => f, StringComparer.Ordinal))
        {
            yield return Path.GetRelativePath(dir, input);
        }
    }

    public static string InputPath(string relativeInput) => Path.Combine(SnapshotsDir, relativeInput);

    public static string ExpectedPath(string relativeInput)
    {
        var input = InputPath(relativeInput);
        return string.Concat(input.AsSpan(0, input.Length - ".input.trulic".Length), ".expected.trulic");
    }

    /// <summary>
    /// Parses a fixture, failing the calling test on any lex/parse error — a
    /// fixture the parser cannot read would silently contribute no node kinds
    /// to the convergence gate.
    /// </summary>
    public static ModuleDecl Parse(string source, string what)
    {
        var lex = Lexer.Tokenize(source);
        Assert.True(lex.Diagnostics.Count == 0,
            $"{what} does not lex cleanly: "
            + (lex.Diagnostics.Count > 0 ? lex.Diagnostics[0].Message : string.Empty));

        var (module, diagnostics) = Compiler.Syntax.Parsing.Parser.ParseModule(lex.Tokens);
        Assert.True(module is not null && diagnostics.Count == 0,
            $"{what} does not parse cleanly: "
            + (diagnostics.Count > 0 ? diagnostics[0].Message : string.Empty));
        return module!;
    }
}
