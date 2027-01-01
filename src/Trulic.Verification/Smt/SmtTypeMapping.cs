using System;
using Trulic.Verification.Smt.Ir;
using Trulic.Verification.SmtEncodingPolicy;

namespace Trulic.Verification.Smt;

internal static class SmtTypeMapping
{
    internal const string OpaqueSortPrefix = "__trulic_sort_";
    public static Sort SortFor(Context ctx, string typeName) =>
        SmtEncodingPolicyFunctions.SortFamily(typeName) switch
        {
            SmtEncodingPolicy.SmtSort.Variants.IntSort => ctx.IntSort,
            SmtEncodingPolicy.SmtSort.Variants.BoolSort => ctx.BoolSort,
            SmtEncodingPolicy.SmtSort.Variants.RealSort => ctx.RealSort,
            SmtEncodingPolicy.SmtSort.Variants.SeqSort => SequenceSort(ctx),
            _ => ctx.MkUninterpretedSort(EncodedSortName(typeName)),
        };

    private static SeqSort SequenceSort(Context ctx) =>
        ctx.MkSeqSort(ctx.MkUninterpretedSort(EncodedSortName("ListElement")));

    private static string EncodedSortName(string typeName) => OpaqueSortPrefix + typeName;

    internal static string TypeNameForOpaqueSort(Sort sort)
    {
        var name = sort.Name.ToString();
        return name.StartsWith(OpaqueSortPrefix, StringComparison.Ordinal)
            ? name[OpaqueSortPrefix.Length..]
            : name;
    }

    public const decimal DecimalCoefficientBound = 79228162514264337593543950335m;

    public static (decimal Min, decimal Max)? DecimalDomain(string typeName) =>
        SmtEncodingPolicyFunctions.HasDecimalDomain(typeName)
            ? (-DecimalCoefficientBound, DecimalCoefficientBound)
            : null;

    public const string RealRangeName = "Decimal";

    public static bool IsTimelineName(string typeName) => SmtEncodingPolicyFunctions.IsTimeline(typeName);

    public static (long Min, long Max)? TemporalDomain(string typeName) =>
        SmtEncodingPolicyFunctions.TimelineOf(typeName) switch
        {
            Timeline.EpochTicks => (System.DateTime.MinValue.Ticks - UnixEpochTicks, System.DateTime.MaxValue.Ticks - UnixEpochTicks),
            Timeline.EpochDays => (DateOnly.MinValue.DayNumber - UnixEpochDayNumber, DateOnly.MaxValue.DayNumber - UnixEpochDayNumber),
            Timeline.MidnightTicks => (TimeOnly.MinValue.Ticks, TimeOnly.MaxValue.Ticks),
            _ => null,
        };

    internal static readonly long UnixEpochTicks =
        new System.DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

    internal static readonly int UnixEpochDayNumber = new DateOnly(1970, 1, 1).DayNumber;

    public static Expr Zero(Context ctx, Sort sort)
    {
        if (sort == ctx.IntSort) return ctx.MkInt(0);
        if (sort == ctx.RealSort) return ctx.MkReal(0);
        if (sort == ctx.BoolSort) return ctx.MkFalse();
        throw new InvalidOperationException($"no canonical zero for sort {sort}");
    }
}
