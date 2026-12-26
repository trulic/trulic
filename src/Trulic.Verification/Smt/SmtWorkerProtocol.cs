using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Text;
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
    bool CoreFallback = false,
    bool UseQueryAssertions = false,
    bool NeedBindings = true);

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

    // Cap concurrent external Z3 processes to avoid Windows process-spawn storms and CPU oversubscription.
    private static readonly SmtWorkerPool WorkerPool = new(
        Math.Min(6, Math.Max(1, Environment.ProcessorCount)), Start);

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

    private const string InlinePrefix = "JSON\t";
    private const int MaxCacheEntries = 4096;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SmtWorkerResponse> ResponseCache = new(StringComparer.Ordinal);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SmtWorkerResponse> UnsatProofCache = new(StringComparer.Ordinal);
    private static readonly SmtWorkerResponse CachedUnsatResponse = new(
        Status.UNSATISFIABLE,
        null,
        new Dictionary<string, string>(0, StringComparer.Ordinal),
        Array.Empty<SmtModelBinding>(),
        Array.Empty<string>(),
        Array.Empty<string>());

    private static string HashText(string text) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Utf8NoBom.GetBytes(text)));

    internal static string UnsatCacheKey(string canonicalUnsatQuery, bool coreFallback) =>
        HashText((coreFallback ? "1:" : "0:") + canonicalUnsatQuery);

    private static string BuildExactCacheKey(
        string query,
        uint rlimit,
        IReadOnlyList<string> assertions,
        IReadOnlyList<SmtEvaluationRequest> evaluations,
        bool coreFallback,
        bool useQueryAssertions,
        bool needBindings)
    {
        if (assertions.Count == 0 && evaluations.Count == 0)
            return HashText($"{rlimit}:{(coreFallback ? 1 : 0)}:{(useQueryAssertions ? 1 : 0)}:{(needBindings ? 1 : 0)}:{query}");
        var sb = new StringBuilder(query.Length + evaluations.Count * 32 + 32);
        sb.Append(rlimit).Append(':')
          .Append(coreFallback ? '1' : '0').Append(':')
          .Append(useQueryAssertions ? '1' : '0').Append(':')
          .Append(needBindings ? '1' : '0').Append(':')
          .Append(query);
        for (var i = 0; i < assertions.Count; i++)
            sb.Append('\0').Append(assertions[i]);
        for (var i = 0; i < evaluations.Count; i++)
            sb.Append('\x01').Append(evaluations[i].Key);
        return HashText(sb.ToString());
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
        bool useQueryAssertions = false,
        string? canonicalUnsatQuery = null,
        bool needBindings = true,
        CancellationToken cancellationToken = default)
    {
        var cacheable = SolverBounds.WorkerDelayForTests <= 0
            && SolverBounds.WorkerStartObserverForTests is null
            && SolverBounds.WatchdogTimeout >= TimeSpan.FromSeconds(5)
            && experiment is null
            && (objectives is null || objectives.Count == 0)
            && trackedAssertions.Count == 0;
        string? exactKey = null;
        string? unsatKey = null;
        if (cacheable)
        {
            if (rlimit == SolverBounds.DefaultRlimit && canonicalUnsatQuery is not null)
            {
                // Check canonical UNSAT cache first (before any JSON serialization!).
                unsatKey = UnsatCacheKey(canonicalUnsatQuery, coreFallback);
                if (UnsatProofCache.TryGetValue(unsatKey, out var unsatCached))
                {
                    VerificationWork.Current.Value?.Count("solverHit");
                    return unsatCached;
                }
            }
            exactKey = BuildExactCacheKey(query, rlimit, assertions, evaluations, coreFallback, useQueryAssertions, needBindings);
            if (ResponseCache.TryGetValue(exactKey, out var cached))
            {
                VerificationWork.Current.Value?.Count("solverHit");
                return cached;
            }
        }

        var request = new SmtWorkerRequest(
            query, rlimit, SolverBounds.BackstopTimeoutMs,
            assertions, trackedAssertions,
            evaluations, objectives ?? Array.Empty<SmtObjectiveRequest>(), experiment,
            SolverBounds.WorkerDelayForTests, coreFallback, useQueryAssertions, needBindings);
        var requestJson = JsonSerializer.Serialize(request, JsonOptions);

        string? tempDirectory = null;
        try
        {
            using var lease = WorkerPool.Rent(cancellationToken);
            VerificationWork.Current.Value?.Count("worker");
            SolverBounds.WorkerStartObserverForTests?.Invoke();
            var timeout = SolverBounds.WatchdogTimeout;
            SmtWorkerResponse response;
            if (lease.Worker is ProcessSmtWorker processWorker)
            {
                string? completion;
                try
                {
                    processWorker.SendInline(requestJson);
                    completion = processWorker.ReadCompletionAsync()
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
                if (!completion.StartsWith(InlinePrefix, StringComparison.Ordinal))
                    throw new InvalidDataException("The SMT worker returned an unexpected response.");
                response = JsonSerializer.Deserialize<SmtWorkerResponse>(
                    completion.AsSpan(InlinePrefix.Length), JsonOptions)
                    ?? throw new InvalidDataException("The SMT worker response is empty.");
            }
            else
            {
                tempDirectory = Path.Combine(Path.GetTempPath(), $"trulic-smt-{Guid.NewGuid():N}");
                Directory.CreateDirectory(tempDirectory);
                var requestPath = Path.Combine(tempDirectory, "request.json");
                var responsePath = Path.Combine(tempDirectory, "response.json");
                File.WriteAllText(requestPath, requestJson);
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

                response = JsonSerializer.Deserialize<SmtWorkerResponse>(
                    File.ReadAllText(responsePath), JsonOptions)
                    ?? throw new InvalidDataException("The SMT worker response is empty.");
            }
            if (response.Error is not null)
                throw new InvalidOperationException($"The SMT worker failed: {response.Error}");
            if (cacheable && exactKey is not null && !string.Equals(response.ReasonUnknown, "timeout", StringComparison.Ordinal))
            {
                if (ResponseCache.Count >= MaxCacheEntries) ResponseCache.Clear();
                ResponseCache[exactKey] = response;
                if (response.Status == Status.UNSATISFIABLE && unsatKey is not null)
                {
                    if (UnsatProofCache.Count >= MaxCacheEntries) UnsatProofCache.Clear();
                    UnsatProofCache[unsatKey] = CachedUnsatResponse;
                }
            }
            return response;
        }
        finally
        {
            if (tempDirectory is not null)
                Directory.Delete(tempDirectory, recursive: true);
        }
    }

    private static void RunLoop()
    {
        using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), Utf8NoBom);
        string? line;
        while ((line = input.ReadLine()) is not null)
        {
            if (line.StartsWith(InlinePrefix, StringComparison.Ordinal))
            {
                SmtWorkerResponse response;
                try
                {
                    var request = JsonSerializer.Deserialize<SmtWorkerRequest>(
                        line.AsSpan(InlinePrefix.Length), JsonOptions)
                        ?? throw new InvalidDataException("The SMT worker request is empty.");
                    response = Execute(request);
                }
                catch (Exception ex)
                {
                    response = new SmtWorkerResponse(
                        Status.UNKNOWN, null,
                        new Dictionary<string, string>(),
                        Array.Empty<SmtModelBinding>(),
                        Array.Empty<string>(),
                        Array.Empty<string>(),
                        ex.ToString());
                }
                output.Write(InlinePrefix);
                output.WriteLine(JsonSerializer.Serialize(response, JsonOptions));
                output.Flush();
                continue;
            }
            var separator = line.IndexOf('\t');
            if (separator <= 0 || separator == line.Length - 1)
                return;
            Handle(line[..separator], line[(separator + 1)..]);
            output.WriteLine("completed");
            output.Flush();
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

    private static Context? _warmWorkerContext;
    private static int _warmContextUses;
    private static uint _warmContextRlimitSpent;
    private const int MaxUsesPerWorkerContext = 64;
    private const uint MaxRlimitPerWorkerContext = 200_000;

    private static Context RentWorkerContext()
    {
        if (_warmWorkerContext is not null
            && _warmContextUses < MaxUsesPerWorkerContext
            && _warmContextRlimitSpent < MaxRlimitPerWorkerContext)
        {
            _warmContextUses++;
            return _warmWorkerContext;
        }
        _warmWorkerContext?.Dispose();
        _warmWorkerContext = new Context();
        _warmContextUses = 1;
        _warmContextRlimitSpent = 0;
        return _warmWorkerContext;
    }

    private static void ResetWorkerContext()
    {
        _warmWorkerContext?.Dispose();
        _warmWorkerContext = null;
        _warmContextUses = 0;
        _warmContextRlimitSpent = 0;
    }

    private static SmtWorkerResponse Execute(SmtWorkerRequest request)
    {
        if (request.TestDelayMs > 0)
            Thread.Sleep(request.TestDelayMs);
        var reused = _warmWorkerContext is not null
            && _warmContextUses < MaxUsesPerWorkerContext
            && _warmContextRlimitSpent < MaxRlimitPerWorkerContext;
        try
        {
            var context = RentWorkerContext();
            var response = request.Objectives.Count == 0
                ? ExecuteSolver(context, request)
                : ExecuteOptimize(context, request);
            // Z3's rlimit counter accumulates across solvers on a reused Context; if a reused
            // context returns UNKNOWN, retry once on a fresh Context for exact rlimit determinism.
            if (response.Status == Status.UNKNOWN && reused)
            {
                ResetWorkerContext();
                var fresh = RentWorkerContext();
                response = request.Objectives.Count == 0
                    ? ExecuteSolver(fresh, request)
                    : ExecuteOptimize(fresh, request);
            }
            return response;
        }
        catch (Z3Exception) when (reused)
        {
            ResetWorkerContext();
            var fresh = RentWorkerContext();
            return request.Objectives.Count == 0
                ? ExecuteSolver(fresh, request)
                : ExecuteOptimize(fresh, request);
        }
        catch
        {
            ResetWorkerContext();
            throw;
        }
    }

    private static SmtWorkerResponse ExecuteSolver(Context context, SmtWorkerRequest request)
    {
        BoolExpr[] parsedAssertions;
        BoolExpr[] parsedTracked;
        Expr[]? parsedEvals = null;
        Expr[]? parsedInitVars = null;
        BoolExpr[] validationAssertions;
        Symbol[] names = Array.Empty<Symbol>();
        FuncDecl[] values = Array.Empty<FuncDecl>();

        if (request.UseQueryAssertions)
        {
            var trackedPairs = request.TrackedAssertions.Count * 2;
            var evalCount = request.Evaluations.Count;
            var initCount = request.Experiment?.InitialValues.Count ?? 0;

            if (trackedPairs == 0 && evalCount == 0 && initCount == 0)
            {
                parsedAssertions = context.ParseSMTLIB2String(request.Query);
                parsedTracked = Array.Empty<BoolExpr>();
                validationAssertions = parsedAssertions;
            }
            else
            {
                var sb = new StringBuilder(request.Query.Length + trackedPairs * 64 + evalCount * 48 + initCount * 32);
                sb.Append(request.Query);
                if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');
                for (var i = 0; i < request.TrackedAssertions.Count; i++)
                {
                    sb.Append("(assert ").Append(request.TrackedAssertions[i].Constraint).Append(")\n");
                    sb.Append("(assert ").Append(request.TrackedAssertions[i].Literal).Append(")\n");
                }
                for (var i = 0; i < evalCount; i++)
                {
                    var expr = request.Evaluations[i].Expression;
                    sb.Append("(assert (= ").Append(expr).Append(' ').Append(expr).Append("))\n");
                }
                for (var i = 0; i < initCount; i++)
                {
                    var expr = request.Experiment!.InitialValues[i].Expression;
                    sb.Append("(assert (= ").Append(expr).Append(' ').Append(expr).Append("))\n");
                }
                var all = context.ParseSMTLIB2String(sb.ToString());
                var baseCount = all.Length - trackedPairs - evalCount - initCount;
                parsedAssertions = new BoolExpr[baseCount];
                Array.Copy(all, 0, parsedAssertions, 0, baseCount);
                parsedTracked = new BoolExpr[trackedPairs];
                if (trackedPairs > 0)
                    Array.Copy(all, baseCount, parsedTracked, 0, trackedPairs);
                if (evalCount > 0)
                {
                    parsedEvals = new Expr[evalCount];
                    for (var i = 0; i < evalCount; i++)
                        parsedEvals[i] = all[baseCount + trackedPairs + i].Args[0];
                }
                if (initCount > 0)
                {
                    parsedInitVars = new Expr[initCount];
                    for (var i = 0; i < initCount; i++)
                        parsedInitVars[i] = all[baseCount + trackedPairs + evalCount + i].Args[0];
                }
                validationAssertions = parsedAssertions;
            }
            if (!NumericEvidencePolicy.NumericEvidencePolicyFunctions.AdmitsModel(false, HasRealQuantifier(parsedAssertions), true))
                return NumericEvidenceUnknown("real quantifiers require a Rational-domain rule");
        }
        else
        {
            var queryAssertions = context.ParseSMTLIB2String(request.Query);
            if (!NumericEvidencePolicy.NumericEvidencePolicyFunctions.AdmitsModel(false, HasRealQuantifier(queryAssertions), true))
                return NumericEvidenceUnknown("real quantifiers require a Rational-domain rule");
            (names, values) = DeclarationTable(context, Declarations(queryAssertions));
            parsedAssertions = ParseBoolBatch(context, request.Assertions, names, values);
            parsedTracked = ParseTrackedBatch(context, request.TrackedAssertions, names, values);
            validationAssertions = queryAssertions;
        }

        using var solver = NewSolver(context, request, names, values, parsedInitVars);
        Status status;
        string? primaryUnknown = null;
        for (var core = false; ; core = true)
        {
            if (core)
            {
                solver.Reset();
                solver.Push();
            }
            AssertParsed(solver, parsedAssertions, parsedTracked);
            status = solver.Check();
            _warmContextRlimitSpent = ReadRlimitCount(solver);
            if (core || status != Status.UNKNOWN || !request.CoreFallback || !SpentItsLimit(solver, request.Rlimit))
                break;
            primaryUnknown = solver.ReasonUnknown;
        }
        if (status == Status.SATISFIABLE && !NumericEvidencePolicy.NumericEvidencePolicyFunctions.AdmitsModel(HasAlgebraic(solver.Model), false, true))
            return NumericEvidenceUnknown("algebraic Real assignments are not Rational witnesses");
        if (status == Status.SATISFIABLE
            && validationAssertions.Any(assertion => !solver.Model.Evaluate(assertion, true).IsTrue))
            return NumericEvidenceUnknown("the full input, refinement, path and outcome query did not validate in the model");
        var evalValues = new Dictionary<string, string>(request.Evaluations.Count, StringComparer.Ordinal);
        var bindings = new List<SmtModelBinding>();
        if (status == Status.SATISFIABLE)
        {
            if (request.Evaluations.Count > 0)
            {
                parsedEvals ??= ParseExpressionBatch(
                    context, request.Evaluations.Select(e => e.Expression), names, values);
                for (var i = 0; i < request.Evaluations.Count; i++)
                    evalValues[request.Evaluations[i].Key] = solver.Model.Eval(parsedEvals[i], true).ToString();
            }

            if (request.NeedBindings)
            {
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
        }

        return new SmtWorkerResponse(
            status,
            status == Status.UNKNOWN
                ? (primaryUnknown is null ? solver.ReasonUnknown : primaryUnknown + "; SMT core: " + solver.ReasonUnknown) : null,
            evalValues,
            bindings,
            solver.UnsatCore.Select(expression => expression.ToString()).ToArray(),
            Array.Empty<string>());
    }

    private static uint ReadRlimitCount(Solver solver)
    {
        using var statistics = solver.Statistics;
        return statistics.Entries.FirstOrDefault(entry => entry.Key == "rlimit count")?.UIntValue ?? 0;
    }

    private static bool SpentItsLimit(Solver solver, uint rlimit) =>
        ReadRlimitCount(solver) >= rlimit;

    private static void AssertParsed(Solver solver, BoolExpr[] assertions, BoolExpr[] trackedPairs)
    {
        if (assertions.Length > 0)
            solver.Assert(assertions);
        for (var i = 0; i < trackedPairs.Length; i += 2)
            solver.AssertAndTrack(trackedPairs[i], trackedPairs[i + 1]);
    }

    private static Solver NewSolver(
        Context context,
        SmtWorkerRequest request,
        Symbol[] names,
        FuncDecl[] values,
        Expr[]? parsedInitVars = null)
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
            var variables = parsedInitVars ?? ParseExpressionBatch(
                context, request.Experiment.InitialValues.Select(v => v.Expression), names, values);
            for (var i = 0; i < request.Experiment.InitialValues.Count; i++)
            {
                using var value = ParseValue(context, request.Experiment.InitialValues[i].Value, variables[i].Sort);
                solver.SetInitialValue(variables[i], value);
            }
        }
        return solver;
    }

    private static SmtWorkerResponse ExecuteOptimize(Context context, SmtWorkerRequest request)
    {
        BoolExpr[] assertions;
        Expr[] parsedObjectives;
        if (request.UseQueryAssertions)
        {
            var objCount = request.Objectives.Count;
            var sb = new StringBuilder(request.Query.Length + objCount * 48);
            sb.Append(request.Query);
            if (sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');
            for (var i = 0; i < objCount; i++)
            {
                var expr = request.Objectives[i].Expression;
                sb.Append("(assert (= ").Append(expr).Append(' ').Append(expr).Append("))\n");
            }
            var all = context.ParseSMTLIB2String(sb.ToString());
            var baseCount = all.Length - objCount;
            assertions = new BoolExpr[baseCount];
            Array.Copy(all, 0, assertions, 0, baseCount);
            parsedObjectives = new Expr[objCount];
            for (var i = 0; i < objCount; i++)
                parsedObjectives[i] = all[baseCount + i].Args[0];
        }
        else
        {
            assertions = context.ParseSMTLIB2String(request.Query);
            var (names, values) = DeclarationTable(context, Declarations(assertions));
            parsedObjectives = ParseExpressionBatch(
                context, request.Objectives.Select(o => o.Expression), names, values);
        }
        using var optimize = SolverBounds.NewNativeWorkerOptimize(context, request.Rlimit, request.TimeoutMs);
        optimize.Assert(assertions);
        if (!NumericEvidencePolicy.NumericEvidencePolicyFunctions.AdmitsModel(false, HasRealQuantifier(assertions), true))
            return NumericEvidenceUnknown("real quantifiers require a Rational-domain rule");
        var handles = new List<Optimize.Handle>(request.Objectives.Count);
        for (var i = 0; i < request.Objectives.Count; i++)
        {
            handles.Add(request.Objectives[i].Maximize
                ? optimize.MkMaximize((ArithExpr)parsedObjectives[i])
                : optimize.MkMinimize((ArithExpr)parsedObjectives[i]));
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

    private static bool HasRealQuantifier(IEnumerable<Expr> roots) =>
        DistinctTerms(roots).Any(term =>
            term is Quantifier quantifier && quantifier.BoundVariableSorts.Any(sort => sort is RealSort));

    /// <summary>Each term under <paramref name="roots"/> once. Terms share their parts, and a walk that enters a shared
    /// part at each use doubles its work with each level of a <c>match</c> that binds its subject.</summary>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "These expressions belong to the live request/model context; traversal must not dispose shared roots.")]
    private static IEnumerable<Expr> DistinctTerms(IEnumerable<Expr> roots)
    {
        var seen = new HashSet<uint>();
        var pending = new Stack<Expr>(roots);
        while (pending.TryPop(out var term))
        {
            if (!seen.Add(term.Id)) continue;
            yield return term;
            if (term is Quantifier quantifier)
                pending.Push(quantifier.Body);
            else if (term.IsApp)
                foreach (var argument in term.Args) pending.Push(argument);
        }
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
        foreach (var term in DistinctTerms(roots))
        {
            var declaration = term.FuncDecl;
            if (declaration.DeclKind == Z3_decl_kind.Z3_OP_UNINTERPRETED
                && seen.Add(declaration.Id))
                declarations.Add(declaration);
        }
        return declarations;
    }

    private static (Symbol[] Names, FuncDecl[] Values) DeclarationTable(Context context, List<FuncDecl> declarations)
    {
        var names = new Symbol[declarations.Count];
        var values = new FuncDecl[declarations.Count];
        for (var i = 0; i < declarations.Count; i++)
        {
            names[i] = context.MkSymbol(declarations[i].Name.ToString());
            values[i] = declarations[i];
        }
        return (names, values);
    }

    private static BoolExpr[] ParseBoolBatch(
        Context context, IReadOnlyList<string> expressions, Symbol[] names, FuncDecl[] values)
    {
        if (expressions.Count == 0) return Array.Empty<BoolExpr>();
        var sb = new StringBuilder(expressions.Count * 48);
        for (var i = 0; i < expressions.Count; i++)
            sb.Append("(assert ").Append(expressions[i]).Append(")\n");
        return context.ParseSMTLIB2String(sb.ToString(), null, null, names, values);
    }

    private static BoolExpr[] ParseTrackedBatch(
        Context context, IReadOnlyList<SmtTrackedAssertion> tracked, Symbol[] names, FuncDecl[] values)
    {
        if (tracked.Count == 0) return Array.Empty<BoolExpr>();
        var sb = new StringBuilder(tracked.Count * 80);
        for (var i = 0; i < tracked.Count; i++)
        {
            sb.Append("(assert ").Append(tracked[i].Constraint).Append(")\n");
            sb.Append("(assert ").Append(tracked[i].Literal).Append(")\n");
        }
        return context.ParseSMTLIB2String(sb.ToString(), null, null, names, values);
    }

    private static Expr[] ParseExpressionBatch(
        Context context, IEnumerable<string> expressions, Symbol[] names, FuncDecl[] values)
    {
        var sb = new StringBuilder(256);
        var count = 0;
        foreach (var expression in expressions)
        {
            sb.Append("(assert (= ").Append(expression).Append(' ').Append(expression).Append("))\n");
            count++;
        }
        if (count == 0) return Array.Empty<Expr>();
        var parsed = context.ParseSMTLIB2String(sb.ToString(), null, null, names, values);
        var result = new Expr[parsed.Length];
        for (var i = 0; i < parsed.Length; i++)
            result[i] = parsed[i].Args[0];
        return result;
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
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Encoding.UTF8,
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

        public void SendInline(string json)
        {
            _standardInput.Write(InlinePrefix);
            _standardInput.WriteLine(json);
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
