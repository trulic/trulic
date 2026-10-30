using System.Text.Json;
using System.Text.RegularExpressions;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Tests.Syntax;

/// <summary>
/// Drift guard between the lexer's keyword set and the VS Code TextMate grammar
/// (#412). Every keyword the lexer recognizes must appear in some grammar
/// pattern, so a keyword added to <see cref="Token.Keywords"/> cannot silently
/// ship unhighlighted. The authoritative source is the lexer; this test reads
/// the committed grammar and fails when a keyword has no matching pattern.
/// </summary>
public class GrammarKeywordCoverageTests
{
    private static string GrammarPath() => Path.Combine(
        GoldenFile.RepoRoot(), "vscode-extension", "syntaxes", "trulic.tmLanguage.json");

    /// <summary>Every <c>match</c>/<c>begin</c>/<c>end</c> regex string in the grammar.</summary>
    private static List<string> GrammarPatterns()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(GrammarPath()));
        var patterns = new List<string>();
        Collect(doc.RootElement, patterns);
        return patterns;
    }

    private static void Collect(JsonElement el, List<string> patterns)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in el.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String
                        && (prop.NameEquals("match") || prop.NameEquals("begin") || prop.NameEquals("end")))
                        patterns.Add(prop.Value.GetString()!);
                    else
                        Collect(prop.Value, patterns);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in el.EnumerateArray())
                    Collect(item, patterns);
                break;
        }
    }

    private static readonly HashSet<string> RetiredKeywords = new(StringComparer.Ordinal)
    {
        RetiredTransitionSpellings.Projection,
        RetiredTransitionSpellings.Handles,
    };

    [Fact]
    public void EveryLexerKeyword_AppearsInTheGrammar()
    {
        var patterns = GrammarPatterns();
        var blob = string.Join("\n", patterns);

        var missing = Token.Keywords.Keys
            // A retired declaration keyword (#744) is still lexed, so analysis
            // can refuse it and `compile fix` can rewrite it, but the grammar
            // gives it no scope (RetiredTransitionVocabularyTests holds that).
            .Where(kw => !RetiredKeywords.Contains(kw))
            // A keyword is "covered" when it appears as a whole word in some
            // grammar pattern (a keyword/type/constant/operator alternation).
            .Where(kw => !Regex.IsMatch(blob, $@"(?<![A-Za-z]){Regex.Escape(kw)}(?![A-Za-z])"))
            .OrderBy(kw => kw, StringComparer.Ordinal)
            .ToList();

        Assert.True(missing.Count == 0,
            "Lexer keywords with no VS Code grammar coverage — add them to "
            + "vscode-extension/syntaxes/trulic.tmLanguage.json so they highlight: "
            + string.Join(", ", missing));
    }

    [Fact]
    public void Grammar_IsWellFormedJson()
    {
        // A malformed grammar ships a broken extension; fail loudly here.
        var ex = Record.Exception(() => JsonDocument.Parse(File.ReadAllText(GrammarPath())));
        Assert.Null(ex);
    }
}
