using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Whether a string literal's TEXT names a value of the scalar it is written
/// for — the single owner of that question.
/// <para>
/// Two positions ask it. A target-typed position asks through the value-flow
/// walk in <c>TypeChecker</c>: a field initializer, a <c>verify</c> row, an
/// <c>example</c>, a call argument. A literal SPELLING asks through
/// <see cref="ScalarLiteralConstructors"/>: <c>Instant("…")</c> and its
/// siblings. One owner, so the two spellings of one value accept exactly the
/// same texts and refuse with the same words.
/// </para>
/// <para>
/// Each accepted set is the table the BOUNDARY parser matches, never a second
/// table that agrees with it: <see cref="HostInstantFormats"/> for the two
/// date-and-time types, and <c>TrulicDuration.Classify</c> for the window. So a
/// text the boundary refuses cannot compile as a literal either.
/// </para>
/// </summary>
public static class ScalarLiteralTextRules
{
    /// <summary>
    /// The refusal for <paramref name="text"/> written as a
    /// <paramref name="typeName"/>, or <c>null</c> when the text names a value
    /// of that type. <paramref name="position"/> completes the sentence
    /// "Literal … cannot be a `T` — …", so a caller states WHY that type
    /// applies: a declared type, or the type the spelling names.
    /// </summary>
    public static Diagnostic? Check(
        string typeName, string text, string position, SourceLocation location) => typeName switch
    {
        "Instant" => CheckInstant(text, position, location),
        "DateTime" => CheckZonelessDateTime(text, position, location),
        "Duration" => CheckDuration(text, position, location),
        // Date, Time and Uuid parse their own texts, and a bad one is a host
        // parse throw rather than a wrong VALUE. They are deliberately absent:
        // this owner refuses only where accepting would produce a value the
        // author did not write.
        _ => null,
    };

    private static Diagnostic? CheckInstant(string text, string position, SourceLocation location)
    {
        var verdict = HostInstantFormats.Classify(text);
        if (verdict == HostInstantFormats.Verdict.Zoned)
            return null;

        // The ZoneMissing branch advises a remedy that must LAND: every zoneless
        // format is a zoned one with the designator removed, so appending 'Z'
        // produces an accepted text. A bare date is deliberately not classified
        // here — `2026-06-11Z` matches no zoned format, so this advice would
        // fail and earn the author a second refusal.
        var explanation = verdict == HostInstantFormats.Verdict.ZoneMissing
            ? "it gives a date and a time, and the zone is the only part missing — add 'Z' " +
              "for UTC, or an offset such as '+02:00'"
            : "it is outside the accepted ISO 8601 instant formats — write a date, a time, " +
              "and a zone, as in '2026-01-01T00:00:00Z'";

        return new Diagnostic(
            DiagnosticCodes.InstantLiteralWithoutOffset,
            $"Literal \"{text}\" cannot be an `Instant` — {position}. " +
            $"An `Instant` is one exact instant and takes its offset from the value: {explanation}.",
            DiagnosticSeverity.Error,
            location);
    }

    private static Diagnostic? CheckZonelessDateTime(string text, string position, SourceLocation location)
    {
        var verdict = HostInstantFormats.Classify(text);
        if (verdict == HostInstantFormats.Verdict.ZoneMissing)
            return null;

        var explanation = verdict == HostInstantFormats.Verdict.Zoned
            ? "it carries a zone, and a `DateTime` holds none — remove the 'Z' or the offset, " +
              "or write an `Instant`"
            : "it is outside the accepted ISO 8601 zoneless formats — write a date and a time " +
              "with no zone, as in '2026-01-01T09:30:00'";

        return new Diagnostic(
            DiagnosticCodes.ZonedDateTimeLiteral,
            $"Literal \"{text}\" cannot be a `DateTime` — {position}. " +
            $"A `DateTime` is a `Date` and a `Time` with no zone: {explanation}.",
            DiagnosticSeverity.Error,
            location);
    }

    private static Diagnostic? CheckDuration(string text, string position, SourceLocation location)
    {
        var verdict = Runtime.TrulicDuration.Classify(text);
        if (verdict is Runtime.TrulicDuration.Verdict.Iso
            or Runtime.TrulicDuration.Verdict.DotNet)
        {
            return null;
        }

        // The calendar branch names the reason rather than the shape. `P1M` is
        // well-formed ISO 8601 and still denotes no fixed number of ticks.
        // "Outside the accepted formats" would send the author to fix spelling
        // that is already correct.
        var explanation =
            verdict == Runtime.TrulicDuration.Verdict.CalendarSpan
                ? "a year and a month are not fixed lengths — a month is 28, 29, 30 or 31 days " +
                  "depending on where it starts — so write the span in days, hours, minutes or seconds"
                : "write an ISO 8601 duration such as \"P180D\", \"PT1H30M\" or \"P1DT2H\", " +
                  "or .NET TimeSpan text such as \"180.00:00:00\" or \"01:30:00\"";

        return new Diagnostic(
            DiagnosticCodes.DurationLiteralNotADuration,
            $"Literal \"{text}\" cannot be a `Duration` — {position}. " +
            $"A `Duration` is a fixed number of ticks: {explanation}.",
            DiagnosticSeverity.Error,
            location);
    }
}
