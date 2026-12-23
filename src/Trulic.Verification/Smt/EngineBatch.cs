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
internal sealed partial class EngineBatch : IDisposable
{
    private sealed record Observation(object? Value, CapturingRunContext Evidence)
    {
        internal string? Failure => Value is Exception ex ? DefectOf(ex)?.ToString() ?? ex.GetType().Name : null;
    }

    private sealed record Entry(MethodInfo Method, bool SameReturnType, bool SameParameters);

    private readonly BoundModule _hir;
    private readonly IReadOnlyList<ParsedModule> _modules;
    private readonly IReadOnlyList<string> _paths;
    private readonly TrulicProjectConfig? _config;
    private readonly CancellationToken _token;
    private readonly bool _reuse;
    private readonly Func<ExecutionStage.LoadResult>? _compile;
    private readonly Hashtable _evaluated = new(StructuralComparisons.StructuralEqualityComparer);
    private readonly Hashtable _emitted = new(StructuralComparisons.StructuralEqualityComparer);
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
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

    internal static bool CanInvoke([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] CoreProgramFunction? core) =>
        core is { Emits: false };

    internal Search Run(BoundFunctionDecl function, SearchOptions options, bool compare = true,
        IReadOnlySet<MissedOutcome>? missed = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _token.ThrowIfCancellationRequested();
        if (options.Claim is not null || options.Variant is not null)
            throw new ArgumentException("Engine comparison requires a single public entry.", nameof(options));
        var target = _hir.Name + "." + function.Name;
        if (_modules.Any(m => m.IsExtern))
        {
            var host = function.Kind == FunctionKind.Extern ? target : ExternTaintAnalyzer.Analyze(_modules).ReachedExtern(target);
            var unavailable = NewSearch(function, _hir, options);
            unavailable.Reason = host is null ? "scope contains host code" : "host call " + host;
            return unavailable;
        }
        if (!CanInvoke(SampleProgram.For(_hir).Program.Function(_hir.Name, function.Name)))
        {
            var unavailable = NewSearch(function, _hir, options);
            unavailable.Reason = "unsupported entry";
            return unavailable;
        }
        var reuse = _reuse && options.Guided && options.Replay is null;
        var gaps = missed is { Count: > 0 } ? IndexGaps(missed) : null;
        return Explore(function, _hir, options with
        {
            Observe = trial => Observe(function, target, trial, compare, reuse, gaps),
        }, _token);
    }

    internal Trial? Replay(BoundFunctionDecl function, SearchInput input) =>
        Run(function, new(1, 0) { Replay = input }).Trials.SingleOrDefault();

    private Dictionary<(int, int), MissedOutcome> IndexGaps(IReadOnlySet<MissedOutcome> missed)
    {
        var evaluator = _evaluator ??= CoreEvaluator.Build(_modules, _paths, _config, _budget);
        var gaps = new Dictionary<(int, int), MissedOutcome>();
        foreach (var (owner, sites) in evaluator.BranchTables)
            foreach (var site in sites)
                foreach (var outcome in site.Outcomes)
                {
                    var key = OutcomeKey.At(site.Location, site.Kind, outcome.OutcomeId);
                    if (missed.Contains(new(owner, key))) gaps[(site.BranchId, outcome.OutcomeId)] = new(owner, key);
                }
        return gaps;
    }

