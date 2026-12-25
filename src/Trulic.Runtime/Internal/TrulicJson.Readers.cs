using System;
using System.Globalization;
using System.Text.Json;

namespace Trulic.Runtime.Internal;

public static partial class TrulicJson
{
    /// <summary>The parse styles for an instant text that supplies its own offset.</summary>
    public static DateTimeStyles InstantStyles { get; } =
        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal | DateTimeStyles.AllowWhiteSpaces;

    // An offset is compulsory. The K custom specifier also accepts an absent offset.
    private static readonly string[] Zoned =
    {
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'z'",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzz",
        "yyyy-MM-dd HH:mm:ss.FFFFFFF'Z'",
        "yyyy-MM-dd HH:mm:ss.FFFFFFF'z'",
        "yyyy-MM-dd HH:mm:ss.FFFFFFFzzz",
        "yyyy-MM-dd HH:mm:ss.FFFFFFFzz",
        "yyyy-MM-dd'T'HH:mm'Z'",
        "yyyy-MM-dd'T'HH:mm'z'",
        "yyyy-MM-dd'T'HH:mmzzz",
        "yyyy-MM-dd'T'HH:mmzz",
        "yyyy-MM-dd HH:mm'Z'",
        "yyyy-MM-dd HH:mm'z'",
        "yyyy-MM-dd HH:mmzzz",
        "yyyy-MM-dd HH:mmzz",
    };

    private static readonly string[] Zoneless =
    {
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd HH:mm:ss.FFFFFFF",
        "yyyy-MM-dd'T'HH:mm",
        "yyyy-MM-dd HH:mm",
    };

    private static readonly string[] Dates = { "yyyy-MM-dd" };

    private static readonly string[] Times = { "HH:mm:ss.FFFFFFF", "HH:mm" };

    /// <summary>Read a numeric token, exact numeric text, or a supported CLR number.</summary>
    public static bool TryRational(object? raw, out Rational value)
    {
        switch (raw)
        {
            case JsonElement { ValueKind: JsonValueKind.Number } number:
                return TryRational(number.GetRawText(), out value);
            case byte n: value = new Rational(n); return true;
            case sbyte n: value = new Rational(n); return true;
            case short n: value = new Rational(n); return true;
            case ushort n: value = new Rational(n); return true;
            case uint n: value = new Rational(n); return true;
            case ulong n: value = new Rational(n); return true;
            case int n: value = new Rational(n); return true;
            case long n: value = new Rational(n); return true;
            case Rational n: value = n; return true;
            case decimal n: value = Rational.FromDecimal(n); return true;
            case string text:
                try { value = Rational.ParseExact(text); return true; }
                catch (FormatException) { break; }
                catch (DivideByZeroException) { break; }
        }
        value = default;
        return false;
    }

    /// <summary>Read a number that has an exact decimal representation.</summary>
    public static bool TryDecimal(object? raw, out decimal value)
    {
        if (TryRational(raw, out var rational))
        {
            try { value = rational.ToDecimalExact(); return true; }
            catch (InvalidOperationException) { }
            catch (OverflowException) { }
        }
        value = default;
        return false;
    }

    /// <summary>Read an instant and identify a missing offset separately from an invalid format.</summary>
    public static bool TryInstant(object? raw, out DateTimeOffset value, out string code)
    {
        code = "InvalidFormat";
        switch (raw)
        {
            case DateTimeOffset instant:
                value = instant.ToUniversalTime();
                return true;
            case System.DateTime { Kind: DateTimeKind.Utc } utc:
                value = new DateTimeOffset(utc, TimeSpan.Zero);
                return true;
            case System.DateTime:
                code = "MissingTimeZone";
                break;
            case string text:
                if (DateTimeOffset.TryParseExact(text, Zoned, CultureInfo.InvariantCulture, InstantStyles, out value))
                    return true;
                if (DateTimeOffset.TryParseExact(text, Zoneless, CultureInfo.InvariantCulture, InstantStyles, out _))
                    code = "MissingTimeZone";
                break;
        }
        value = default;
        return false;
    }

    /// <summary>Read a date-time without a time zone.</summary>
    public static bool TryLocalDateTime(object? raw, out System.DateTime value)
    {
        if (raw is System.DateTime local)
        {
            value = System.DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
            return true;
        }
        if (raw is string text)
            return System.DateTime.TryParseExact(text, Zoneless, CultureInfo.InvariantCulture, DateTimeStyles.None, out value);
        value = default;
        return false;
    }

    /// <summary>Whether the text is a day in the one format that a <c>Date</c> accepts.</summary>
    public static bool IsDateText(string text) =>
        System.DateTime.TryParseExact(text, Dates, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    /// <summary>Whether the text is a time of day in a format that a <c>Time</c> accepts.</summary>
    public static bool IsTimeText(string text) =>
        System.DateTime.TryParseExact(text, Times, CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault, out var time)
        // The host reads `24:00` as midnight, which is another time of the day.
        && time.Date == System.DateTime.MinValue;

    /// <summary>Read ISO 8601 text for a DateOnly or TimeOnly value.</summary>
    public static bool TryCivilTime<T>(string? text, out T value) where T : struct
    {
        if (text is not null && (typeof(T) == DateOnlyType || typeof(T) == TimeOnlyType && IsTimeText(text)))
        {
            return CivilReader<T>.Parse(text, typeof(T) == DateOnlyType ? Dates : Times, CultureInfo.InvariantCulture,
                DateTimeStyles.None, out value);
        }
        value = default;
        return false;
    }

    private delegate bool CivilParser<T>(string? text, string[] formats, IFormatProvider provider, DateTimeStyles styles,
        out T value);

    private static class CivilReader<T>
    {
        // The civil types are absent from netstandard2.0. Bind the typed reader once.
        public static readonly CivilParser<T> Parse = (CivilParser<T>)typeof(T).GetMethod("TryParseExact",
            [typeof(string), typeof(string[]), typeof(IFormatProvider), typeof(DateTimeStyles), typeof(T).MakeByRefType()])!
            .CreateDelegate(typeof(CivilParser<T>));
    }
}
