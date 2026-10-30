using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Source-like renderer for <see cref="VerifyExpectation"/> instances, used
/// by the Markdown emitter's "Verified behaviors" list. It returns plain
/// Trulic-ish text; escaping is the caller's responsibility.
/// </summary>
internal static class VerifyExpectationFormatter
{
    /// <summary>
    /// Builds a single-line source-like rendering of an expectation,
    /// preserving compound forms like <c>== value emits [...]</c> and
    /// <c>is value tagged [@Tag]</c> exactly as they were written.
    /// <para>
    /// Both productions of an equality-style expectation (`==` and `is`)
    /// populate <see cref="VerifyExpectation.EqualityValue"/>, and
    /// <see cref="Keyword"/> writes the keyword back: `is` for
    /// `is value tagged [...]` and for a row that wrote `is value` or
    /// `is not value` (<see cref="VerifyExpectation.SpelledIs"/>), otherwise
    /// <see cref="VerifyExpectation.ComparisonOp"/> — <c>"=="</c> for verify
    /// rows, or the operator a row supplied (<c>"!="</c>, <c>"&lt;"</c>,
    /// <c>"&lt;="</c>, <c>"&gt;"</c>, <c>"&gt;="</c>).
    /// </para>
    /// <para>
    /// The two spellings mean the same, and a row prints in the one it was
    /// written with (#744; local review N6): until then a source
    /// <c>is value</c> printed as <c>== value</c>, so the page and
    /// <c>compile fix</c> rewrote <c>[Ev.Refund] from Paid is Refunded</c>.
    /// </para>
    /// </summary>
    public static string Format(VerifyExpectation expected)
    {
        string primary;
        if (expected.EqualityValue is not null)
        {
            // `is value tagged [...]` leaves both EqualityValue and
            // TaggedWith set. Otherwise honour ComparisonOp so forall
            // rows with `<=` / `>=` / `!=` round-trip faithfully.
            var keyword = expected.TaggedWith is not null ? "is" : Keyword(expected);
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

    /// <summary>
    /// The keyword of a comparison row as written: <c>is</c> or
    /// <c>is not</c> for a row spelled with <c>is</c>, else its operator.
    /// </summary>
    public static string Keyword(VerifyExpectation expected) => expected switch
    {
        { SpelledIs: true, ComparisonOp: "==" } => "is",
        { SpelledIs: true, ComparisonOp: "!=" } => "is not",
        _ => expected.ComparisonOp,
    };
}