    private void Observe(BoundFunctionDecl function, string target, Trial trial, bool compare, bool reuse,
        Dictionary<(int, int), MissedOutcome>? gaps)
    {
        var tuple = function.Parameters.Select(p => trial.Input.Values[p.Name]).ToArray();
        var key = reuse && !trial.Input.Source.HasFlag(InputSource.Draw)
            ? new object[] { target, tuple.Select(Identity).ToArray() } : null;
        try
        {
            var evaluator = _evaluator ??= CoreEvaluator.Build(_modules, _paths, _config, _budget);
            var core = evaluator.Program.Function(_hir.Name, function.Name);
            if (!CanInvoke(core)) throw new CoreEvaluationRefusal("unsupported entry");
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
            if (gaps is not null)
                trial.Hits = [.. left.Evidence.SubjectBranches().Select(step => gaps.GetValueOrDefault((step.BranchId, step.OutcomeId)))
                    .OfType<MissedOutcome>().Distinct()];
            if (compare) trial.Engines = Compare(core, evaluator, left, key, tuple);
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

    private EngineComparison Compare(CoreProgramFunction core, CoreEvaluator evaluator, Observation left, object[]? key, object[] tuple)
    {
        var target = core.Target;
        _token.ThrowIfCancellationRequested();
        var loaded = _loaded ??= _compile?.Invoke()
            ?? ExecutionStage.Load(_modules, _paths, _config, VerificationPipeline.BuildReferences(), _token);
        if (loaded.Stage is null)
        {
            var codes = loaded.Diagnostics.Select(d => d.Code).Distinct().ToArray();
            throw new CoreEvaluationRefusal("emission failed" + (codes.Length == 0 ? "" : " (" + string.Join(", ", codes) + ")"));
        }
        var entry = EntryOf(core, loaded.Stage);
        var right = Get(_emitted, key, () => InvokeEmitted(target, entry.Method, tuple));
        var differences = new List<string>();
        if (!entry.SameParameters) differences.Add("ParameterTypes");
        if (!entry.SameReturnType) differences.Add("ResultType");
        if (!EngineValues.Equal(left.Value, right.Value))
            differences.Add(left.Failure is not null || right.Failure is not null ? "Defect" : "Result");
        if (CoreEvaluatorParity.Decisions(left.Evidence.Branches, evaluator.BranchTables)
            != CoreEvaluatorParity.Decisions(right.Evidence.Branches, loaded.BranchTables)) differences.Add("BranchPath");
        if (!left.Evidence.SameCalls(right.Evidence, EngineValues.Equal, SameSignature)) differences.Add("Calls");

        bool SameSignature(string called)
        {
            if (called == target) return true;
            if (!_entries.TryGetValue(called, out var nested))
            {
                var dot = called.LastIndexOf('.');
                if (dot < 0 || evaluator.Program.Function(called[..dot], called[(dot + 1)..]) is not { } helper)
                    return true;
                nested = EntryOf(helper, loaded.Stage);
            }
            return nested.SameReturnType && nested.SameParameters;
        }

        return new(ExplorationPolicyFunctions.CompareCalls(false, false, differences.Count > 0, left.Failure is not null),
            differences, left.Failure, right.Failure);
    }

    private Entry EntryOf(CoreProgramFunction core, ExecutionStage stage)
    {
        if (_entries.TryGetValue(core.Target, out var entry)) return entry;
        var type = core.Module.Namespace + "." + EmittedTypeNames.FunctionsClass(core.Module.Name);
        var method = stage.Function(type, core.Declared.Name);
        if (method is null || method.ContainsGenericParameters || core.Declared.SuccessType.Type is not { } expected)
            throw new CoreEvaluationRefusal("no emitted entry");
        var returned = method.ReturnType;
        if (core.Rejects && returned.IsGenericType && returned.GetGenericTypeDefinition() == typeof(Result<,>))
            returned = returned.GenericTypeArguments[0];
        var parameters = method.GetParameters();
        if (parameters.Length != core.Core.Parameters.Length) throw new CoreEvaluationRefusal("emitted parameter count differs");
        var same = parameters.Zip(core.Core.Parameters)
            .All(pair => pair.Second.Type is { } bound
                && EngineValues.Matches(bound, pair.First.ParameterType, core.Module.Analysis, _config));
        entry = new(method, EngineValues.Matches(expected, returned, core.Module.Analysis, _config), same);
        _entries.Add(core.Target, entry);
        return entry;
    }

    private Observation InvokeEmitted(string target, MethodInfo method, object[] tuple)
    {
        object?[]? args = null;
        return Capture(target, false, () =>
        {
            EmittedCalls++;
            return method.Invoke(null, args);
        }, () =>
        {
            try
            {
                args = method.GetParameters().Select((p, i) => EngineValues.Argument(p.ParameterType, tuple[i])).ToArray();
            }
            catch (TargetInvocationException ex) when (ex.InnerException is { } inner && OperationalReason(inner) is null)
            {
                throw new CoreEvaluationRefusal("emitted input rejected");
            }
        });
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
        if (observation.Value is Exception error)
            return new(SubjectOutcomeKind.Faulted, observation.Failure!, ReplayObservation.FaultOf(error));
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
        _entries.Clear();
        _loaded?.Stage?.Dispose();
        _disposed = true;
    }
}
