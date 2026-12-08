namespace Trulic.Compiler.CodeGen;

internal static class DocCommentNormalizer
{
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
