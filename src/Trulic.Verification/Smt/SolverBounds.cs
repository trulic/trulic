using System;
using System.Globalization;
using System.Threading;
using Microsoft.Z3;

namespace Trulic.Verification.Smt;

/// <summary>
/// The single owner of the bound every Z3 query in the discharge cluster runs
/// under, and the only place the cluster makes a solver. A query that exceeds
/// the bound returns <see cref="Status.UNKNOWN"/>, which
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
/// Neither bound is a guarantee: Z3 enforces both at the same checkpoints, so a
/// phase that does not checkpoint escapes both, and the query does not return at
/// all (#716).
/// <para>
/// Creation and bounding are one operation on purpose. While they were two, a
/// gate could only count bounding CALLS against creations, and two calls on one
/// solver excused an unbounded neighbour. A caller cannot now hold a solver this
/// type did not bound.
/// </para>
/// <c>SolverBoundsTests</c> re-measures the headroom under
/// <see cref="DefaultRlimit"/>, that the bound still bites, that both factories
/// install the parameters, and that the backstop stays clear of what a full
/// rlimit costs.
/// </remarks>
internal static class SolverBounds
{
    private static readonly AsyncLocal<Action<Context, SolverExperimentTarget>?> ExperimentSetup = new();

    /// <summary>
    /// Work units a single query may consume — a budget, not a conversion from
    /// a duration. The units a second of solving buys vary by query family, so
    /// the constant makes no promise about any program that decides close to a
    /// wall-clock cap.
    /// <c>SolverBoundsTests.TheDefaultBound_HasHeadroomOverTheHeaviestQueryShape</c>
    /// re-measures the headroom over a synthetic pigeonhole instance, which
    /// stands in for the corpus because it costs far more than any query the
    /// corpus discharges.
    /// </summary>
    public const uint DefaultRlimit = 2_000_000;

    /// <summary>
    /// Wall-clock backstop for the phases rlimit does not meter. Reaching it
    /// means a query is slow rather than merely expensive, so it is set far
    /// enough above the cost of a full <see cref="DefaultRlimit"/> that a
    /// contended runner still has the resource bound decide first.
    /// <c>SolverBoundsTests.TheBackstop_StaysClearOfWhatAFullRlimitCosts</c>
    /// re-measures that separation on one query shape.
    /// <para>
    /// It is NOT a cap on how long a query can take. Z3 tests this parameter at
    /// the same checkpoints as rlimit, so a phase that reaches no checkpoint
    /// escapes it, and the query runs without end — a high-degree polynomial
    /// does exactly that (#716). Bounding that needs a watchdog outside the
    /// process, not a solver parameter. Do not lower this constant to chase it:
    /// the backstop never fires on that family, and a lower value only returns
    /// verdicts to the wall clock (#649).
    /// </para>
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

    /// <summary>A <see cref="Solver"/> that is bounded before any caller sees it.</summary>
    public static Solver NewSolver(Context ctx, uint rlimitOverride = 0)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var solver = ctx.MkSolver();
        if (ExperimentSetup.Value is { } setup)
        {
            var target = new SolverExperimentTarget(solver);
            setup(ctx, target);
            solver = target.Solver;
        }
        using var p = Bounds(ctx, rlimitOverride);
        solver.Parameters = p;
        return solver;
    }

    /// <summary>Replaces solver construction within one benchmark or test scope.</summary>
    internal static IDisposable UseSolverSetupForExperiment(
        Action<Context, SolverExperimentTarget> setup)
    {
        ArgumentNullException.ThrowIfNull(setup);

        var previous = ExperimentSetup.Value;
        ExperimentSetup.Value = setup;
        return new ExperimentScope(previous);
    }

    internal sealed class SolverExperimentTarget(Solver solver)
    {
        internal Solver Solver = solver;

        public void Replace(Solver replacement)
        {
            ArgumentNullException.ThrowIfNull(replacement);
            Solver.Dispose();
            Solver = replacement;
        }
    }

    /// <summary>An <see cref="Optimize"/> that is bounded before any caller sees it.</summary>
    public static Optimize NewOptimize(Context ctx, uint rlimitOverride = 0)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var optimize = ctx.MkOptimize();
        using var p = Bounds(ctx, rlimitOverride);
        optimize.Parameters = p;
        return optimize;
    }

    /// <summary>
    /// Both bounds, in one parameter set. The single site that names them, so a
    /// dropped parameter cannot survive on the other factory.
    /// </summary>
    internal static Params Bounds(Context ctx, uint rlimitOverride = 0)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        var p = ctx.MkParams();
        p.Add("rlimit", EffectiveRlimit(rlimitOverride));
        p.Add("timeout", BackstopTimeoutMs);
        return p;
    }

    private sealed class ExperimentScope(
        Action<Context, SolverExperimentTarget>? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            ExperimentSetup.Value = previous;
            _disposed = true;
        }
    }
}
