using System;
using System.Globalization;
using System.Numerics;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Runtime.Internal;
using Trulic.Verification.SmtEncodingPolicy;

namespace Trulic.Verification.Smt;

internal static class SmtTimeLiteral
{
    /// <summary>The value of <paramref name="baseTypeName"/> that <paramref name="number"/> states; null when the type
    /// is no point or length of time, or holds no such value.</summary>
    public static object? ValueOf(string baseTypeName, BigInteger number)
    {
        var (min, max) = SmtTypeMapping.TemporalDomain(baseTypeName) ?? (long.MinValue, long.MaxValue);
        if (number < min || number > max) return null;
        var whole = (long)number;
        return SmtEncodingPolicyFunctions.TimelineOf(baseTypeName) switch
        {
            Timeline.EpochTicks => new DateTimeOffset(whole + SmtTypeMapping.UnixEpochTicks, TimeSpan.Zero),
            Timeline.EpochDays => DateOnly.FromDayNumber((int)whole + SmtTypeMapping.UnixEpochDayNumber),
            Timeline.MidnightTicks => new TimeOnly(whole),
            Timeline.DurationTicks => TimeSpan.FromTicks(whole),
            _ => null,
        };
    }

    /// <summary>The solver's text <paramref name="rendered"/> as an author writes the value: the day count of a `Date`
    /// is its date.</summary>
    public static string Show(string? baseTypeName, string rendered) =>
        baseTypeName is not null && SmtTypeMapping.IsTimelineName(baseTypeName)
        && BigInteger.TryParse(rendered, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number)
        && ValueOf(baseTypeName, number) is { } value
            ? HostScalar.Of(value)!.Literal(value)
            : rendered;

    /// <summary>The type and the text of a literal that names its type, such as <c>Date("2026-01-01")</c>; null for
    /// any other expression.</summary>
    public static (string BaseTypeName, BoundLiteral Text)? Of(BoundExpr node) =>
        node is BoundCall { IsReceiverCall: false, Target: not BoundDeclarationSymbol, Arguments: [var written] } call
        && HirBinder.Unwrap(call.Callee).WrittenName is { } name && SmtTypeMapping.IsTimelineName(name)
        && call.Type?.Identity is BoundTypeIdentity.BuiltIn { Name: var type } && type == name
        && HirBinder.Unwrap(written) is BoundLiteral { Kind: LiteralKind.String } text
            ? (name, text)
            : null;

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
}
