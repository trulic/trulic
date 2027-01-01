using System;
using Trulic.Verification.SolverPolicy;

namespace Trulic.Verification.Smt;

internal static class SolverUnknown
{
    public static VerificationFailureReason Classify(string? reasonUnknown) =>
        SolverPolicyFunctions.ClassifyUnknown(
            reasonUnknown?.Contains("timeout", StringComparison.OrdinalIgnoreCase) == true,
            reasonUnknown?.Contains("cancel", StringComparison.OrdinalIgnoreCase) == true,
            reasonUnknown?.Contains("resource", StringComparison.OrdinalIgnoreCase) == true) switch
        {
            UnknownReason.TimeoutInDischarge => VerificationFailureReason.TimeoutInDischarge,
            UnknownReason.SolverIncomplete => VerificationFailureReason.SolverIncomplete,
            _ => throw new InvalidOperationException("Unmapped solver reason."),
        };

    public static string Describe(string? reasonUnknown) =>
        string.IsNullOrEmpty(reasonUnknown) ? string.Empty : $" ({reasonUnknown})";
}
