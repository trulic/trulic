using System;
using System.Globalization;
using Microsoft.Z3;

namespace Trulic.Verification.Smt;

/// <summary>
/// The single owner of the bound every Z3 query in the discharge cluster runs
/// under. A query that exceeds it returns <see cref="Status.UNKNOWN"/>, which
/// <see cref="SolverUnknown"/> classifies as
/// <see cref="VerificationFailureReason.TimeoutInDischarge"/>.
/// </summary>
/// <remarks>
/// The bound is <c>rlimit</c>, a count of solver work, and not the wall-clock
/// <c>timeout</c> parameter. Wall clock makes a verdict a function of how much
/// CPU the machine happened to give the process, so a contended runner reports
/// <c>Unverified</c> where an idle one reports <c>Verified</c> (#649). rlimit is
/// load-independent, so the same query decides the same way everywhere.
/// <see cref="BackstopTimeoutMs"/> stays as a second bound because rlimit does
/// not meter every phase Z3 can spend time in; it must never be the bound that
/// decides, because a verdict the wall clock settles is load-dependent again.
/// <c>SolverBoundsTests</c> re-measures the headroom under
/// <see cref="DefaultRlimit"/>, that the bound still bites, and that the
/// backstop stays clear of what a full rlimit costs.
/// </remarks>
internal static class SolverBounds
{
    /// <summary>
    /// Work units a single query may consume — a budget, not a conversion from
    /// a duration. The units a second of solving buys vary by query family, so
    /// the constant makes no promise about any program that decides close to a
    /// wall-clock cap. <c>SolverBoundsTests</c> re-measures the headroom over
    /// the heaviest query shape the corpus discharges.
    /// </summary>
    public const uint DefaultRlimit = 2_000_000;

    /// <summary>
    /// Wall-clock backstop for the phases rlimit does not meter. Reaching it
    /// means something is wedged rather than merely slow, so it is set far
    /// enough above the cost of a full <see cref="DefaultRlimit"/> that a
    /// contended runner still has the resource bound decide first.
    /// <c>SolverBoundsTests.TheBackstop_StaysClearOfWhatAFullRlimitCosts</c>
    /// re-measures that separation and names the contention it holds up to.
    /// </summary>
    public const uint BackstopTimeoutMs = 300_000;

    /// <summary>
    /// Overrides <see cref="DefaultRlimit"/> when set to a positive integer. For
    /// calibrating the constant and for diagnosing a solver that reaches it; the
    /// default is what CI and every ordinary run use.
    /// </summary>
    public const string RlimitOverrideVariable = "TRULIC_SMT_RLIMIT";

    /// <summary>
    /// The bound in force: <paramref name="rlimitOverride"/> when positive (tests
    /// pass a tiny value to force <see cref="Status.UNKNOWN"/> reproducibly), else
    /// the <see cref="RlimitOverrideVariable"/> environment value, else
    /// <see cref="DefaultRlimit"/>.
    /// </summary>
    public static uint EffectiveRlimit(uint rlimitOverride = 0) =>
        ResolveRlimit(rlimitOverride, Environment.GetEnvironmentVariable(RlimitOverrideVariable));

    /// <summary>
    /// The precedence itself, over a supplied environment value. Split from
    /// <see cref="EffectiveRlimit"/> so it is testable without mutating a
    /// process-global variable that concurrent discharges read.
    /// </summary>
    internal static uint ResolveRlimit(uint rlimitOverride, string? configured)
    {
        if (rlimitOverride > 0) return rlimitOverride;

        return !string.IsNullOrWhiteSpace(configured)
            && uint.TryParse(configured, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            && parsed > 0
                ? parsed
                : DefaultRlimit;
    }

    /// <summary>Bounds <paramref name="solver"/>.</summary>
    public static void Apply(Context ctx, Solver solver, uint rlimitOverride = 0)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(solver);

        using var p = ctx.MkParams();
        p.Add("rlimit", EffectiveRlimit(rlimitOverride));
        p.Add("timeout", BackstopTimeoutMs);
        solver.Parameters = p;
    }

    /// <summary>Bounds <paramref name="optimize"/>.</summary>
    public static void Apply(Context ctx, Optimize optimize, uint rlimitOverride = 0)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(optimize);

        using var p = ctx.MkParams();
        p.Add("rlimit", EffectiveRlimit(rlimitOverride));
        p.Add("timeout", BackstopTimeoutMs);
        optimize.Parameters = p;
    }
}
