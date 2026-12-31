using System;
using System.Globalization;
using System.Threading;
using Microsoft.Z3;
using IrContext = Trulic.Verification.Smt.Ir.Context;

namespace Trulic.Verification.Smt;

internal enum InternalSolverMode
{
    Default,
    Z3Only,
    CrossCheck,
}

internal static class SolverBounds
{
    private static readonly AsyncLocal<SolverExperiment?> Experiment = new();
    private static readonly AsyncLocal<CancellationToken> ExecutionCancellation = new();
    private static readonly AsyncLocal<TimeSpan?> WatchdogOverride = new();
    private static readonly AsyncLocal<uint> RlimitCeiling = new();
    private static readonly AsyncLocal<int> WorkerDelayOverride = new();
    private static readonly AsyncLocal<Action?> WorkerStartObserver = new();
    private static readonly AsyncLocal<bool> InternalSolverDisabled = new();
    private static readonly AsyncLocal<bool> InternalSolverCrossCheck = new();

    public const uint DefaultRlimit = 2_000_000;

    public const uint BackstopTimeoutMs = 300_000;

    public const string RlimitOverrideVariable = "TRULIC_SMT_RLIMIT";

    public const string SolverModeVariable = "TRULIC_SMT_SOLVER";

    private static readonly InternalSolverMode ConfiguredSolverMode =
        ResolveSolverMode(Environment.GetEnvironmentVariable(SolverModeVariable));

    internal static InternalSolverMode ResolveSolverMode(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
            return InternalSolverMode.Default;

        return configured.Trim().ToLowerInvariant() switch
        {
            "auto" or "default" or "internal" => InternalSolverMode.Default,
            "z3" => InternalSolverMode.Z3Only,
            "cross-check" or "crosscheck" => InternalSolverMode.CrossCheck,
            _ => throw new InvalidOperationException(
                $"Unknown {SolverModeVariable} value '{configured}'. Expected 'auto', 'z3', or 'cross-check'."),
        };
    }

    internal static InternalSolverMode EffectiveSolverMode
    {
        get
        {
            if (InternalSolverDisabled.Value) return InternalSolverMode.Z3Only;
            if (InternalSolverCrossCheck.Value) return InternalSolverMode.CrossCheck;
            return ConfiguredSolverMode;
        }
    }

    public static uint EffectiveRlimit(uint rlimitOverride = 0)
    {
        var resolved = ResolveRlimit(rlimitOverride, Environment.GetEnvironmentVariable(RlimitOverrideVariable));
        return RlimitCeiling.Value is > 0 and var ceiling && ceiling < resolved ? ceiling : resolved;
    }

    /// <summary>Bounds each solver request in the scope to <paramref name="ceiling"/> steps, or to the configured limit
    /// when that is lower.</summary>
    internal static IDisposable UseRlimitCeiling(uint ceiling)
    {
        var previous = RlimitCeiling.Value;
        RlimitCeiling.Value = ceiling;
        return new CallbackScope(() => RlimitCeiling.Value = previous);
    }

    internal static uint ResolveRlimit(uint rlimitOverride, string? configured)
    {
        if (rlimitOverride > 0) return rlimitOverride;

        return !string.IsNullOrWhiteSpace(configured)
            && uint.TryParse(configured, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed)
            && parsed > 0
                ? parsed
                : DefaultRlimit;
    }

    public static BoundedSolver NewSolver(IrContext ctx, uint rlimitOverride = 0, bool coreFallback = true)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        return new BoundedSolver(
            ctx, ctx.MkSolver(), EffectiveRlimit(rlimitOverride), Experiment.Value, coreFallback);
    }

    public static NativeBoundedSolver NewSolver(Context ctx, uint rlimitOverride = 0, bool coreFallback = true)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        return new NativeBoundedSolver(
            ctx.MkSolver(), EffectiveRlimit(rlimitOverride), Experiment.Value, coreFallback);
    }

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

    public static BoundedOptimize NewOptimize(IrContext ctx, uint rlimitOverride = 0)
    {
        ArgumentNullException.ThrowIfNull(ctx);

        return new BoundedOptimize(ctx, ctx.MkSolver(), EffectiveRlimit(rlimitOverride));
    }

    internal static CancellationToken CancellationToken => ExecutionCancellation.Value;

    internal static TimeSpan WatchdogTimeout =>
        WatchdogOverride.Value ?? TimeSpan.FromMilliseconds(BackstopTimeoutMs);

    internal static int WorkerDelayForTests => WorkerDelayOverride.Value;

    internal static Action? WorkerStartObserverForTests => WorkerStartObserver.Value;

    internal static bool InternalSolverDisabledForTests => InternalSolverDisabled.Value;

    internal static bool InternalSolverCrossCheckForTests => InternalSolverCrossCheck.Value;

    internal static IDisposable UseInternalSolverDisabledForTests()
    {
        var previous = InternalSolverDisabled.Value;
        InternalSolverDisabled.Value = true;
        return new CallbackScope(() => InternalSolverDisabled.Value = previous);
    }

    internal static IDisposable UseInternalSolverCrossCheckForTests()
    {
        var previous = InternalSolverCrossCheck.Value;
        InternalSolverCrossCheck.Value = true;
        return new CallbackScope(() => InternalSolverCrossCheck.Value = previous);
    }

    internal static IDisposable UseExecutionCancellation(CancellationToken cancellationToken)
    {
        var previous = ExecutionCancellation.Value;
        ExecutionCancellation.Value = cancellationToken;
        return new CallbackScope(() => ExecutionCancellation.Value = previous);
    }

    internal static IDisposable UseWorkerDelayForTests(TimeSpan delay)
    {
        var previous = WorkerDelayOverride.Value;
        WorkerDelayOverride.Value = checked((int)delay.TotalMilliseconds);
        return new CallbackScope(() => WorkerDelayOverride.Value = previous);
    }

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

    internal static Params WorkerBounds(Context ctx, uint rlimit, uint timeoutMs)
    {
        var parameters = ctx.MkParams();
        parameters.Add("rlimit", rlimit);
        parameters.Add("timeout", timeoutMs);
        return parameters;
    }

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
