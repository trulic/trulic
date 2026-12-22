using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.Z3;
using Trulic.Verification.Smt.Ir;
using Trulic.Verification.Smt.Internal;
using ArithExpr = Trulic.Verification.Smt.Ir.ArithExpr;
using BoolExpr = Trulic.Verification.Smt.Ir.BoolExpr;
using Context = Trulic.Verification.Smt.Ir.Context;
using Expr = Trulic.Verification.Smt.Ir.Expr;
using IrSolver = Trulic.Verification.Smt.Ir.Solver;

namespace Trulic.Verification.Smt;

internal enum CrossCheckOutcome
{
    Agreed,
    Disagreed,
    Inconclusive,
}

internal sealed class BoundedSolver : IDisposable
{
    private readonly IrSolver _builder;
    private readonly uint _rlimit;
    private readonly Context _context;
    private readonly SolverExperiment? _experiment;
    private readonly bool _coreFallback;
    private CancellationTokenSource? _disposeCancellation;
    private List<(BoolExpr Constraint, BoolExpr Literal)>? _tracked;
    private Stack<int>? _trackedFloors;
    private SmtWorkerResponse? _last;
    private int _disposed;

    internal BoundedSolver(
        Context context,
        IrSolver builder,
        uint rlimit,
        SolverExperiment? experiment,
        bool coreFallback = false)
    {
        _context = context;
        _builder = builder;
        _rlimit = rlimit;
        _experiment = experiment;
        _coreFallback = coreFallback;
    }

    public string ReasonUnknown => _last?.ReasonUnknown ?? string.Empty;

    public RemoteModel Model => _last is { Status: Status.SATISFIABLE } response
        ? new RemoteModel(response)
        : throw new InvalidOperationException("A model is available only after a satisfiable check.");

    public IReadOnlyList<string> UnsatCore => _last?.UnsatCore ?? Array.Empty<string>();

    public void Assert(BoolExpr constraint) => _builder.Assert(constraint);

    public void Assert(params BoolExpr[] constraints) => _builder.Assert(constraints);

    public void Track(BoolExpr constraint, BoolExpr trackingLiteral) =>
        (_tracked ??= new List<(BoolExpr, BoolExpr)>()).Add((constraint, trackingLiteral));

    public void Push()
    {
        _builder.Push();
        (_trackedFloors ??= new Stack<int>()).Push(_tracked?.Count ?? 0);
    }

    public void Pop()
    {
        _builder.Pop();
        var floor = _trackedFloors!.Pop();
        if (_tracked is not null)
            _tracked.RemoveRange(floor, _tracked.Count - floor);
    }

    public Status Check() => Check(Array.Empty<Expr>(), needBindings: true);

    public Status Check(params Expr[] evaluations) => Check(evaluations, needBindings: true);

    internal Status Check(Expr[] evaluations, bool needBindings)
    {
        _last = null;
        VerificationWork.Current.Value?.Count("query");
        var assertionsList = _builder.AssertionList;
        var hasTracked = _tracked is { Count: > 0 };

        var solverMode = SolverBounds.EffectiveSolverMode;

        // O(1) decision path for the internal pure-C# solver:
        // skips immediately in Z3-only mode, or on tracked assertions, experiments, or test worker hooks.
        var canTryInternal = solverMode != InternalSolverMode.Z3Only
            && !hasTracked
            && _experiment is null
            && SolverBounds.WorkerDelayForTests <= 0
            && SolverBounds.WorkerStartObserverForTests is null;

        if (canTryInternal)
        {
            var token = _disposeCancellation is null
                ? SolverBounds.CancellationToken
                : _disposeCancellation.Token;
            if (Volatile.Read(ref _disposed) != 0)
                throw new OperationCanceledException();

            VerificationWork.Current.Value?.Count("internalAttempt");
            var internalResponse = InternalSmtSolver.TrySolve(
                assertionsList, evaluations, needBindings, token);
            if (internalResponse is not null)
            {
                VerificationWork.Current.Value?.Count("internalAnswer");
                if (solverMode == InternalSolverMode.CrossCheck)
                {
                    var z3Response = RunViaZ3(assertionsList, Array.Empty<Expr>(), needBindings: false);
                    switch (CompareCrossCheckStatus(internalResponse.Status, z3Response.Status))
                    {
                        case CrossCheckOutcome.Agreed:
                            InternalSolverStats.RecordCrossCheckAgreed();
                            break;
                        case CrossCheckOutcome.Inconclusive:
                            InternalSolverStats.RecordCrossCheckInconclusive();
                            Console.Error.WriteLine(
                                $"[trulic-smt-crosscheck] inconclusive: internal={internalResponse.Status}, z3=UNKNOWN (reason: {z3Response.ReasonUnknown})");
                            break;
                        case CrossCheckOutcome.Disagreed:
                            InternalSolverStats.RecordCrossCheckDisagreed();
                            throw new InvalidOperationException(
                                $"InternalSmtSolver disagreed with Z3! Internal={internalResponse.Status}, Z3={z3Response.Status}.\nQuery:\n{SmtLib2Emitter.EmitQuery(assertionsList)}");
                    }
                }
                _last = internalResponse;
                return _last.Status;
            }
        }

        _last = RunViaZ3(assertionsList, evaluations, needBindings);
        return _last.Status;
    }

