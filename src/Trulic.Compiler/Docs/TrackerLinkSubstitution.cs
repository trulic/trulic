using System.Text.RegularExpressions;

namespace Trulic.Compiler.Docs;

/// <summary>
/// Substitutes <c>&lt;PREFIX&gt;-&lt;id&gt;</c> tokens in text with Markdown links
/// using the tracker URL templates configured in <see cref="Config.TrulicProjectConfig.Trackers"/>.
/// Only explicitly configured prefixes are matched; unmatched tokens are passed through unchanged.
/// </summary>
public static class TrackerLinkSubstitution
{
    private static readonly Regex IdPattern = new(
        @"(?<!\[)\b([A-Z][A-Z0-9]*)-(\d+)\b(?!\])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Scan <paramref name="text"/> for <c>PREFIX-id</c> tokens where
    /// <c>PREFIX</c> is a key in <paramref name="trackers"/>, and rewrite
    /// each match as a Markdown link <c>[PREFIX-id](url)</c>.
    /// Returns <paramref name="text"/> unchanged when <paramref name="trackers"/>
    /// is empty or contains no matching prefixes.
    /// </summary>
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

    /// <summary>
    /// Returns <c>true</c> when <paramref name="text"/> is exactly a
    /// <c>PREFIX-digits</c> token (the whole string, not a substring).
    /// Sets <paramref name="prefix"/> to the prefix part when matched.
    /// Used to detect unlinked structured fulfills references.
    /// </summary>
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
