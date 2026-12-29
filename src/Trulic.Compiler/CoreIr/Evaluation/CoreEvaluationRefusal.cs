using System;

namespace Trulic.Compiler.CoreIr.Evaluation;

/// <summary>
/// The evaluator met a construct it does not run, or a run spent its step or call-depth budget. It never guesses: the
/// run that throws this has no result, and its caller runs the row another way (ADR-0049). No frame the evaluator
/// interprets catches it, the way a C# <c>catch</c> of the emitted code would catch a domain exception.
/// </summary>
internal sealed class CoreEvaluationRefusal : Exception
{
    public CoreEvaluationRefusal(string reason)
        : base(reason)
    {
        Reason = reason;
    }

    public string Reason { get; }

    internal bool ResourceLimit { get; init; }

    /// <summary>What <paramref name="exception"/> tells an author: a refusal is a sentence of its own, and any other
    /// exception needs its type to be read.</summary>
    internal static string Told(Exception exception) =>
        exception is CoreEvaluationRefusal refusal ? refusal.Reason : $"{exception.GetType().Name}: {exception.Message}";

    /// <summary>Whether <paramref name="exception"/> or an exception it wraps is a refusal.</summary>
    public static CoreEvaluationRefusal? Within(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
            if (current is CoreEvaluationRefusal refusal)
                return refusal;
        return null;
    }
}

/// <summary>The work one run of the evaluator may do: a step budget, a call-depth budget, and the run's cancellation.</summary>
internal sealed class CoreEvaluationBudget
{
    public const long DefaultSteps = 5_000_000;

    public const int DefaultCallDepth = 200;

    private long _steps;
    private int _depth;

    public CoreEvaluationBudget(long maxSteps = DefaultSteps, int maxCallDepth = DefaultCallDepth)
    {
        MaxSteps = maxSteps;
        MaxCallDepth = maxCallDepth;
    }

    internal long Steps => _steps;

    internal bool HasRoom(long steps) => _steps + steps <= MaxSteps && _depth < MaxCallDepth;

    public long MaxSteps { get; }

    internal Func<int, bool>? AllowsDecimalGrid { get; init; }

    internal bool ChargeExpansion { get; init; }

    // One expression can allocate a whole collection before the interpreter takes another step.
    internal void Expand(long count)
    {
        if (!ChargeExpansion || count <= 0) return;
        if (count > MaxSteps - _steps)
            throw new CoreEvaluationRefusal($"the expansion exceeds the budget of {MaxSteps} steps") { ResourceLimit = true };
        AddSteps(count);
    }

    public int MaxCallDepth { get; }

    public System.Threading.CancellationToken CancellationToken { get; set; }

    /// <summary>Counts one step of the run, and refuses once the budget is spent.</summary>
    public void Step()
    {
        if (++_steps > MaxSteps)
            throw new CoreEvaluationRefusal($"the run spent its budget of {MaxSteps} steps") { ResourceLimit = true };
        if ((_steps & 0x3FF) == 0)
            CancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Counts <paramref name="count"/> steps at once, refusing if the budget is spent.</summary>
    public void AddSteps(long count)
    {
        if (count <= 0)
            return;
        _steps += count;
        if (_steps > MaxSteps)
            throw new CoreEvaluationRefusal($"the run spent its budget of {MaxSteps} steps") { ResourceLimit = true };
        CancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Enters a call, and refuses past the call-depth budget or when the thread's stack runs low.</summary>
    public void Enter()
    {
        if (++_depth > MaxCallDepth)
        {
            _depth--;
            throw new CoreEvaluationRefusal($"the run passed its call-depth budget of {MaxCallDepth}") { ResourceLimit = true };
        }
        try
        {
            System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        }
        catch (InsufficientExecutionStackException)
        {
            _depth--;
            throw new CoreEvaluationRefusal("the run ran low on stack") { ResourceLimit = true };
        }
    }

    public void Exit() => _depth--;

    public void Reset()
    {
        _steps = 0;
        _depth = 0;
    }
}