    internal static CrossCheckOutcome CompareCrossCheckStatus(Status internalStatus, Status z3Status)
    {
        if (z3Status == Status.UNKNOWN)
            return CrossCheckOutcome.Inconclusive;
        return z3Status == internalStatus
            ? CrossCheckOutcome.Agreed
            : CrossCheckOutcome.Disagreed;
    }

    private SmtWorkerResponse RunViaZ3(
        IReadOnlyList<BoolExpr> assertionsList,
        Expr[] evaluations,
        bool needBindings)
    {
        var disposeCts = _disposeCancellation ??= CreateDisposeCts();
        using var linked = SolverBounds.CancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(SolverBounds.CancellationToken, disposeCts.Token)
            : null;
        var cancellationToken = linked?.Token ?? disposeCts.Token;

        string query;
        string[] assertions;
        SmtTrackedAssertion[] trackedAssertions;
        SmtEvaluationRequest[] requests;
        bool useQueryAssertions;
        string? canonicalUnsatQuery = null;
        var trackedCount = _tracked?.Count ?? 0;

        if (trackedCount == 0 && evaluations.Length == 0)
        {
            query = SmtLib2Emitter.EmitQuery(assertionsList);
            canonicalUnsatQuery = query;
            assertions = Array.Empty<string>();
            trackedAssertions = Array.Empty<SmtTrackedAssertion>();
            requests = Array.Empty<SmtEvaluationRequest>();
            useQueryAssertions = true;
        }
        else if (trackedCount == 0)
        {
            // Single-pass query: emit all declarations (including symbols only referenced in evaluations)
            // plus assertions ONCE; worker parses queryAssertions once and only parses evaluations!
            query = SmtLib2Emitter.EmitQuery(assertionsList, evaluations, includeReflexiveExtraAssertions: false);
            canonicalUnsatQuery = SmtLib2Emitter.EmitQuery(assertionsList);
            requests = BuildEvaluationRequests(evaluations);
            assertions = Array.Empty<string>();
            trackedAssertions = Array.Empty<SmtTrackedAssertion>();
            useQueryAssertions = true;
        }
        else
        {
            var tracked = _tracked!;
            requests = BuildEvaluationRequests(evaluations);
            var extraRoots = new List<Expr>(trackedCount * 2 + evaluations.Length);
            for (var i = 0; i < trackedCount; i++)
            {
                extraRoots.Add(tracked[i].Constraint);
                extraRoots.Add(tracked[i].Literal);
            }
            extraRoots.AddRange(evaluations);
            // Emit declarations + base assertions; tracked assertions are parsed separately in worker.
            query = SmtLib2Emitter.EmitQuery(assertionsList, extraRoots, includeReflexiveExtraAssertions: false);
            assertions = Array.Empty<string>();
            trackedAssertions = new SmtTrackedAssertion[trackedCount];
            for (var i = 0; i < trackedCount; i++)
            {
                trackedAssertions[i] = new SmtTrackedAssertion(
                    SmtLib2Emitter.EmitExpr(tracked[i].Constraint),
                    SmtLib2Emitter.EmitExpr(tracked[i].Literal));
            }
            useQueryAssertions = true;
        }

        return SmtWorkerProtocol.Run(
            query, _rlimit, assertions, trackedAssertions, requests,
            experiment: _experiment,
            coreFallback: _coreFallback,
            useQueryAssertions: useQueryAssertions,
            canonicalUnsatQuery: canonicalUnsatQuery,
            needBindings: needBindings,
            cancellationToken: cancellationToken);
    }

    private CancellationTokenSource CreateDisposeCts()
    {
        var cts = new CancellationTokenSource();
        if (Volatile.Read(ref _disposed) != 0)
            cts.Cancel();
        return cts;
    }

    private static SmtEvaluationRequest[] BuildEvaluationRequests(Expr[] evaluations)
    {
        if (evaluations.Length == 0) return Array.Empty<SmtEvaluationRequest>();
        var list = new List<SmtEvaluationRequest>(evaluations.Length);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < evaluations.Length; i++)
        {
            var key = evaluations[i].ToString();
            if (!seen.Add(key)) continue;
            var smtExpr = SmtLib2Emitter.EmitExpr(evaluations[i]);
            list.Add(new SmtEvaluationRequest(key, $"__trulic_eval_{i}", smtExpr, evaluations[i].Sort.ToString()));
        }
        return list.ToArray();
    }

    public override string ToString() => _builder.ToString();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        var cts = _disposeCancellation;
        if (cts is not null)
        {
            cts.Cancel();
            cts.Dispose();
        }
        _builder.Dispose();
    }
}

