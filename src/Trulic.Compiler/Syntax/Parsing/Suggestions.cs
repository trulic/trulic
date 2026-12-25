namespace Trulic.Compiler.Syntax.Parsing;

internal static class Suggestions
{
    internal static readonly string[] DeclarationKeywords =
    [
        "type", "shape", "entity", "union", "enum", "trait", "error",
        "pure", "contextual", "extern", "public", "private", "tag", "const",
    ];

    internal static readonly string[] StatementKeywords =
    [
        "let", "return", "reject", "emit", "if", "match",
    ];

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
            if (distance < bestDistance || (distance == bestDistance && Precedes(candidate, best!, word)))
            {
                bestDistance = distance;
                best = candidate;
            }
        }

        var threshold = Math.Min(2, Math.Max(1, word.Length / 2));
        return bestDistance <= threshold ? best : null;
    }

    // Candidates of one distance come from sets, which have no order of their own.
    private static bool Precedes(string candidate, string best, string word)
    {
        var sameCase = StartsUpper(candidate) == StartsUpper(word);
        return sameCase != (StartsUpper(best) == StartsUpper(word))
            ? sameCase
            : string.CompareOrdinal(candidate, best) < 0;
    }

    private static bool StartsUpper(string name) => name.Length > 0 && char.IsUpper(name[0]);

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
