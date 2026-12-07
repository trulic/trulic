using System;

namespace Trulic.Verification.Smt;

internal static class SolverUnknown
{
    public static VerificationFailureReason Classify(string? reasonUnknown) =>
        IsTransient(reasonUnknown)
            ? VerificationFailureReason.TimeoutInDischarge
            : VerificationFailureReason.SolverIncomplete;

    public static bool IsTransient(string? reasonUnknown)
    {
        if (string.IsNullOrEmpty(reasonUnknown)) return false;
        return reasonUnknown.Contains("timeout", StringComparison.OrdinalIgnoreCase)
            || reasonUnknown.Contains("cancel", StringComparison.OrdinalIgnoreCase)
            || reasonUnknown.Contains("resource", StringComparison.OrdinalIgnoreCase);
    }

    public static string Describe(string? reasonUnknown) =>
        string.IsNullOrEmpty(reasonUnknown) ? string.Empty : $" ({reasonUnknown})";
}
