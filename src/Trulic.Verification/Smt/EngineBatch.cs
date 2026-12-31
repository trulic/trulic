using System.Collections;
using System.Linq.Expressions;
using System.Numerics;
using System.Reflection;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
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

/// <summary>One program, configuration and evaluator budget. Only the public entries share observations.</summary>
internal sealed partial class EngineBatch : IDisposable
{
    private readonly record struct Observation(object? Value, CapturingRunContext Evidence)
    {
        internal string? Failure => Value is Exception ex ? DefectOf(ex)?.ToString() ?? ex.GetType().Name : null;
    }

    private sealed record Entry(
        MethodInfo Method,
        bool SameReturnType,
        bool SameParameters,
        Func<object[], object?>? DirectInvoker,
        Func<object[], object?[]>? ArgBuilder,
        Func<object?[], object?>? ArrayInvoker);

    private static readonly EngineComparison AgreementComparison = new(ComparisonState.Agreement, []);
    private static readonly Func<object?, object?, bool> EqualDelegate = EngineValues.Equal;
    private static readonly Func<string, bool> AlwaysSameSignature = static _ => true;

    /// <summary>Thread-local-free forwarding context installed once per <see cref="Run"/> so switching between
    /// evaluator and emitted capturing contexts is a single field write with zero AsyncLocal churn.</summary>
    private sealed class BatchRunProxy : IVerificationRunContext, IVerificationSubjectRecorder, IVerificationCheckRecorder, IVerificationExceptionRecorder, IVerificationFlowRecorder
    {
        public CapturingRunContext? Target;

        public DateTimeOffset Now => Target!.Now;
        public Guid CauseId => Target!.CauseId;
        public Collation Collation => Target!.Collation;
        public ulong Seed => Target!.Seed;
        public CancellationToken CancellationToken => Target!.CancellationToken;
        public bool CapturesBindings => false;
        public void Pass() => Target?.Pass();
        public void Fail(string actual, string expected, string? message = null) => Target?.Fail(actual, expected, message);
        public void Unverified(string reason) => Target?.Unverified(reason);
        public void Refused(string reason) => Target?.Refused(reason);
        public void RecordBranch(int branchId, int outcomeId) => Target?.RecordBranch(branchId, outcomeId);
        public void RecordBinding(int bindingId, string name, string renderedValue, string[] tags) => Target?.RecordBinding(bindingId, name, renderedValue, tags);
        public int EnterCall(string function, int checks, object?[] arguments, string[] capabilityNames, object?[] capabilities) =>
            Target is { } t ? t.EnterCall(function, checks, arguments, capabilityNames, capabilities) : -1;
        public void ExitCall(int call, int stage, int line, CallExit exit, object? value) =>
            Target?.ExitCall(call, stage, line, exit, value);
        public void BeginSubject(string? function) => Target?.BeginSubject(function);
        public void EndSubject() => Target?.EndSubject();
        public void TransitionBegins(bool pins) => Target?.TransitionBegins(pins);
        public int EnterCheckCall(string owner, int clause) => Target is { } t ? t.EnterCheckCall(owner, clause) : -1;
        public void RecordException(Exception exception) => Target?.RecordException(exception);
        public void RecordDelivery(string sender, string message, string recipient, string key) => Target?.RecordDelivery(sender, message, recipient, key);
        public void RecordFlow(string trace) => Target?.RecordFlow(trace);
    }

    private readonly struct CacheKey(string target, object[] tuple)
    {
        public string Target { get; } = target;
        public object[] Tuple { get; } = tuple;
    }

    private sealed class CacheKeyComparer : IEqualityComparer<CacheKey>
    {
        public static readonly CacheKeyComparer Instance = new();
        public bool Equals(CacheKey x, CacheKey y) =>
            string.Equals(x.Target, y.Target, StringComparison.Ordinal)
            && TupleIdentityComparer.Instance.Equals(x.Tuple, y.Tuple);
        public int GetHashCode(CacheKey obj) =>
            HashCode.Combine(StringComparer.Ordinal.GetHashCode(obj.Target), TupleIdentityComparer.Instance.GetHashCode(obj.Tuple));
    }

    private enum EvalParamKind : byte { General, Integer, PlainScalar }