/// <summary>
/// Thin adapter kept for direct native <see cref="Microsoft.Z3.Context"/> callers (such as
/// <c>ProofDischargeBenchmarks.RunBareExportedQuery</c> parsing pre-exported <c>.smt2</c> files).
/// </summary>
internal sealed class NativeBoundedSolver : IDisposable
{
    private readonly Microsoft.Z3.Solver _builder;
    private readonly uint _rlimit;
    private readonly SolverExperiment? _experiment;
    private readonly bool _coreFallback;
    private readonly CancellationTokenSource _disposeCancellation = new();
    private SmtWorkerResponse? _last;
    private int _disposed;

    internal NativeBoundedSolver(
        Microsoft.Z3.Solver builder,
        uint rlimit,
        SolverExperiment? experiment,
        bool coreFallback = false)
    {
        _builder = builder;
        _rlimit = rlimit;
        _experiment = experiment;
        _coreFallback = coreFallback;
    }

    public void Assert(params Microsoft.Z3.BoolExpr[] constraints) => _builder.Assert(constraints);

    public Status Check()
    {
        _last = null;
        var query = _builder.ToString();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            SolverBounds.CancellationToken, _disposeCancellation.Token);
        VerificationWork.Current.Value?.Count("query");
        _last = SmtWorkerProtocol.Run(
            query, _rlimit, Array.Empty<string>(), Array.Empty<SmtTrackedAssertion>(),
            Array.Empty<SmtEvaluationRequest>(),
            experiment: _experiment,
            coreFallback: _coreFallback,
            useQueryAssertions: true,
            canonicalUnsatQuery: query,
            needBindings: false,
            cancellationToken: cancellation.Token);
        return _last.Status;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _disposeCancellation.Cancel();
        _builder.Dispose();
        _disposeCancellation.Dispose();
    }
}

internal sealed class RemoteModel
{
    private readonly IReadOnlyDictionary<string, string> _evaluations;

    internal RemoteModel(SmtWorkerResponse response)
    {
        _evaluations = response.Evaluations;
        Bindings = response.Bindings;
    }

    public IReadOnlyList<SmtModelBinding> Bindings { get; }

    public string Eval(Expr expression) =>
        _evaluations.TryGetValue(expression.ToString(), out var value)
            ? value
            : throw new InvalidOperationException(
                $"The expression `{expression}` was not registered before the SMT check.");
}

internal sealed class BoundedOptimize : IDisposable
{
    private readonly Context _context;
    private readonly IrSolver _assertions;
    private readonly uint _rlimit;
    private readonly CancellationTokenSource _disposeCancellation = new();
    private readonly List<SmtObjectiveRequest> _objectives = new();
    private readonly List<ArithExpr> _objectiveExpressions = new();
    private SmtWorkerResponse? _last;
    private int _disposed;

    internal BoundedOptimize(Context context, IrSolver assertions, uint rlimit)
    {
        _context = context;
        _assertions = assertions;
        _rlimit = rlimit;
    }

    public string ReasonUnknown => _last?.ReasonUnknown ?? string.Empty;

    public void Assert(params BoolExpr[] constraints) => _assertions.Assert(constraints);

    public BoundedObjective MkMaximize(ArithExpr expression) => Add(expression, maximize: true);

    public BoundedObjective MkMinimize(ArithExpr expression) => Add(expression, maximize: false);

    public Status Check()
    {
        _last = null;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            SolverBounds.CancellationToken, _disposeCancellation.Token);
        var query = SmtLib2Emitter.EmitQuery(
            _assertions.AssertionList,
            _objectiveExpressions,
            includeReflexiveExtraAssertions: false);
        VerificationWork.Current.Value?.Count("query");
        _last = SmtWorkerProtocol.Run(
            query, _rlimit,
            Array.Empty<string>(),
            Array.Empty<SmtTrackedAssertion>(), Array.Empty<SmtEvaluationRequest>(), _objectives,
            useQueryAssertions: true,
            needBindings: false,
            cancellationToken: cancellation.Token);
        return _last.Status;
    }

    internal string Bound(int index)
    {
        if (_last is null || index >= _last.ObjectiveBounds.Count)
            throw new InvalidOperationException("An objective bound is available only after the optimize check.");
        return _last.ObjectiveBounds[index];
    }

    private BoundedObjective Add(ArithExpr expression, bool maximize)
    {
        var index = _objectives.Count;
        _objectiveExpressions.Add(expression);
        _objectives.Add(new SmtObjectiveRequest(
            expression.ToString(), expression.Sort.ToString(), maximize));
        return new BoundedObjective(this, index, maximize);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _disposeCancellation.Cancel();
        _assertions.Dispose();
        _disposeCancellation.Dispose();
    }
}

internal sealed class BoundedObjective(BoundedOptimize owner, int index, bool maximize)
{
    public string Upper => maximize
        ? owner.Bound(index)
        : throw new InvalidOperationException("The objective is a minimum.");

    public string Lower => !maximize
        ? owner.Bound(index)
        : throw new InvalidOperationException("The objective is a maximum.");
}

internal static class IrSolverExtensions
{
    public static Status Check(this IrSolver solver)
    {
        using var bounded = SolverBounds.NewSolver(solver.Context);
        foreach (var a in solver.AssertionList) bounded.Assert(a);
        return bounded.Check();
    }
}
