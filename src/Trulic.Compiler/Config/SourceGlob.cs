namespace Trulic.Compiler.Config;

public sealed class SourceGlob
{
    private readonly string[] _segments;

    private SourceGlob(string pattern)
    {
        Pattern = pattern;
        _segments = pattern.Split('/');
    }

    public string Pattern { get; }

    public static SourceGlob? TryParse(string pattern, out string? error)
    {
        error = Validate(pattern);
        return error is null ? new SourceGlob(pattern) : null;
    }

    private static string? Validate(string pattern)
    {
        if (pattern.Length == 0)
            return "is empty";
        if (pattern[0] == '!')
            return "starts with '!', and exclude globs have no negation";
        if (pattern[0] == '/')
            return "starts with '/'; write it relative to the root";
        if (pattern.IndexOf('\\') >= 0)
            return "contains '\\'; separate path segments with '/'";

        foreach (var segment in pattern.Split('/'))
        {
            if (segment.Length == 0)
                return "has an empty path segment";
            if (segment == "." || segment == "..")
                return $"has a '{segment}' segment";
            if (segment != "**" && segment.IndexOf("**", System.StringComparison.Ordinal) >= 0)
                return "puts '**' inside a segment; '**' must be a whole segment";
        }

        return null;
    }

    public bool IsMatch(string relativePath) =>
        Match(0, relativePath.Split('/'), 0);

    private bool Match(int p, string[] path, int s)
    {
        if (p == _segments.Length)
            return s == path.Length;

        if (_segments[p] == "**")
        {
            for (var next = s; next <= path.Length; next++)
            {
                if (Match(p + 1, path, next))
                    return true;
            }
            return false;
        }

        return s < path.Length
            && SegmentMatches(_segments[p], path[s])
            && Match(p + 1, path, s + 1);
    }

    private static bool SegmentMatches(string pattern, string text)
    {
        int p = 0, t = 0, star = -1, resume = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && (pattern[p] == '?' || pattern[p] == text[t]))
            {
                p++;
                t++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                resume = t;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++resume;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
            p++;
        return p == pattern.Length;
    }

    public override string ToString() => Pattern;
}
