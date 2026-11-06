using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Microsoft.Z3;

namespace Trulic.Verification.Smt;

internal sealed record SmtWorkerRequest(
    string Query,
    uint Rlimit,
    uint TimeoutMs,
    IReadOnlyList<string> Assertions,
    IReadOnlyList<SmtTrackedAssertion> TrackedAssertions,
    IReadOnlyList<SmtEvaluationRequest> Evaluations,
    IReadOnlyList<SmtObjectiveRequest> Objectives,
    SolverExperiment? Experiment,
    int TestDelayMs,
    bool CoreFallback = false);

internal sealed record SmtEvaluationRequest(string Key, string Symbol, string Expression, string Sort);

internal sealed record SmtTrackedAssertion(string Constraint, string Literal);

internal sealed record SmtObjectiveRequest(string Expression, string Sort, bool Maximize);

internal sealed record SmtWorkerResponse(
    Status Status,
    string? ReasonUnknown,
    IReadOnlyDictionary<string, string> Evaluations,
    IReadOnlyList<SmtModelBinding> Bindings,
    IReadOnlyList<string> UnsatCore,
    IReadOnlyList<string> ObjectiveBounds,
    string? Error = null);

internal sealed record SmtModelBinding(string Name, string Value, bool IsFunction);

internal static class SmtWorkerProtocol
{
    internal const string Mode = "--trulic-internal-smt-worker";
    internal const string TimeoutReason = "timeout: external process watchdog expired";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly SmtWorkerPool WorkerPool = new(
        Math.Max(1, Environment.ProcessorCount), Start);

    static SmtWorkerProtocol() => AppDomain.CurrentDomain.ProcessExit += (_, _) => WorkerPool.Dispose();

    public static bool TryRun(string[] arguments, out int exitCode)
    {
        if (arguments.Length == 0 || arguments[0] != Mode)
        {
            exitCode = 0;
            return false;
        }

        if (arguments.Length == 1)
        {
            RunLoop();
            exitCode = 0;
            return true;
        }

        if (arguments.Length == 3)
        {
            Handle(arguments[1], arguments[2]);
            exitCode = 0;
            return true;
        }

        exitCode = 2;
        return true;
    }

