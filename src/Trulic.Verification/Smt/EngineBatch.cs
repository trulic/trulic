using System.Collections;
using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.Coverage;
using Trulic.Verification.ExplorationPolicy;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using static Trulic.Verification.Smt.ConjectureSampler;

namespace Trulic.Verification.Smt;

internal sealed record EngineComparison(ComparisonState State, IReadOnlyList<string> Differences,
    string? EvaluatedFailure = null, string? EmittedFailure = null, string? Reason = null);

/// <summary>One pure program, configuration and evaluator budget. Only the public entries share observations.</summary>
internal sealed class EngineBatch : IDisposable
{
    private sealed record Observation(object? Value, CapturingRunContext Evidence)
    {
        internal string? Failure => Value is Exception ex ? DefectOf(ex)?.ToString() ?? ex.GetType().Name : null;
    }

    private readonly BoundModule _hir;
    private readonly IReadOnlyList<ParsedModule> _modules;
    private readonly IReadOnlyList<string> _paths;
    private readonly TrulicProjectConfig? _config;
    private readonly CancellationToken _token;
    private readonly bool _reuse;
    private readonly Func<ExecutionStage.LoadResult>? _compile;
    private readonly Hashtable _evaluated = new(StructuralComparisons.StructuralEqualityComparer);
    private readonly Hashtable _emitted = new(StructuralComparisons.StructuralEqualityComparer);
    private readonly CoreEvaluationBudget _budget;
    private CoreEvaluator? _evaluator;
    private ExecutionStage.LoadResult? _loaded;
    private bool _disposed;

    internal EngineBatch(BoundModule hir, IReadOnlyList<string> paths, TrulicProjectConfig? config = null,
        bool reuse = true, long maxSteps = CoreEvaluationBudget.DefaultSteps,
        Func<ExecutionStage.LoadResult>? compile = null, CancellationToken token = default)
    {
        _hir = hir;
        var modules = SampleProgram.ModulesFor(hir).ToArray();
        var index = Array.FindIndex(modules, m => m.Name == hir.Name);
        modules[index] = hir.Syntax;
        var scope = ModuleLinks.Of(modules).WithImports([index]);
        _modules = scope.Select(i => modules[i]).ToArray();
        _paths = scope.Select(i => paths[i]).ToArray();
        _config = config;
        _token = token;
        _reuse = reuse && SampleRun.ReuseEnabled;
        _budget = new(maxSteps);
        _compile = compile;
    }

    internal int Evaluations { get; private set; }
    internal int EmittedCalls { get; private set; }
    internal int Hits { get; private set; }

    internal Search Run(BoundFunctionDecl function, SearchOptions options, bool compare = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _token.ThrowIfCancellationRequested();
        if (options.Claim is not null || options.Variant is not null)
            throw new ArgumentException("Engine comparison requires a single public entry.", nameof(options));
        var target = _hir.Name + "." + function.Name;
        if (_modules.Any(m => m.IsExtern))
        {
            var host = function.Kind == FunctionKind.Extern ? target : ExternTaintAnalyzer.Analyze(_modules).ReachedExtern(target);
            return new(options.Budget, options.Seed) { Reason = host is null ? "scope contains host code" : "host call " + host };
        }
        var reuse = _reuse && options.Guided && options.Replay is null;
        return Explore(function, _hir, options with
        {
            Observe = trial => Observe(function, target, trial, compare, reuse),
        }, _token);
    }

    internal Trial? Replay(BoundFunctionDecl function, SearchInput input) =>
        Run(function, new(1, 0) { Replay = input }).Trials.SingleOrDefault();

