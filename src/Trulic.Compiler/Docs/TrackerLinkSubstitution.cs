using System.Text.RegularExpressions;

namespace Trulic.Compiler.Docs;

public static class TrackerLinkSubstitution
{
    private static readonly Regex IdPattern = new(
        @"(?<!\[)\b([A-Z][A-Z0-9]*)-(\d+)\b(?!\])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string Apply(string text, IReadOnlyDictionary<string, string> trackers)
    {
        if (trackers.Count == 0)
            return text;

        return IdPattern.Replace(text, m =>
        {
            var prefix = m.Groups[1].Value;
            var id = m.Groups[2].Value;

            if (!trackers.TryGetValue(prefix, out var template))
                return m.Value;

            var url = template.Replace("{id}", id);
            return $"[{prefix}-{id}]({url})";
        });
    }

    public static bool LooksLikeTrackerRef(string text, out string? prefix)
    {
        var m = IdPattern.Match(text);
        if (m.Success && m.Index == 0 && m.Length == text.Length)
        {
            prefix = m.Groups[1].Value;
            return true;
        }
        prefix = null;
        return false;
    }
}
