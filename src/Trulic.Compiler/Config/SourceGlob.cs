using Trulic.Compiler.Config.ProjectPolicy;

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
        var path = ProjectPolicyFunctions.PathIssue(pattern);
        if (path.IsSome) return Message(path.Value);
        foreach (var segment in pattern.Split('/'))
        {
            var issue = ProjectPolicyFunctions.SegmentIssue(segment);
            if (issue.IsSome) return Message(issue.Value);
        }
        return null;
    }

    private static string Message(GlobIssue issue) => issue switch
    {
        GlobIssue.Empty => "is empty",
        GlobIssue.Negation => "starts with '!', and exclude globs have no negation",
        GlobIssue.Absolute => "starts with '/'; write it relative to the root",
        GlobIssue.Backslash => "contains '\\'; separate path segments with '/'",
        GlobIssue.EmptySegment => "has an empty path segment",
        GlobIssue.Current => "has a '.' segment",
        GlobIssue.Parent => "has a '..' segment",
        GlobIssue.EmbeddedWildcard => "puts '**' inside a segment; '**' must be a whole segment",
        _ => throw new ArgumentOutOfRangeException(nameof(issue)),
    };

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
