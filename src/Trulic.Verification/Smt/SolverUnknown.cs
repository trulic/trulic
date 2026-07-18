using System;

namespace Trulic.Verification.Smt;

/// <summary>
/// Classifies a Z3 solver's <c>reason-unknown</c> string into the verification
/// failure reason it should carry. Every <c>solver.Check()</c> site that maps
/// <see cref="Microsoft.Z3.Status.UNKNOWN"/> onto an <c>Unverified</c> row
/// routes through here so the timeout / genuine-incompleteness split is decided
/// in one place rather than each generator hard-coding
/// <see cref="VerificationFailureReason.TimeoutInDischarge"/> (#482).
/// </summary>
internal static class SolverUnknown
{
    /// <summary>
    /// <see cref="VerificationFailureReason.TimeoutInDischarge"/> when Z3
    /// aborted under a resource / time / cancellation bound (transient,
    /// retriable); <see cref="VerificationFailureReason.SolverIncomplete"/>
    /// otherwise (the solver genuinely could not decide the goal).
    /// </summary>
    public static VerificationFailureReason Classify(string? reasonUnknown) =>
        IsTransient(reasonUnknown)
            ? VerificationFailureReason.TimeoutInDischarge
            : VerificationFailureReason.SolverIncomplete;

    /// <summary>
    /// Whether the reason names a resource / time bound rather than a genuine
    /// inability to decide. Z3 reports <c>"timeout"</c> and <c>"canceled"</c>
    /// for the wall-clock <c>timeout</c> parameter and
    /// <c>"(resource limits reached)"</c> / <c>"max. resource limit exceeded"</c>
    /// for <c>rlimit</c>; genuine incompleteness reads as
    /// <c>"smt tactic failed to show goal to be sat/unsat"</c>,
    /// <c>"incomplete"</c>, or similar. Matched case-insensitively on the
    /// stable substrings so a phrasing tweak across Z3 versions still classifies.
    /// </summary>
    public static bool IsTransient(string? reasonUnknown)
    {
        if (string.IsNullOrEmpty(reasonUnknown)) return false;
        return reasonUnknown.Contains("timeout", StringComparison.OrdinalIgnoreCase)
            || reasonUnknown.Contains("cancel", StringComparison.OrdinalIgnoreCase)
            || reasonUnknown.Contains("resource", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A parenthesised suffix naming the reason for a "solver returned unknown"
    /// message — <c>" (reason)"</c> — or the empty string when Z3 supplied none,
    /// so a message never renders a bare <c>()</c>.
    /// </summary>
    public static string Describe(string? reasonUnknown) =>
        string.IsNullOrEmpty(reasonUnknown) ? string.Empty : $" ({reasonUnknown})";
}
