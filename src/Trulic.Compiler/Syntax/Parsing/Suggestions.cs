namespace Trulic.Compiler.Syntax.Parsing;

/// <summary>
/// Suggestion catalog for parser diagnostics (#263): keyword spell-checking
/// via Damerau-Levenshtein distance over the language's keyword sets.
/// </summary>
internal static class Suggestions
{
    /// <summary>Keywords that can start a top-level declaration.</summary>
    internal static readonly string[] DeclarationKeywords =
    [
        "type", "shape", "entity", "union", "enum", "trait", "error",
        "pure", "contextual", "extern", "public", "tag", "projection",
    ];

    /// <summary>Keywords that can start a statement inside a function body.</summary>
    internal static readonly string[] StatementKeywords =
    [
        "let", "return", "reject", "emit", "if", "match", "table",
    ];

    /// <summary>
    /// Returns the closest keyword within edit distance 2 of <paramref name="word"/>,
    /// or null when nothing is close enough to be a plausible typo.
    /// </summary>
    public static string? ClosestKeyword(string word, IReadOnlyList<string> candidates)
    {
        if (string.IsNullOrEmpty(word))
            return null;

        string? best = null;
        var bestDistance = int.MaxValue;
        foreach (var candidate in candidates)
        {
            // A suggestion further away than half the word is noise, not help.
            var distance = DamerauLevenshtein(word, candidate);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = candidate;
            }
        }

        var threshold = Math.Min(2, Math.Max(1, word.Length / 2));
        return bestDistance <= threshold ? best : null;
    }

    /// <summary>
    /// Damerau-Levenshtein edit distance (insertions, deletions, substitutions,
    /// and adjacent transpositions), case-insensitive.
    /// </summary>
    public static int DamerauLevenshtein(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;

        var d = new int[a.Length + 1, b.Length + 1];

        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            for (var j = 1; j <= b.Length; j++)
            {
                var ca = char.ToLowerInvariant(a[i - 1]);
                var cb = char.ToLowerInvariant(b[j - 1]);
                var cost = ca == cb ? 0 : 1;

                d[i, j] = Math.Min(
                    Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1),
                    d[i - 1, j - 1] + cost);

                if (i > 1 && j > 1
                    && ca == char.ToLowerInvariant(b[j - 2])
                    && char.ToLowerInvariant(a[i - 2]) == cb)
                {
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + cost);
                }
            }
        }

        return d[a.Length, b.Length];
    }
}
