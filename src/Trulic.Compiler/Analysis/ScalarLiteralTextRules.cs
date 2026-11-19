using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Whether a string literal's TEXT names a value of the scalar it is written
/// for. The single owner of that question.
/// <para>
/// Two positions ask it. A target-typed position asks through the value-flow
/// walk in <c>TypeChecker</c>: a field, a <c>verify</c> row, an
/// <c>example</c>, a call argument. A literal SPELLING asks through
/// <see cref="ScalarLiteralConstructors"/>. One owner, so the two spellings of
/// one value accept the same texts and refuse with the same words.
/// </para>
/// <para>
/// Each accepted set is the table the BOUNDARY parser matches, never a second
/// table that agrees with it. <see cref="HostInstantFormats"/> answers for the
/// two date-and-time types, <c>TrulicDuration.Classify</c> for the window, and
/// <c>Guid.TryParse</c> for the identifier. So a text the boundary refuses
/// cannot compile as a literal either.
/// </para>
/// <para>
/// <c>Date</c> and <c>Time</c> are the one exception, and it is stated rather
/// than hidden. Their boundary parse is <c>DateOnly.TryParse</c> /
/// <c>TimeOnly.TryParse</c>, which this assembly cannot call — it targets
/// netstandard2.0. <see cref="NamesADateOrTime"/> stands in with a strict
/// SUPERSET of both, so the refusal never reaches a text the boundary accepts,
/// and the texts it declines that the boundary would also refuse are pinned
/// one by one in <c>CivilLiteralTextTests.TheResidualGap</c>.
/// </para>
/// </summary>
public static class ScalarLiteralTextRules
{
    /// <summary>
    /// The refusal for <paramref name="text"/> written as a
    /// <paramref name="typeName"/>. Null when the text names a value of that
    /// type. <paramref name="position"/> completes the sentence "Literal …
    /// cannot be a `T` — …". So a caller states WHY that type applies: a
    /// declared type, or the type the spelling names.
    /// </summary>
    public static Diagnostic? Check(
        string typeName, string text, string position, SourceLocation location) => typeName switch
    {
        "Instant" => CheckInstant(text, position, location),
        "LocalDateTime" => CheckZonelessDateTime(text, position, location),
        // `Duration` and the three after it THROW on a text they cannot read,
        // where the two above would hand back a value nobody wrote. Both are
        // this owner's business: the rule is that a literal names a value of
        // the type it is written for, and a text denoting nothing fails it
        // either way (#854).
        "Duration" => CheckDuration(text, position, location),
        "Date" => CheckNamesAValue(
            text, "Date", NamesADateOrTime(text),
            "a calendar day, as in '2026-01-20'", position, location),
        "Time" => CheckNamesAValue(
            text, "Time", NamesADateOrTime(text),
            "a time of day, as in '09:30:00'", position, location),
        "Uuid" => CheckNamesAValue(
            text, "Uuid", System.Guid.TryParse(text, out _),
            "thirty-two hexadecimal digits, as in "
            + "'11111111-1111-1111-1111-111111111111'", position, location),
        "Collation" => CheckCollation(text, position, location),
        _ => null,
    };

    private static Diagnostic? CheckCollation(
        string text, string position, SourceLocation location)
    {
        try
        {
            using var collation = Runtime.Collation.For(text);
            return null;
        }
        catch (System.Exception error) when (error is System.ArgumentException
                                             or System.PlatformNotSupportedException)
        {
            return new Diagnostic(
                DiagnosticCodes.ScalarLiteralNamesNoValue,
                $"Literal \"{text}\" cannot be a `Collation` — {position}. {error.Message}",
                DiagnosticSeverity.Error,
                location);
        }
    }

    /// <summary>
    /// Whether <paramref name="text"/> names a date or a time of day at all —
    /// the compile-time stand-in for the <c>DateOnly.Parse</c> and
    /// <c>TimeOnly.Parse</c> the emitted code runs.
    /// <para>
    /// It is a strict SUPERSET of both, and the rule that reads it therefore
    /// refuses only where neither could parse.
    /// <c>CivilLiteralTextTests.TheAcceptedSet_IsASupersetOfTheParseTheEmittedCodeRuns</c>
    /// measures the containment against the real parses, which this assembly
    /// cannot call: it targets netstandard2.0 and those two types are net6.0
    /// and later.
    /// </para>
    /// </summary>
    public static bool NamesADateOrTime(string text) =>
        System.DateTime.TryParse(
            text,
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,
            out _);

    /// <summary>
    /// The refusal for a name whose host parse THROWS rather than inventing a
    /// value. <paramref name="names"/> is the accepted-set test for that name;
    /// <paramref name="shape"/> completes "a `T` names …", so the remedy says
    /// what to write instead of only what is wrong.
    /// </summary>
    private static Diagnostic? CheckNamesAValue(
        string text,
        string typeName,
        bool names,
        string shape,
        string position,
        SourceLocation location)
    {
        if (names) return null;

        return new Diagnostic(
            DiagnosticCodes.ScalarLiteralNamesNoValue,
            $"Literal \"{text}\" cannot be a `{typeName}` — {position}. " +
            $"A `{typeName}` names {shape}: this text names no such value, and reading it at " +
            "run time would throw out of a function that declares no rejection.",
            DiagnosticSeverity.Error,
            location);
    }

    private static Diagnostic? CheckInstant(string text, string position, SourceLocation location)
    {
        var verdict = HostInstantFormats.Classify(text);
        if (verdict == HostInstantFormats.Verdict.Zoned)
            return null;

        // The ZoneMissing remedy must LAND. Every zoneless format is a zoned
        // one with the designator removed, so appending 'Z' is enough. A bare
        // date is not classified here, because `2026-06-11Z` matches no zoned
        // format and the advice would fail.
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
            ? "it carries a zone, and a `LocalDateTime` holds none — write an `Instant` if this is " +
              "a point in time, or remove the 'Z' or the offset if it is a zoneless label " +
              "(a `LocalDateTime` field then accepts a host value with no offset, which an `Instant` refuses)"
            : "it is outside the accepted ISO 8601 zoneless formats — write a date and a time " +
              "with no zone, as in '2026-01-01T09:30:00'";

        return new Diagnostic(
            DiagnosticCodes.ZonedDateTimeLiteral,
            $"Literal \"{text}\" cannot be a `LocalDateTime` — {position}. " +
            $"A `LocalDateTime` is a `Date` and a `Time` with no zone: {explanation}.",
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
