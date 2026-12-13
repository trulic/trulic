using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

public static class ScalarLiteralTextRules
{
    public static Diagnostic? Check(
        string typeName, string text, string position, SourceLocation location) => typeName switch
    {
        "Instant" => CheckInstant(text, position, location),
        "LocalDateTime" => CheckZonelessDateTime(text, position, location),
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

    public static bool NamesADateOrTime(string text) =>
        System.DateTime.TryParse(
            text,
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,
            out _);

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
        var verdict = Runtime.Internal.TrulicDuration.Classify(text);
        if (verdict is Runtime.Internal.TrulicDuration.Verdict.Iso
            or Runtime.Internal.TrulicDuration.Verdict.DotNet)
        {
            return null;
        }

        var explanation =
            verdict == Runtime.Internal.TrulicDuration.Verdict.CalendarSpan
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