    internal static SmtWorkerResponse Run(
        string query,
        uint rlimit,
        IReadOnlyList<string> assertions,
        IReadOnlyList<SmtTrackedAssertion> trackedAssertions,
        IReadOnlyList<SmtEvaluationRequest> evaluations,
        IReadOnlyList<SmtObjectiveRequest>? objectives = null,
        SolverExperiment? experiment = null,
        bool coreFallback = false,
        CancellationToken cancellationToken = default)
    {
        var request = new SmtWorkerRequest(
            query, rlimit, SolverBounds.BackstopTimeoutMs,
            assertions, trackedAssertions,
            evaluations, objectives ?? Array.Empty<SmtObjectiveRequest>(), experiment,
            SolverBounds.WorkerDelayForTests, coreFallback);
        var directory = Path.Combine(Path.GetTempPath(), $"trulic-smt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var requestPath = Path.Combine(directory, "request.json");
        var responsePath = Path.Combine(directory, "response.json");
        File.WriteAllText(requestPath, JsonSerializer.Serialize(request, JsonOptions));

        try
        {
            using var lease = WorkerPool.Rent(cancellationToken);
            SolverBounds.WorkerStartObserverForTests?.Invoke();
            var timeout = SolverBounds.WatchdogTimeout;
            try
            {
                lease.Worker.Send(requestPath, responsePath);
                var completion = lease.Worker.ReadCompletionAsync()
                    .WaitAsync(timeout, cancellationToken).GetAwaiter().GetResult();
                if (completion is null)
                    throw new InvalidOperationException("The SMT worker exited without completion.");
            }
            catch (TimeoutException)
            {
                lease.Invalidate();
                return TimedOut();
            }
            catch
            {
                lease.Invalidate();
                throw;
            }
            if (!File.Exists(responsePath))
                throw new InvalidOperationException("The SMT worker exited without a response.");

            var response = JsonSerializer.Deserialize<SmtWorkerResponse>(
                File.ReadAllText(responsePath), JsonOptions)
                ?? throw new InvalidDataException("The SMT worker response is empty.");
            if (response.Error is not null)
                throw new InvalidOperationException($"The SMT worker failed: {response.Error}");
            return response;
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static void RunLoop()
    {
        string? line;
        while ((line = Console.ReadLine()) is not null)
        {
            var separator = line.IndexOf('\t');
            if (separator <= 0 || separator == line.Length - 1)
                return;
            Handle(line[..separator], line[(separator + 1)..]);
            Console.WriteLine("completed");
            Console.Out.Flush();
        }
    }

    private static void Handle(string requestPath, string responsePath)
    {
        try
        {
            var request = JsonSerializer.Deserialize<SmtWorkerRequest>(
                File.ReadAllText(requestPath), JsonOptions)
                ?? throw new InvalidDataException("The SMT worker request is empty.");
            File.WriteAllText(responsePath, JsonSerializer.Serialize(Execute(request), JsonOptions));
        }
        catch (Exception ex)
        {
            File.WriteAllText(responsePath, JsonSerializer.Serialize(
                new SmtWorkerResponse(
                    Status.UNKNOWN, null,
                    new Dictionary<string, string>(),
                    Array.Empty<SmtModelBinding>(),
                    Array.Empty<string>(),
                    Array.Empty<string>(),
                    ex.ToString()),
                JsonOptions));
        }
    }

    private static SmtWorkerResponse Execute(SmtWorkerRequest request)
    {
        if (request.TestDelayMs > 0)
            Thread.Sleep(request.TestDelayMs);
        using var context = new Context();
        if (request.Objectives.Count == 0)
            return ExecuteSolver(context, request);
        return ExecuteOptimize(context, request);
    }

    private static SmtWorkerResponse ExecuteSolver(Context context, SmtWorkerRequest request)
    {
        using var declarationSolver = context.MkSolver();
        declarationSolver.FromString(request.Query);
        if (!NumericEvidencePolicy.NumericEvidencePolicyFunctions.AdmitsModel(false, HasRealQuantifier(declarationSolver.Assertions), true)) return NumericEvidenceUnknown("real quantifiers require a Rational-domain rule");
        var declarations = Declarations(declarationSolver.Assertions);
        using var solver = NewSolver(context, request, declarations);
        // A check the default strategy spent the whole limit on is asked
        // once more of the SMT core, where the caller asked for it: the
        // solver starts over, and a scope opened before its assertions puts
        // Z3's combined solver on its incremental core, with a limit of its
        // own for the check. An answer it gives is Z3's, and an unknown stays
        // unknown. One check site, so the worker's checks stay countable.
        Status status;
        string? primaryUnknown = null;
        for (var core = false; ; core = true)
        {
            if (core)
            {
                solver.Reset();
                solver.Push();
            }
            AssertRequest(context, solver, request, declarations);
            status = solver.Check();
            if (core || status != Status.UNKNOWN || !request.CoreFallback || !SpentItsLimit(solver, request.Rlimit))
                break;
            primaryUnknown = solver.ReasonUnknown;
        }
        if (status == Status.SATISFIABLE && !NumericEvidencePolicy.NumericEvidencePolicyFunctions.AdmitsModel(HasAlgebraic(solver.Model), false, true))
            return NumericEvidenceUnknown("algebraic Real assignments are not Rational witnesses");
        if (status == Status.SATISFIABLE
            && declarationSolver.Assertions.Any(assertion => !solver.Model.Evaluate(assertion, true).IsTrue))
            return NumericEvidenceUnknown("the full input, refinement, path and outcome query did not validate in the model");
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var bindings = new List<SmtModelBinding>();
        if (status == Status.SATISFIABLE)
        {
            foreach (var evaluation in request.Evaluations)
            {
                var expression = ParseExpression(context, evaluation.Expression, declarations);
                values[evaluation.Key] = solver.Model.Eval(expression, true).ToString();
            }

            foreach (var declaration in solver.Model.ConstDecls)
            {
                var name = declaration.Name.ToString();
                if (name.StartsWith("__trulic_eval_", StringComparison.Ordinal)) continue;
                bindings.Add(new SmtModelBinding(
                    name, solver.Model.ConstInterp(declaration)?.ToString() ?? "?", false));
            }
            foreach (var declaration in solver.Model.FuncDecls)
            {
                var interpretation = solver.Model.FuncInterp(declaration);
                bindings.Add(new SmtModelBinding(
                    declaration.Name.ToString(), Render(interpretation), true));
            }
        }

        return new SmtWorkerResponse(
            status,
            status == Status.UNKNOWN
                ? (primaryUnknown is null ? solver.ReasonUnknown : primaryUnknown + "; SMT core: " + solver.ReasonUnknown) : null,
            values,
            bindings,
            solver.UnsatCore.Select(expression => expression.ToString()).ToArray(),
            Array.Empty<string>());
    }

    /// <summary>
    /// Whether <paramref name="solver"/>'s unknown is the resource limit
    /// spent, not a question it cannot decide. Z3's default strategy for a
    /// linear integer query whose every variable is bounded (a 64-bit
    /// <c>Integer</c> is) takes a bounded path that can spend the whole
    /// limit on a query the SMT core answers in a few hundred steps, and
    /// reports it canceled (#751; Fable recheck of 3c07532b, probe l6e).
    /// </summary>
    private static bool SpentItsLimit(Solver solver, uint rlimit)
    {
        using var statistics = solver.Statistics;
        return statistics.Entries.FirstOrDefault(entry => entry.Key == "rlimit count") is { } spent
            && spent.UIntValue >= rlimit;
    }

    private static void AssertRequest(
        Context context, Solver solver, SmtWorkerRequest request, List<FuncDecl> declarations)
    {
        foreach (var assertion in request.Assertions)
            solver.Assert((BoolExpr)ParseExpression(context, assertion, declarations));
        foreach (var tracked in request.TrackedAssertions)
            solver.AssertAndTrack(
                (BoolExpr)ParseExpression(context, tracked.Constraint, declarations),
                (BoolExpr)ParseExpression(context, tracked.Literal, declarations));
    }

    private static Solver NewSolver(
        Context context,
        SmtWorkerRequest request,
        List<FuncDecl> declarations)
    {
        var solver = SolverBounds.NewNativeWorkerSolver(
            context, request.Rlimit, request.TimeoutMs);
        if (request.Experiment?.Simplifier is { } name)
        {
            using var simplifier = context.MkSimplifier(name);
            var replacement = context.MkSolver(solver, simplifier);
            solver.Dispose();
            solver = replacement;
            using var parameters = SolverBounds.Bounds(context, request.Rlimit);
            solver.Parameters = parameters;
        }
        if (request.Experiment is { InitialValues.Count: > 0 })
        {
            foreach (var initialValue in request.Experiment.InitialValues)
            {
                var variable = ParseExpression(context, initialValue.Expression, declarations);
                using var value = ParseValue(context, initialValue.Value, variable.Sort);
                solver.SetInitialValue(variable, value);
            }
        }
        return solver;
    }

    private static SmtWorkerResponse ExecuteOptimize(Context context, SmtWorkerRequest request)
    {
        var assertions = context.ParseSMTLIB2String(request.Query);
        using var optimize = SolverBounds.NewNativeWorkerOptimize(context, request.Rlimit, request.TimeoutMs);
        optimize.Assert(assertions);
        if (!NumericEvidencePolicy.NumericEvidencePolicyFunctions.AdmitsModel(false, HasRealQuantifier(assertions), true))
            return NumericEvidenceUnknown("real quantifiers require a Rational-domain rule");
        var declarations = Declarations(assertions);
        var handles = new List<Optimize.Handle>(request.Objectives.Count);
        foreach (var objective in request.Objectives)
        {
            var expression = ParseExpression(context, objective.Expression, declarations);
            handles.Add(objective.Maximize
                ? optimize.MkMaximize((ArithExpr)expression)
                : optimize.MkMinimize((ArithExpr)expression));
        }
        var status = optimize.Check();
        if (status == Status.SATISFIABLE && !NumericEvidencePolicy.NumericEvidencePolicyFunctions.AdmitsModel(HasAlgebraic(optimize.Model), false, true))
            return NumericEvidenceUnknown("algebraic Real assignments are not Rational witnesses");
        if (status == Status.SATISFIABLE && assertions.Any(assertion => !optimize.Model.Evaluate(assertion, true).IsTrue))
            return NumericEvidenceUnknown("the full optimization query did not validate in the model");
        if (status == Status.UNKNOWN)
            return new SmtWorkerResponse(status, optimize.ReasonUnknown,
                new Dictionary<string, string>(), Array.Empty<SmtModelBinding>(),
                Array.Empty<string>(), Array.Empty<string>());
        var bounds = new List<string>(handles.Count);
        for (var index = 0; index < handles.Count; index++)
            bounds.Add(request.Objectives[index].Maximize
                ? handles[index].Upper.ToString()
                : handles[index].Lower.ToString());
        return new SmtWorkerResponse(
            status,
            status == Status.UNKNOWN ? optimize.ReasonUnknown : null,
            new Dictionary<string, string>(),
            Array.Empty<SmtModelBinding>(),
            Array.Empty<string>(),
            bounds);
    }

    private static SmtWorkerResponse NumericEvidenceUnknown(string detail) => new(
        Status.UNKNOWN, "numeric evidence refused: " + detail,
        new Dictionary<string, string>(), Array.Empty<SmtModelBinding>(),
        Array.Empty<string>(), Array.Empty<string>());

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "These expressions belong to the live request/model context; traversal must not dispose shared roots.")]
    private static bool HasRealQuantifier(IEnumerable<Expr> roots)
    {
        var pending = new Stack<Expr>(roots);
        while (pending.TryPop(out var expression))
        {
            if (expression is Quantifier quantifier)
            {
                if (quantifier.BoundVariableSorts.Any(sort => sort is RealSort)) return true;
                pending.Push(quantifier.Body);
            }
            else if (expression.IsApp)
                foreach (var argument in expression.Args) pending.Push(argument);
        }
        return false;
    }

    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "These expressions belong to the live request/model context; traversal must not dispose shared roots.")]
    private static bool HasAlgebraic(Model model)
    {
        var values = new Stack<Expr>();
        foreach (var declaration in model.ConstDecls)
            if (model.ConstInterp(declaration) is { } value) values.Push(value);
        foreach (var declaration in model.FuncDecls)
        {
            var function = model.FuncInterp(declaration);
            if (function?.Else is { } otherwise) values.Push(otherwise);
            foreach (var entry in function?.Entries ?? [])
            {
                values.Push(entry.Value);
                foreach (var argument in entry.Args) values.Push(argument);
            }
        }
        while (values.TryPop(out var value))
        {
            if (value is AlgebraicNum) return true;
            if (value.IsApp) foreach (var argument in value.Args) values.Push(argument);
        }
        return false;
    }

    private static List<FuncDecl> Declarations(IEnumerable<Expr> roots)
    {
        var declarations = new List<FuncDecl>();
        var seen = new HashSet<uint>();
        var pending = new Stack<Expr>(roots);
        while (pending.Count > 0)
        {
            var expression = pending.Pop();
            var declaration = expression.FuncDecl;
            if (declaration.DeclKind == Z3_decl_kind.Z3_OP_UNINTERPRETED
                && seen.Add(declaration.Id))
                declarations.Add(declaration);
            foreach (var argument in expression.Args)
                pending.Push(argument);
        }
        return declarations;
    }

    private static Expr ParseExpression(
        Context context, string expression, List<FuncDecl> declarations)
    {
        var names = declarations.Select(declaration => context.MkSymbol(declaration.Name.ToString())).ToArray();
        var values = declarations.ToArray();
        var parsed = context.ParseSMTLIB2String(
            $"(assert (= {expression} {expression}))",
            null, null, names, values);
        return parsed[0].Args[0];
    }

    private static Expr ParseValue(Context context, string value, Sort sort)
    {
        return sort.SortKind switch
        {
            Z3_sort_kind.Z3_INT_SORT => context.MkInt(value),
            Z3_sort_kind.Z3_REAL_SORT => context.MkReal(value),
            Z3_sort_kind.Z3_BOOL_SORT when bool.TryParse(value, out var parsed) =>
                context.MkBool(parsed),
            _ => throw new InvalidOperationException(
                $"Initial value '{value}' is not supported for sort '{sort}'.")
        };
    }

    private static string Render(FuncInterp? interpretation)
    {
        if (interpretation is null) return "<unknown>";
        if (interpretation.Entries.Length == 0)
            return interpretation.Else?.ToString() ?? "?";
        var parts = interpretation.Entries
            .Select(entry => $"({string.Join(", ", entry.Args.Select(a => a.ToString()))}) -> {entry.Value}")
            .ToList();
        parts.Add($"else {interpretation.Else}");
        return string.Join(" ", parts);
    }

    private static SmtWorkerResponse TimedOut() => new(
        Status.UNKNOWN,
        TimeoutReason,
        new Dictionary<string, string>(),
        Array.Empty<SmtModelBinding>(),
        Array.Empty<string>(),
        Array.Empty<string>());

    private static ProcessSmtWorker Start()
    {
        var assemblyPath = typeof(SmtWorkerProtocol).Assembly.Location;
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        var startInfo = new ProcessStartInfo(dotnet)
        {
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            UseShellExecute = false
        };
        startInfo.ArgumentList.Add(assemblyPath);
        startInfo.ArgumentList.Add(Mode);
        return new ProcessSmtWorker(Process.Start(startInfo)
            ?? throw new InvalidOperationException("The SMT worker did not start."));
    }

    private sealed class ProcessSmtWorker : ISmtWorkerSession
    {
        private readonly Process _process;
        private readonly Task<string> _standardError;
        private readonly StreamWriter _standardInput;

        public ProcessSmtWorker(Process process)
        {
            _process = process;
            _standardError = process.StandardError.ReadToEndAsync();
            _standardInput = process.StandardInput;
        }

        public int Id => _process.Id;
        public bool HasExited => _process.HasExited;

        public void Send(string requestPath, string responsePath)
        {
            _standardInput.Write(requestPath);
            _standardInput.Write('\t');
            _standardInput.WriteLine(responsePath);
            _standardInput.Flush();
        }

        public Task<string?> ReadCompletionAsync() => _process.StandardOutput.ReadLineAsync();

        public void KillAndDrain()
        {
            try
            {
                if (!_process.HasExited) _process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (_process.HasExited)
            {
            }
            _process.WaitForExit();
            _standardError.GetAwaiter().GetResult();
        }

        public void Dispose() => _process.Dispose();
    }
}
