using System;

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
        OverflowException => DefectKind.ArithmeticOverflow,
        DivideByZeroException => DefectKind.DivisionByZero,
        _ => null,
    };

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
