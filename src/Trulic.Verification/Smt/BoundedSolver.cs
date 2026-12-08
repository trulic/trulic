using Microsoft.Z3;

namespace Trulic.Verification.Smt;

internal sealed class BoundedSolver : IDisposable
{
    private readonly Solver _builder;
    private readonly uint _rlimit;
    private readonly Context _context;
    private readonly SolverExperiment? _experiment;
    private readonly bool _coreFallback;
    private readonly CancellationTokenSource _disposeCancellation = new();
    private readonly List<(BoolExpr Constraint, BoolExpr Literal)> _tracked = new();
    private readonly Stack<int> _trackedFloors = new();
    private SmtWorkerResponse? _last;
    private int _disposed;

    internal BoundedSolver(
        Context context,
        Solver builder,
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

    public void Assert(params BoolExpr[] constraints) => _builder.Assert(constraints);

    public void Track(BoolExpr constraint, BoolExpr trackingLiteral) =>
        _tracked.Add((constraint, trackingLiteral));

    public void Push()
    {
        _builder.Push();
        _trackedFloors.Push(_tracked.Count);
    }

    public void Pop()
    {
        _builder.Pop();
        var floor = _trackedFloors.Pop();
        _tracked.RemoveRange(floor, _tracked.Count - floor);
    }

    public void FromString(string text) => _builder.FromString(text);

    public Status Check(params Expr[] evaluations)
    {
        _last = null;
        string query;
        string[] assertions;
        SmtTrackedAssertion[] trackedAssertions;
        SmtEvaluationRequest[] requests;
        bool useQueryAssertions;
        string? canonicalUnsatQuery = null;
        if (_tracked.Count == 0 && evaluations.Length == 0)
        {
            query = _builder.ToString();
            canonicalUnsatQuery = query;
            assertions = Array.Empty<string>();
            trackedAssertions = Array.Empty<SmtTrackedAssertion>();
            requests = Array.Empty<SmtEvaluationRequest>();
            useQueryAssertions = true;
        }
        else
        {
            if (_tracked.Count == 0)
                canonicalUnsatQuery = _builder.ToString();
            requests = evaluations
                .Select((expression, index) => new SmtEvaluationRequest(
                    expression.ToString(), $"__trulic_eval_{index}", expression.ToString(), expression.Sort.ToString()))
                .DistinctBy(request => request.Key, StringComparer.Ordinal)
                .ToArray();
            using var declarationBuilder = _context.MkSolver();
            declarationBuilder.Assert(_builder.Assertions);
            foreach (var tracked in _tracked)
            {
                declarationBuilder.Assert(tracked.Constraint);
                declarationBuilder.Assert(_context.MkOr(
                    tracked.Literal, _context.MkNot(tracked.Literal)));
            }
            foreach (var evaluation in evaluations)
                declarationBuilder.Assert(_context.MkEq(evaluation, evaluation));
            query = declarationBuilder.ToString();
            assertions = _builder.Assertions.Select(assertion => assertion.ToString()).ToArray();
            trackedAssertions = _tracked.Select(tracked => new SmtTrackedAssertion(
                tracked.Constraint.ToString(), tracked.Literal.ToString())).ToArray();
            useQueryAssertions = false;
        }
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(
            SolverBounds.CancellationToken, _disposeCancellation.Token);
        _last = SmtWorkerProtocol.Run(
            query, _rlimit, assertions, trackedAssertions, requests,
            experiment: _experiment,
            coreFallback: _coreFallback,
            useQueryAssertions: useQueryAssertions,
            canonicalUnsatQuery: canonicalUnsatQuery,
            cancellationToken: cancellation.Token);
        return _last.Status;
    }

    public override string ToString() => _builder.ToString();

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
    private readonly Solver _assertions;
    private readonly uint _rlimit;
    private readonly CancellationTokenSource _disposeCancellation = new();
    private readonly List<SmtObjectiveRequest> _objectives = new();
    private readonly List<ArithExpr> _objectiveExpressions = new();
    private SmtWorkerResponse? _last;
    private int _disposed;

    internal BoundedOptimize(Context context, Solver assertions, uint rlimit)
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
        using var declarationBuilder = _context.MkSolver();
        declarationBuilder.Assert(_assertions.Assertions);
        foreach (var expression in _objectiveExpressions)
            declarationBuilder.Assert(_context.MkEq(expression, expression));
        _last = SmtWorkerProtocol.Run(
            declarationBuilder.ToString(), _rlimit,
            _assertions.Assertions.Select(assertion => assertion.ToString()).ToArray(),
            Array.Empty<SmtTrackedAssertion>(), Array.Empty<SmtEvaluationRequest>(), _objectives,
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
