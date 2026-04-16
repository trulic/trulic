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
    /// form was `is value tagged [...]`, otherwise it was `== value`.
    /// </para>
    /// </summary>
    public static string Format(VerifyExpectation expected)
    {
        string primary;
        if (expected.EqualityValue is not null)
        {
            // `is value tagged [...]` leaves both EqualityValue and
            // TaggedWith set. The `==` form never sets TaggedWith.
            var keyword = expected.TaggedWith is not null ? "is" : "==";
            primary = $"{keyword} {TrulicExpressionFormatter.Format(expected.EqualityValue)}";
        }
        else if (expected.PatternFields is not null)
            primary = "is { " +
                string.Join(", ",
                    expected.PatternFields.Select(f =>
                        $"{string.Join(".", f.Path)}: {TrulicExpressionFormatter.Format(f.Value)}"))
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
            parts.Add("tagged [" +
                string.Join(", ", expected.TaggedWith.Select(TrulicExpressionFormatter.FormatTag))
                + "]");
        return string.Join(" ", parts);
    }
}