    private readonly BoundModule _hir;
    private readonly ParsedModule[] _modules;
    private readonly IReadOnlyList<string> _paths;
    private readonly TrulicProjectConfig? _config;
    private readonly CancellationToken _token;
    private readonly bool _reuse;
    private readonly bool _ownsStage;
    private readonly Func<ExecutionStage.LoadResult>? _compile;
    private readonly Dictionary<CacheKey, Observation> _evaluated = new(CacheKeyComparer.Instance);
    private readonly Dictionary<CacheKey, Observation> _emitted = new(CacheKeyComparer.Instance);
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly CoreEvaluationBudget _budget;
    private readonly CoreProgram? _sharedProgram;
    private readonly CoreBranchSites? _sharedSites;
    private SampleProgram? _sharedSampleProgram;
    private CoreEvaluator? _evaluator;
    private CoreEvaluatorParity.IndexedSites? _evaluatedSites;
    private ExecutionStage.LoadResult? _loaded;
    private CoreEvaluatorParity.IndexedSites? _emittedSites;
    private CapturingRunContext? _reusableEvalContext;
    private CapturingRunContext? _reusableEmitContext;
    private BatchRunProxy? _activeProxy;
    private bool _disposed;

    internal EngineBatch(BoundModule hir, IReadOnlyList<string> paths, TrulicProjectConfig? config = null,
        bool reuse = true, long maxSteps = CoreEvaluationBudget.DefaultSteps,
        Func<ExecutionStage.LoadResult>? compile = null, bool ownsStage = true,
        CoreProgram? sharedProgram = null, CoreBranchSites? sharedSites = null,
        CancellationToken token = default)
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
        _ownsStage = ownsStage;
        _budget = SampleProgram.Budget(maxSteps);
        _compile = compile;
        _sharedProgram = sharedProgram;
        _sharedSites = sharedSites;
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
        var entry = (_sharedProgram ?? SampleProgram.For(_hir).Program).Function(_hir.Name, function.Name);
        if (!CanInvoke(entry))
        {
            var unavailable = NewSearch(function, _hir, options);
            unavailable.Reason = entry is null ? "unsupported entry" : "the rule emits events";
            return unavailable;
        }
        var reuse = _reuse && options.Guided && options.Replay is null;
        var gaps = missed is { Count: > 0 } ? IndexGaps(missed) : null;
        var evaluator = EnsureEvaluator();
        if (compare)
            _evaluatedSites ??= CoreEvaluatorParity.IndexedSites.Build(evaluator.BranchTables);
        var core = evaluator.Program.Function(_hir.Name, function.Name);
        var takenIndex = SampleRun.TakenSiteIndex.For(function, evaluator.BranchTables, target);
        EvalParamKind[]? paramKinds = null;
        object?[]? evalArgBuf = null;
        if (core is not null)
        {
            var cp = core.Core.Parameters;
            paramKinds = new EvalParamKind[cp.Length];
            var analysis = core.Module.Analysis;
            for (var i = 0; i < cp.Length; i++)
            {
                if (cp[i].Type is { } pt
                    && analysis.ResolveBaseType(pt) is { AliasHops: 0, Base: { Identity: BoundTypeIdentity.BuiltIn { Name: var bName }, TypeArguments.Count: 0 } })
                {
                    paramKinds[i] = bName == "Integer" ? EvalParamKind.Integer
                        : bName is "Boolean" or "Decimal" or "String" or "Rational" ? EvalParamKind.PlainScalar
                        : EvalParamKind.General;
                }
            }
            evalArgBuf = new object?[cp.Length];
        }
        var inputs = InputsOf(function);
        var proxy = new BatchRunProxy();
        using var session = CapturingRunContext.OpenSession(proxy);
        _activeProxy = proxy;
        var sharedSample = _sharedProgram is not null
            ? (_sharedSampleProgram ??= SampleProgram.FromCoreProgram(_sharedProgram, _sharedSites))
            : null;
        try
        {
            return Explore(function, _hir, options with
            {
                Observe = trial => Observe(inputs, target, evaluator, core, paramKinds, evalArgBuf, takenIndex, trial, compare, reuse, gaps),
                Program = options.Program ?? sharedSample,
            }, _token);
        }
        finally
        {
            _activeProxy = null;
            proxy.Target = null;
        }
    }

    private CoreEvaluator EnsureEvaluator()
    {
        if (_evaluator is not null) return _evaluator;
        if (_sharedProgram is not null)
        {
            _evaluator = CoreEvaluator.Over(_sharedProgram, _sharedSites ?? CoreBranchSites.Of(_sharedProgram), _budget);
            return _evaluator;
        }
        if (_config is null && !_hir.Analysis.ReadsShadowedSubjectsByName)
        {
            var sample = SampleProgram.For(_hir);
            _evaluator = CoreEvaluator.Over(sample.Program, sample.Sites, _budget);
            return _evaluator;
        }
        var boundModules = new List<BoundModule>(_modules.Length);
        for (var i = 0; i < _modules.Length; i++)
        {
            var m = _modules[i];
            boundModules.Add(string.Equals(m.Name, _hir.Name, StringComparison.Ordinal) ? _hir : _hir.Declaring(m));
        }
        var program = CoreProgram.Build(boundModules, extraFunctions: null, _paths, _config);
        _evaluator = CoreEvaluator.Over(program, CoreBranchSites.Of(program), _budget);
        return _evaluator;
    }

    internal Trial? Replay(BoundFunctionDecl function, SearchInput input) =>
        Run(function, new(1, 0) { Replay = input }).Trials.SingleOrDefault();

    private Dictionary<(int, int), MissedOutcome> IndexGaps(IReadOnlySet<MissedOutcome> missed)
    {
        var evaluator = EnsureEvaluator();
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

    private void Observe(
        InputSlot[] inputs,
        string target,
        CoreEvaluator evaluator,
        CoreProgramFunction? core,
        EvalParamKind[]? paramKinds,
        object?[]? evalArgBuf,
        SampleRun.TakenSiteIndex takenIndex,
        Trial trial,
        bool compare,
        bool reuse,
        Dictionary<(int, int), MissedOutcome>? gaps)
    {
        object[] tuple;
        if (trial.Input.Values is ParameterTupleDictionary ptd)
        {
            tuple = ptd.Tuple;
        }
        else
        {
            tuple = new object[inputs.Length];
            for (var i = 0; i < tuple.Length; i++)
                tuple[i] = trial.Input.Values[inputs[i].Name];
        }
        CacheKey? key = reuse && !trial.Input.Source.HasFlag(InputSource.Draw)
            ? new CacheKey(target, tuple)
            : null;
        try
        {
            if (!CanInvoke(core)) throw new CoreEvaluationRefusal("unsupported entry");
            Observation left;
            if (key.HasValue && _evaluated.TryGetValue(key.Value, out var cachedLeft))
            {
                Hits++;
                left = cachedLeft;
            }
            else
            {
                evaluator.BeginRun(_token);
                var cp = core.Core.Parameters;
                var args = key.HasValue ? new object?[cp.Length] : evalArgBuf!;
                for (var i = 0; i < cp.Length; i++)
                {
                    var raw = tuple[i];
                    args[i] = paramKinds![i] switch
                    {
                        EvalParamKind.Integer when raw is BigInteger bi => (long)bi,
                        EvalParamKind.PlainScalar => raw,
                        _ => SampleValues.ToEvaluator(evaluator, raw, cp[i].Type!, core.Module, core.Core),
                    };
                }
                Evaluations++;
                left = CaptureDirectEval(target, evaluator, core, args, CapabilitiesOf(inputs, tuple), reusable: !key.HasValue);
                if (key.HasValue && left.Failure is null)
                    _evaluated.Add(key.Value, left);
            }
            trial.Result = Outcome(left);
            if (!takenIndex.IsEmpty && left.Evidence.Branches is { Count: > 0 } path)
                trial.Taken = takenIndex.ResolveSteps(path);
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

    private EngineComparison Compare(CoreProgramFunction core, CoreEvaluator evaluator, Observation left, CacheKey? key, object[] tuple)
    {
        var target = core.Target;
        _token.ThrowIfCancellationRequested();
        if (_loaded is null)
        {
            _loaded = _compile?.Invoke()
                ?? ExecutionStage.Load(_modules, _paths, _config, VerificationPipeline.BuildReferences(), _token);
            if (_loaded.Stage is not null)
                _emittedSites = CoreEvaluatorParity.IndexedSites.Build(_loaded.BranchTables);
        }
        var loaded = _loaded;
        if (loaded.Stage is null)
        {
            var codes = loaded.Diagnostics.Select(d => d.Code).Distinct().ToArray();
            throw new CoreEvaluationRefusal("emission failed" + (codes.Length == 0 ? "" : " (" + string.Join(", ", codes) + ")"));
        }
        var entry = EntryOf(core, loaded.Stage);
        Observation right;
        if (key.HasValue && _emitted.TryGetValue(key.Value, out var cachedRight))
        {
            Hits++;
            right = cachedRight;
        }
        else
        {
            right = InvokeEmitted(target, entry, tuple, reusable: !key.HasValue);
            if (key.HasValue && right.Failure is null)
                _emitted.Add(key.Value, right);
        }
        List<string>? differences = null;
        if (!entry.SameParameters) (differences ??= []).Add("ParameterTypes");
        if (!entry.SameReturnType) (differences ??= []).Add("ResultType");
        if (!EngineValues.Equal(left.Value, right.Value))
            (differences ??= []).Add(left.Failure is not null || right.Failure is not null ? "Defect" : "Result");
        if (!CoreEvaluatorParity.SameDecisions(left.Evidence.Branches, _evaluatedSites!, right.Evidence.Branches, _emittedSites!))
            (differences ??= []).Add("BranchPath");
        Func<string, bool> sigCheck = left.Evidence.CallCount == 1 && left.Evidence.SingleCallFunction == target
            ? AlwaysSameSignature
            : SameSignature;
        if (!left.Evidence.SameCalls(right.Evidence, EqualDelegate, sigCheck))
            (differences ??= []).Add("Calls");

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

        if (differences is null && left.Failure is null && right.Failure is null)
            return AgreementComparison;
        return new(ExplorationPolicyFunctions.CompareCalls(false, false, differences is { Count: > 0 }, left.Failure is not null),
            differences is null ? [] : differences, left.Failure, right.Failure);
    }

    private static readonly MethodInfo ToLongMethod = typeof(EngineBatch).GetMethod(nameof(ConvertToLong), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo EngineArgMethod = typeof(EngineValues).GetMethod(nameof(EngineValues.Argument), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static long ConvertToLong(object sample) =>
        sample is BigInteger bi ? (long)bi : (long)EngineValues.Argument(typeof(long), sample);

    private static Expression BuildArgExpr(Type pt, Expression elem)
    {
        if (pt == typeof(long))
            return Expression.Call(ToLongMethod, elem);
        if (pt == typeof(bool) || pt == typeof(decimal) || pt == typeof(string) || pt == typeof(Rational))
            return Expression.Convert(elem, pt);
        if (EngineValues.WrapperOf(pt) is { } wrapper)
            return Expression.New(wrapper, BuildArgExpr(wrapper.GetParameters()[0].ParameterType, elem));
        return Expression.Convert(Expression.Call(EngineArgMethod, Expression.Constant(pt), elem), pt);
    }

    private static Func<object[], object?> CompileDirectInvoker(MethodInfo method, ParameterInfo[] parameters)
    {
        var tupleParam = Expression.Parameter(typeof(object[]), "tuple");
        var argExprs = new Expression[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
            argExprs[i] = BuildArgExpr(parameters[i].ParameterType, Expression.ArrayIndex(tupleParam, Expression.Constant(i)));
        Expression call = Expression.Call(method, argExprs);
        if (call.Type != typeof(object))
            call = Expression.Convert(call, typeof(object));
        return Expression.Lambda<Func<object[], object?>>(call, tupleParam).Compile();
    }

    private static (Func<object[], object?[]> Builder, Func<object?[], object?> Invoker) CompileSplitInvoker(
        MethodInfo method, ParameterInfo[] parameters)
    {
        var tupleParam = Expression.Parameter(typeof(object[]), "tuple");
        var elems = new Expression[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
        {
            var built = BuildArgExpr(parameters[i].ParameterType, Expression.ArrayIndex(tupleParam, Expression.Constant(i)));
            elems[i] = built.Type == typeof(object) ? built : Expression.Convert(built, typeof(object));
        }
        var builder = Expression.Lambda<Func<object[], object?[]>>(
            Expression.NewArrayInit(typeof(object), elems), tupleParam).Compile();

        var argsParam = Expression.Parameter(typeof(object?[]), "args");
        var callArgs = new Expression[parameters.Length];
        for (var i = 0; i < parameters.Length; i++)
            callArgs[i] = Expression.Convert(Expression.ArrayIndex(argsParam, Expression.Constant(i)), parameters[i].ParameterType);
        Expression call = Expression.Call(method, callArgs);
        if (call.Type != typeof(object))
            call = Expression.Convert(call, typeof(object));
        var invoker = Expression.Lambda<Func<object?[], object?>>(call, argsParam).Compile();
        return (builder, invoker);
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
        var inputs = InputsOf(core.Declared);
        if (parameters.Length != inputs.Length) throw new CoreEvaluationRefusal("emitted parameter count differs");
        var same = parameters.Zip(inputs).All(pair => pair.Second.Capability
            ? pair.First.ParameterType.IsInstanceOfType(DefaultOf(pair.Second))
            : pair.Second.Type is { } bound && EngineValues.Matches(bound, pair.First.ParameterType, core.Module.Analysis, _config));
        var allPlain = true;
        for (var i = 0; i < parameters.Length; i++)
        {
            var pt = parameters[i].ParameterType;
            if (pt != typeof(long) && pt != typeof(bool) && pt != typeof(decimal) && pt != typeof(string) && pt != typeof(Rational))
            {
                allPlain = false;
                break;
            }
        }
        if (allPlain)
        {
            entry = new(method, EngineValues.Matches(expected, returned, core.Module.Analysis, _config), same,
                CompileDirectInvoker(method, parameters), null, null);
        }
        else
        {
            var (builder, invoker) = CompileSplitInvoker(method, parameters);
            entry = new(method, EngineValues.Matches(expected, returned, core.Module.Analysis, _config), same,
                null, builder, invoker);
        }
        _entries.Add(core.Target, entry);
        return entry;
    }

    private Observation InvokeEmitted(string target, Entry entry, object[] tuple, bool reusable)
    {
        if (entry.DirectInvoker is { } direct)
        {
            EmittedCalls++;
            return CaptureDirectEmit(target, direct, tuple, reusable);
        }
        object?[] args;
        try
        {
            args = entry.ArgBuilder!(tuple);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is { } inner && OperationalReason(inner) is null)
        {
            throw new CoreEvaluationRefusal("emitted input rejected");
        }
        catch (Exception ex) when (ex is AliasValidationException or RecordValidationException or LandingRejectionException)
        {
            throw new CoreEvaluationRefusal("emitted input rejected");
        }
        EmittedCalls++;
        return CaptureDirectEmitArray(target, entry.ArrayInvoker!, args, reusable);
    }

    private CapturingRunContext AcquireContext(bool evaluator, bool reusable)
    {
        if (reusable)
        {
            ref var slot = ref (evaluator ? ref _reusableEvalContext : ref _reusableEmitContext);
            if (slot is null)
                slot = new CapturingRunContext(CapabilityDefaults.Moment, CapabilityDefaults.CauseId,
                    CapabilityDefaults.Seed, _token, collation: CapabilityDefaults.Collation, computeTraceHash: false) { Evaluator = evaluator };
            else
                slot.ResetForReuse();
            return slot;
        }
        return new CapturingRunContext(CapabilityDefaults.Moment, CapabilityDefaults.CauseId,
            CapabilityDefaults.Seed, _token, collation: CapabilityDefaults.Collation, computeTraceHash: false) { Evaluator = evaluator };
    }

    private Observation CaptureDirectEval(string target, CoreEvaluator evaluator, CoreProgramFunction core, object?[] args,
        IReadOnlyDictionary<string, object?>? capabilities, bool reusable)
    {
        var context = AcquireContext(evaluator: true, reusable);
        var proxy = _activeProxy;
        if (proxy is not null)
        {
            proxy.Target = context;
            try
            {
                context.BeginSubject(target);
                try
                {
                    var value = core.EntryChecked
                        ? evaluator.Call(_hir.Name, core.Core.Name, args, capabilities, _token)
                        : evaluator.CallBody(core, args, capabilities);
                    _token.ThrowIfCancellationRequested();
                    return new(value, context);
                }
                finally
                {
                    context.EndSubject();
                }
            }
            catch (Exception ex)
            {
                return HandleCaptureException(ex, evaluator: true, wrapDirectly: true, context);
            }
            finally
            {
                proxy.Target = null;
            }
        }
        return Capture(target, evaluator: true, () => evaluator.Call(_hir.Name, core.Core.Name, args, capabilities, _token), reusable: reusable);
    }

    private Observation CaptureDirectEmitArray(string target, Func<object?[], object?> invoker, object?[] args, bool reusable)
    {
        var context = AcquireContext(evaluator: false, reusable);
        var proxy = _activeProxy;
        if (proxy is not null)
        {
            proxy.Target = context;
            try
            {
                context.BeginSubject(target);
                try
                {
                    var value = invoker(args);
                    _token.ThrowIfCancellationRequested();
                    return new(value, context);
                }
                finally
                {
                    context.EndSubject();
                }
            }
            catch (Exception ex)
            {
                return HandleCaptureException(ex, evaluator: false, wrapDirectly: true, context);
            }
            finally
            {
                proxy.Target = null;
            }
        }
        return Capture(target, evaluator: false, () => invoker(args), reusable: reusable, wrapDirectly: true);
    }

    private Observation CaptureDirectEmit(string target, Func<object[], object?> invoker, object[] tuple, bool reusable)
    {
        var context = AcquireContext(evaluator: false, reusable);
        var proxy = _activeProxy;
        if (proxy is not null)
        {
            proxy.Target = context;
            try
            {
                context.BeginSubject(target);
                try
                {
                    var value = invoker(tuple);
                    _token.ThrowIfCancellationRequested();
                    return new(value, context);
                }
                finally
                {
                    context.EndSubject();
                }
            }
            catch (Exception ex)
            {
                return HandleCaptureException(ex, evaluator: false, wrapDirectly: true, context);
            }
            finally
            {
                proxy.Target = null;
            }
        }
        return Capture(target, evaluator: false, () => invoker(tuple), reusable: reusable, wrapDirectly: true);
    }

    private Observation HandleCaptureException(Exception ex, bool evaluator, bool wrapDirectly, CapturingRunContext context)
    {
        _token.ThrowIfCancellationRequested();
        var error = ex is TargetInvocationException { InnerException: { } inner } ? inner : ex;
        if (CoreEvaluationRefusal.Within(error) is { } refusal) throw refusal;
        if (OperationalReason(error) is not null) throw new CoreEvaluationRefusal("resource limit") { ResourceLimit = true };
        if (error is ComputedRefusalException) throw new CoreEvaluationRefusal("computed refusal");
        if (!evaluator && !wrapDirectly && ex is not TargetInvocationException)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex).Throw();
        return new(error, context);
    }

    private static readonly object[] SmallBoxedBigIntegers = CreateSmallBigIntegers();
    private const int SmallMin = -16;
    private const int SmallMax = 64;

    private static object[] CreateSmallBigIntegers()
    {
        var arr = new object[SmallMax - SmallMin + 1];
        for (var i = SmallMin; i <= SmallMax; i++)
            arr[i - SmallMin] = new BigInteger(i);
        return arr;
    }

    private static SubjectOutcome Outcome(Observation observation)
    {
        var val = observation.Value;
        if (val is long lv)
            return new(SubjectOutcomeKind.Returned, lv >= SmallMin && lv <= SmallMax ? SmallBoxedBigIntegers[(int)(lv - SmallMin)] : new BigInteger(lv));
        if (val is bool or decimal or string or Rational)
            return new(SubjectOutcomeKind.Returned, val);
        if (val is Exception error)
            return new(SubjectOutcomeKind.Faulted, observation.Failure!, ReplayObservation.FaultOf(error));
        if (val is Result<object?, object?> result)
            return result.IsOk ? new(SubjectOutcomeKind.Returned, SampleValues.FromEvaluator(result.Value)!)
                : new(SubjectOutcomeKind.Rejected, SampleValues.FromEvaluator(result.Error)!);
        return new(SubjectOutcomeKind.Returned, SampleValues.FromEvaluator(val)!);
    }

    private Observation Capture(string target, bool evaluator, Func<object?> invoke, Action? prepare = null, bool reusable = false, bool wrapDirectly = false)
    {
        CapturingRunContext context;
        if (reusable)
        {
            ref var slot = ref (evaluator ? ref _reusableEvalContext : ref _reusableEmitContext);
            if (slot is null)
                slot = new CapturingRunContext(CapabilityDefaults.Moment, CapabilityDefaults.CauseId,
                    CapabilityDefaults.Seed, _token, collation: CapabilityDefaults.Collation, computeTraceHash: false) { Evaluator = evaluator };
            else
                slot.ResetForReuse();
            context = slot;
        }
        else
        {
            context = new CapturingRunContext(CapabilityDefaults.Moment, CapabilityDefaults.CauseId,
                CapabilityDefaults.Seed, _token, collation: CapabilityDefaults.Collation, computeTraceHash: false) { Evaluator = evaluator };
        }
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
            if (!evaluator && !wrapDirectly && ex is not TargetInvocationException) throw;
            return new(error, context);
        }
    }

    public void Dispose()
    {
        _evaluated.Clear();
        _emitted.Clear();
        _entries.Clear();
        if (_ownsStage)
            _loaded?.Stage?.Dispose();
        _disposed = true;
    }
}
