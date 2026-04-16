namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Shared normalization for <c>///</c> doc-comment text. Used by both the
/// JSON and Markdown documentation emitters so their output stays in lockstep.
/// </summary>
internal static class DocCommentNormalizer
{
    /// <summary>
    /// Normalizes a multi-line doc comment into a single cleaned string:
    /// CRLF converted to LF, common leading-whitespace prefix removed from
    /// every line (preserving relative indentation), and leading/trailing
    /// blank lines trimmed.
    /// </summary>
    public static string Normalize(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');

        // Find the common leading-whitespace prefix across all non-empty lines.
        string? prefix = null;
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var linePrefix = LeadingWhitespace(line);
            prefix = prefix is null ? linePrefix : CommonPrefix(prefix, linePrefix);
            if (prefix.Length == 0) break;
        }

        var strip = prefix?.Length ?? 0;
        var processed = lines.Select(l => l.Length >= strip ? l[strip..] : string.Empty).ToArray();

        // Trim only leading/trailing blank lines; preserve all whitespace within content.
        var first = Array.FindIndex(processed, l => !string.IsNullOrWhiteSpace(l));
        var last = Array.FindLastIndex(processed, l => !string.IsNullOrWhiteSpace(l));

        return first == -1 ? string.Empty : string.Join("\n", processed.Skip(first).Take(last - first + 1)).TrimEnd();
    }

    private static string LeadingWhitespace(string s)
    {
        var i = 0;
        while (i < s.Length && (s[i] == ' ' || s[i] == '\t')) i++;
        return s[..i];
    }

    private static string CommonPrefix(string a, string b)
    {
        var len = Math.Min(a.Length, b.Length);
        var i = 0;
        while (i < len && a[i] == b[i]) i++;
        return a[..i];
    }
}
