using System;
using System.Globalization;
using Trulic.Compiler.Analysis;
using Trulic.Runtime;
using Trulic.Runtime.Internal;

namespace Trulic.Verification.Smt;

internal static class SmtTimeLiteral
{
    public static long? WholeNumberFor(string? baseTypeName, string text)
    {
        if (baseTypeName is null) return null;

        try
        {
            return baseTypeName switch
            {
                "Instant" =>
                    HostInstantFormats.Classify(text) == HostInstantFormats.Verdict.Zoned
                        ? DateTimeOffset
                            .Parse(text, CultureInfo.InvariantCulture, HostInstantFormats.ParseStyles)
                            .UtcTicks - SmtTypeMapping.UnixEpochTicks
                        : null,
                // Days from the epoch day.
                "Date" => DateOnly.Parse(text, CultureInfo.InvariantCulture).DayNumber
                    - SmtTypeMapping.UnixEpochDayNumber,
                // Ticks from midnight.
                "Time" => TimeOnly.Parse(text, CultureInfo.InvariantCulture).Ticks,
                "Duration" => TrulicDuration.Parse(text).Ticks,
                _ => null,
            };
        }
        catch (FormatException)
        {
            return null;
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>The value for which <see cref="WholeNumberFor"/> gives <paramref name="number"/>, or null when the type
    /// has none.</summary>
    public static object? ValueOf(string baseTypeName, System.Numerics.BigInteger number)
    {
        try
        {
            return baseTypeName switch
            {
                "Instant" => new DateTimeOffset((long)(number + SmtTypeMapping.UnixEpochTicks), TimeSpan.Zero),
                "Date" => DateOnly.FromDayNumber((int)(number + SmtTypeMapping.UnixEpochDayNumber)),
                "Time" => new TimeOnly((long)number),
                "Duration" => new TimeSpan((long)number),
                _ => null,
            };
        }
        catch (Exception outside) when (outside is OverflowException or ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
