namespace Trulic.Compiler.Syntax.Tree;

/// <summary>One edit of a source text: replace the characters of <see cref="Span"/> with
/// <see cref="NewText"/>. An empty span inserts; an empty text deletes.</summary>
public readonly record struct TextChange(SourceSpan Span, string NewText)
{
    public static TextChange Insert(int offset, string text) => new(new SourceSpan(offset, 0), text);

    /// <summary>Applies <paramref name="changes"/> to <paramref name="text"/>. The changes refer to the
    /// original text and apply in the order of their start; insertions at one offset keep the order they
    /// have in <paramref name="changes"/> and go before a replacement that starts there.</summary>
    /// <exception cref="ArgumentException">Two changes overlap.</exception>
    public static string Apply(string text, IEnumerable<TextChange> changes)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));
        if (changes is null) throw new ArgumentNullException(nameof(changes));
        var ordered = Order(changes);
        var builder = new System.Text.StringBuilder(text.Length);
        var cursor = 0;
        foreach (var change in ordered)
        {
            if (change.Span.Start < cursor || change.Span.End > text.Length)
                throw new ArgumentException($"The change at {change.Span.Start} overlaps another change or ends past the text.", nameof(changes));
            builder.Append(text, cursor, change.Span.Start - cursor).Append(change.NewText);
            cursor = change.Span.End;
        }
        return builder.Append(text, cursor, text.Length - cursor).ToString();
    }

    /// <summary>True when two of <paramref name="changes"/> overlap, so <see cref="Apply"/> refuses them.</summary>
    public static bool Overlap(IEnumerable<TextChange> changes)
    {
        var cursor = 0;
        foreach (var change in Order(changes))
        {
            if (change.Span.Start < cursor)
                return true;
            cursor = change.Span.End;
        }
        return false;
    }

    private static List<TextChange> Order(IEnumerable<TextChange> changes) =>
        changes.Select((change, index) => (change, index))
            .OrderBy(c => c.change.Span.Start)
            .ThenBy(c => c.change.Span.Length == 0 ? 0 : 1)
            .ThenBy(c => c.index)
            .Select(c => c.change)
            .ToList();
}