    private void Observe(BoundFunctionDecl function, string target, Trial trial, bool compare, bool reuse)
    {
        var tuple = function.Parameters.Select(p => trial.Input.Values[p.Name]).ToArray();
        var key = reuse && !trial.Input.Source.HasFlag(InputSource.Draw)
            ? new object[] { target, tuple.Select(Identity).ToArray() } : null;
        try
        {
            var evaluator = _evaluator ??= CoreEvaluator.Build(_modules, _paths, _config, _budget);
            var core = evaluator.Program.Function(_hir.Name, function.Name);
            if (core is null || core.Emits) throw new CoreEvaluationRefusal("unsupported entry");
            var left = Get(_evaluated, key, () =>
            {
                evaluator.BeginRun(_token);
                var args = core.Core.Parameters.Select((p, i) =>
                    SampleValues.ToEvaluator(evaluator, tuple[i], p.Type!, core.Module, core.Core)).ToArray();
                Evaluations++;
                return Capture(target, true, () => evaluator.Call(_hir.Name, function.Name, args, _token));
            });
            trial.Result = Outcome(left);
            if (evaluator.BranchTables.TryGetValue(target, out var table) && left.Evidence.Branches is { Count: > 0 } path)
            {
                var sites = BoundDecisionSites.Of(function);
                trial.Taken = [.. path.Join(table, step => step.BranchId, site => site.BranchId,
                    (step, site) => OutcomeKey.At(site.Location, site.Kind, step.OutcomeId))
                    .Where(key => sites.IndexOf(key) is not null).Distinct()];
            }
            if (compare)
            {
                _token.ThrowIfCancellationRequested();
                var loaded = _loaded ??= _compile?.Invoke()
                    ?? ExecutionStage.Load(_modules, _paths, _config, VerificationPipeline.BuildReferences(), _token);
                if (loaded.Stage is null)
                {
                    var codes = loaded.Diagnostics.Select(d => d.Code).Distinct().ToArray();
                    throw new CoreEvaluationRefusal("emission failed" + (codes.Length == 0 ? "" : " (" + string.Join(", ", codes) + ")"));
                }
                var right = Get(_emitted, key, () =>
                {
                    var type = EmitNamespaceResolver.Resolve(_hir, _config) + "." + EmittedTypeNames.FunctionsClass(_hir.Name);
                    var method = loaded.Stage.Function(type, function.Name);
                    if (method is null || method.ContainsGenericParameters) throw new CoreEvaluationRefusal("no emitted entry");
                    object?[]? args = null;
                    return Capture(target, false, () =>
                    {
                        EmittedCalls++;
                        return method.Invoke(null, args);
                    }, () => args = method.GetParameters().Select((p, i) => EngineValues.Argument(p.ParameterType, tuple[i])).ToArray());
                });
                var differences = new List<string>();
                if (!EngineValues.Equal(left.Value, right.Value))
                    differences.Add(left.Failure is not null || right.Failure is not null ? "Defect" : "Result");
                if (CoreEvaluatorParity.Decisions(left.Evidence.Branches, evaluator.BranchTables)
                    != CoreEvaluatorParity.Decisions(right.Evidence.Branches, loaded.BranchTables)) differences.Add("BranchPath");
                if (!left.Evidence.SameCalls(right.Evidence, EngineValues.Equal)) differences.Add("Calls");
                trial.Engines = new(ExplorationPolicyFunctions.CompareCalls(false, false, differences.Count > 0, left.Failure is not null),
                    differences, left.Failure, right.Failure);
            }
            trial.Lost = false;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is CoreEvaluationRefusal or TargetInvocationException or ArgumentException
            or MemberAccessException or AmbiguousMatchException || OperationalReason(ex) is not null)
        {
            _token.ThrowIfCancellationRequested();
            var refusal = CoreEvaluationRefusal.Within(ex);
            var lost = refusal?.ResourceLimit == true || OperationalReason(ex) is not null;
            trial.Engines = new(ExplorationPolicyFunctions.CompareCalls(lost, true, false, false), [],
                Reason: refusal?.Reason ?? (lost ? "resource limit" : "unsupported emitted signature"));
            trial.Lost = true;
        }
    }

    private Observation Get(Hashtable cache, object[]? key, Func<Observation> run)
    {
        if (key is not null && cache[key] is Observation cached)
        {
            Hits++;
            return cached;
        }
        var result = run();
        if (key is not null && result.Failure is null) cache.Add(key, result);
        return result;
    }

    private static SubjectOutcome Outcome(Observation observation)
    {
        if (observation.Failure is { } defect) return new(SubjectOutcomeKind.Faulted, defect);
        if (observation.Value is Result<object?, object?> result)
            return result.IsOk ? new(SubjectOutcomeKind.Returned, SampleValues.FromEvaluator(result.Value)!)
                : new(SubjectOutcomeKind.Rejected, SampleValues.FromEvaluator(result.Error)!);
        return new(SubjectOutcomeKind.Returned, SampleValues.FromEvaluator(observation.Value)!);
    }

    private Observation Capture(string target, bool evaluator, Func<object?> invoke, Action? prepare = null)
    {
        var context = new CapturingRunContext(CapabilityDefaults.Moment, CapabilityDefaults.CauseId,
            CapabilityDefaults.Seed, _token, collation: CapabilityDefaults.Collation) { Evaluator = evaluator };
        try
        {
            var value = context.Observe(target, invoke, prepare);
            _token.ThrowIfCancellationRequested();
            return new(value, context);
        }
        catch (Exception ex)
        {
            _token.ThrowIfCancellationRequested();
            var error = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
            if (CoreEvaluationRefusal.Within(error) is { } refusal) throw refusal;
            if (OperationalReason(error) is not null) throw new CoreEvaluationRefusal("resource limit") { ResourceLimit = true };
            if (error is ComputedRefusalException) throw new CoreEvaluationRefusal("computed refusal");
            if (!evaluator && ex is not TargetInvocationException) throw;
            return new(error, context);
        }
    }

    public void Dispose()
    {
        _evaluated.Clear();
        _emitted.Clear();
        _loaded?.Stage?.Dispose();
        _disposed = true;
    }
}
