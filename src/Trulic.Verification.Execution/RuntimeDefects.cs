using System;
using System.Numerics;
using Trulic.Runtime;

namespace Trulic.Verification;

public enum DefectKind
{
    ArithmeticOverflow,

    DivisionByZero,
    OutOfBoundsIndex,
    NonRepresentableConversion,
}

public static class RuntimeDefects
{
    public static DefectKind? KindOf(Exception raised) => raised switch
    {
        ArgumentOutOfRangeException { ParamName: "index", TargetSite.DeclaringType: { IsGenericType: true } site }
            when site.GetGenericTypeDefinition() == typeof(TrulicList<>) => DefectKind.OutOfBoundsIndex,
        DivideByZeroException => DefectKind.DivisionByZero,
        OverflowException or InvalidOperationException when FromExactConversion(raised) => DefectKind.NonRepresentableConversion,
        OverflowException when FromHostNumber(raised) || FromBigInteger(raised) => DefectKind.NonRepresentableConversion,
        OverflowException => DefectKind.ArithmeticOverflow,
        _ => null,
    };

    /// <summary>The sentence a row carries for the defect <paramref name="kind"/> that <paramref name="raised"/> is:
    /// the language's own, never the host's.</summary>
    internal static string Text(Exception raised, DefectKind kind) => kind switch
    {
        DefectKind.DivisionByZero => "divisor is zero",
        DefectKind.NonRepresentableConversion when FromExactConversion(raised) => raised.Message,
        DefectKind.NonRepresentableConversion => "the exact value is outside the range of its number type",
        DefectKind.ArithmeticOverflow => "the result exceeds the Integer range",
        _ => raised.Message,
    };

    /// <summary>An exact Rational's big numerator cast to an Integer: the evaluator's own Integer arithmetic is checked
    /// <see cref="long"/> arithmetic, so a <see cref="BigInteger"/> narrowing is an exact conversion out of range.</summary>
    private static bool FromBigInteger(Exception raised) => raised.TargetSite?.DeclaringType == typeof(BigInteger);

    private static bool FromExactConversion(Exception raised) => raised.TargetSite?.DeclaringType == typeof(Rational);

    /// <summary>Whether the host's Decimal raised <paramref name="raised"/>: its arithmetic and conversions throw from
    /// <c>System.Decimal</c> or <c>System.Number</c>, where a checked Integer operation throws from the JIT's helper.</summary>
    private static bool FromHostNumber(Exception raised) =>
        raised.TargetSite?.DeclaringType is { } site
        && (site == typeof(decimal) || site.DeclaringType == typeof(decimal)
            || (site.Assembly == typeof(decimal).Assembly && site.FullName == "System.Number"));

    public static string Label(this DefectKind kind) =>
        VerificationPolicy.VerificationPolicyFunctions.DefectLabel(ToPolicy(kind));

    private static VerificationPolicy.DefectKind ToPolicy(DefectKind kind) => kind switch
    {
        DefectKind.ArithmeticOverflow => VerificationPolicy.DefectKind.ArithmeticOverflow,
        DefectKind.DivisionByZero => VerificationPolicy.DefectKind.DivisionByZero,
        DefectKind.OutOfBoundsIndex => VerificationPolicy.DefectKind.OutOfBoundsIndex,
        DefectKind.NonRepresentableConversion => VerificationPolicy.DefectKind.NonRepresentableConversion,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "unlabelled defect kind"),
    };
}
