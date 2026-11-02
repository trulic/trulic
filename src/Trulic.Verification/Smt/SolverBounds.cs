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
/// The primary bound is <c>rlimit</c>, a count of solver work, and not the wall-clock
/// <c>timeout</c> parameter. Wall clock makes a verdict a function of how much
/// CPU the machine happened to give the process, so a contended runner reports
/// <c>Unverified</c> where an idle one reports <c>Verified</c> (#649). rlimit is
/// load-independent, so the same query decides the same way everywhere.
/// <see cref="BackstopTimeoutMs"/> stays as a second bound because rlimit does
/// not meter every phase Z3 can spend time in; it must never be the bound that
/// decides, because a verdict the wall clock settles is load-dependent again.
/// Z3 enforces both internal bounds at the same checkpoints. The worker-process
/// watchdog terminates a phase that escapes both (#716).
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
    private static readonly AsyncLocal<SolverExperiment?> Experiment = new();
    private static readonly AsyncLocal<CancellationToken> ExecutionCancellation = new();
    private static readonly AsyncLocal<TimeSpan?> WatchdogOverride = new();
    private static readonly AsyncLocal<int> WorkerDelayOverride = new();
    private static readonly AsyncLocal<Action?> WorkerStartObserver = new();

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
    /// Z3 tests this parameter at the same checkpoints as rlimit. The parent
    /// process also uses this value as a watchdog deadline, so an uncooperative
    /// native check cannot outlive it (#716). Do not lower this constant: a
    /// shorter wall-clock bound makes verdicts depend on machine load (#649).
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

    /// <summary>A <see cref="Solver"/> that is bounded before any caller sees it.
    /// With <paramref name="coreFallback"/>, a check the default strategy
    /// spends the whole resource limit on is asked once more of the SMT core
    /// (<see cref="SmtWorkerRequest.CoreFallback"/>).</summary>
    public static BoundedSolver NewSolver(Context ctx, uint rlimitOverride = 0, bool coreFallback = false)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        return new BoundedSolver(
            ctx, ctx.MkSolver(), EffectiveRlimit(rlimitOverride), Experiment.Value, coreFallback);
    }

    /// <summary>Replaces solver construction within one benchmark or test scope.</summary>
    internal static IDisposable UseSimplifierForExperiment(string simplifier)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(simplifier);
        var previous = Experiment.Value;
        Experiment.Value = new SolverExperiment(simplifier, []);
        return new ExperimentScope(previous);
    }

    internal static IDisposable UseInitialValuesForExperiment(
        params SmtInitialValue[] initialValues)
    {
        ArgumentNullException.ThrowIfNull(initialValues);
        var previous = Experiment.Value;
        Experiment.Value = new SolverExperiment(null, initialValues);
        return new ExperimentScope(previous);
    }

    /// <summary>An <see cref="Optimize"/> that is bounded before any caller sees it.</summary>
    public static BoundedOptimize NewOptimize(Context ctx, uint rlimitOverride = 0)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        return new BoundedOptimize(ctx, ctx.MkSolver(), EffectiveRlimit(rlimitOverride));
    }

    internal static CancellationToken CancellationToken => ExecutionCancellation.Value;

    internal static TimeSpan WatchdogTimeout =>
        WatchdogOverride.Value ?? TimeSpan.FromMilliseconds(BackstopTimeoutMs);

    internal static int WorkerDelayForTests => WorkerDelayOverride.Value;

    internal static Action? WorkerStartObserverForTests => WorkerStartObserver.Value;

    internal static IDisposable UseExecutionCancellation(CancellationToken cancellationToken)
    {
        var previous = ExecutionCancellation.Value;
        ExecutionCancellation.Value = cancellationToken;
        return new CallbackScope(() => ExecutionCancellation.Value = previous);
    }

    internal static IDisposable UseWatchdogTimeoutForTests(TimeSpan timeout)
    {
        var previous = WatchdogOverride.Value;
        WatchdogOverride.Value = timeout;
        return new CallbackScope(() => WatchdogOverride.Value = previous);
    }

    internal static IDisposable UseWorkerDelayForTests(TimeSpan delay)
    {
        var previous = WorkerDelayOverride.Value;
        WorkerDelayOverride.Value = checked((int)delay.TotalMilliseconds);
        return new CallbackScope(() => WorkerDelayOverride.Value = previous);
    }

    /// <summary>
    /// Inside the returned scope, <paramref name="observer"/> runs when a check
    /// in this async flow has rented its worker.
    /// </summary>
    internal static IDisposable ObserveWorkerStartsForTests(Action observer)
    {
        var previous = WorkerStartObserver.Value;
        WorkerStartObserver.Value = observer;
        return new CallbackScope(() => WorkerStartObserver.Value = previous);
    }

    internal static Solver NewNativeWorkerSolver(Context ctx, uint rlimit, uint timeoutMs)
    {
        var solver = ctx.MkSolver();
        using var parameters = WorkerBounds(ctx, rlimit, timeoutMs);
        solver.Parameters = parameters;
        return solver;
    }

    internal static Optimize NewNativeWorkerOptimize(Context ctx, uint rlimit, uint timeoutMs)
    {
        var optimize = ctx.MkOptimize();
        using var parameters = WorkerBounds(ctx, rlimit, timeoutMs);
        optimize.Parameters = parameters;
        return optimize;
    }

    internal static Solver NewParsingSolver(Context ctx) => ctx.MkSolver();

    private static Params WorkerBounds(Context ctx, uint rlimit, uint timeoutMs)
    {
        var parameters = ctx.MkParams();
        parameters.Add("rlimit", rlimit);
        parameters.Add("timeout", timeoutMs);
        return parameters;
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

    private sealed class ExperimentScope(SolverExperiment? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            Experiment.Value = previous;
            _disposed = true;
        }
    }

    private sealed class CallbackScope(Action onDispose) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            onDispose();
            _disposed = true;
        }
    }
}

internal sealed record SolverExperiment(
    string? Simplifier,
    IReadOnlyList<SmtInitialValue> InitialValues);

internal sealed record SmtInitialValue(string Expression, string Value);
