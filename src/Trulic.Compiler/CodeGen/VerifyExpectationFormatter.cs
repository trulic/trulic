using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Shared source-like renderer for <see cref="VerifyExpectation"/> instances,
/// used by both the Markdown emitter and the C# XML <c>&lt;remarks&gt;</c>
/// emitter so the "Verified behavior" text is identical across formats.
/// <para>
/// Kept as its own class (rather than sitting on either emitter) so the two
/// downstream callers can't accidentally introduce format-specific escaping
/// here: this helper returns plain Trulic-ish text. Markdown/XML-specific
/// escaping is the caller's responsibility.
/// </para>
/// </summary>
internal static class VerifyExpectationFormatter
{
    /// <summary>
    /// Builds a single-line source-like rendering of an expectation,
    /// preserving compound forms like <c>== value emits [...]</c> and
    /// <c>is value tagged [@Tag]</c> exactly as they were written.
    /// <para>
    /// The AST doesn't record which keyword was used (`==` vs `is`) for an
    /// equality-style expectation; the parser forks into two productions and
    /// both populate <see cref="VerifyExpectation.EqualityValue"/>. We
    /// reconstruct the keyword from the sidecars: when
    /// <see cref="VerifyExpectation.TaggedWith"/> is non-null the source
    /// form was `is value tagged [...]`, otherwise the keyword falls back
    /// to <see cref="VerifyExpectation.ComparisonOp"/> — <c>"=="</c> for
    /// verify rows, or the ordering operator a proof / conjecture row
    /// supplied (<c>"!="</c>, <c>"&lt;"</c>, <c>"&lt;="</c>, <c>"&gt;"</c>,
    /// <c>"&gt;="</c>).
    /// </para>
    /// <para>
    /// This is not a faithful round-trip for the bare-equality keywords: a
    /// source <c>is value</c> (no tags) carries <c>ComparisonOp "=="</c> and is
    /// rendered as <c>== value</c>, indistinguishable from a source
    /// <c>== value</c>. The two forms are semantically identical, so collapsing
    /// them is intentional — only the tagged and ordering forms need their
    /// original keyword reconstructed.
    /// </para>
    /// </summary>
    public static string Format(VerifyExpectation expected)
    {
        string primary;
        if (expected.EqualityValue is not null)
        {
            // `is value tagged [...]` leaves both EqualityValue and
            // TaggedWith set. Otherwise honour ComparisonOp so proof /
            // conjecture rows with `<=` / `>=` / `!=` round-trip faithfully.
            var keyword = expected.TaggedWith is not null ? "is" : expected.ComparisonOp;
            primary = $"{keyword} {TrulicExpressionFormatter.Format(expected.EqualityValue)}";
        }
        else if (expected.PatternItems is not null)
            primary = "is { " +
                string.Join(", ",
                    expected.PatternItems.Select(item =>
                        item.Field is not null
                            ? $"{string.Join(".", item.Field.Path)}: {TrulicExpressionFormatter.Format(item.Field.Value)}"
                            : TrulicExpressionFormatter.Format(item.Predicate!)))
                + " }";
        else if (expected.RejectsValue is not null)
            primary = "rejects " + TrulicExpressionFormatter.Format(expected.RejectsValue);
        else
            primary = "<unknown expectation>";

        var parts = new List<string> { primary };
        if (expected.EmitsValues is not null)
            parts.Add("emits [" +
                string.Join(", ", expected.EmitsValues.Select(TrulicExpressionFormatter.Format))
                + "]");
        if (expected.TaggedWith is not null)
            parts.Add((expected.NotTagged ? "not tagged [" : "tagged [") +
                string.Join(", ", expected.TaggedWith.Select(TrulicExpressionFormatter.FormatTag))
                + "]");
        return string.Join(" ", parts);
    }
}
