using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Verification.Internal;
using Trulic.Verification.Smt;
using Policy = Trulic.Verification.MutationPolicy;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Mutation;

internal sealed class MutationRunner : IMutationRunner
{
    private readonly IVariantExecutionStage _stage;
    private readonly IMutationVariantSource _variantSource;
    private readonly IEquivalenceProver _equivalenceProver;
    private readonly TaskScheduler _variantScheduler;
    private readonly Action? _drainStarting;
    // The clock a variant's time is read from (Stopwatch ticks); a test's clock in tests.
    private readonly Func<long> _timestamp;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private int _active;
    private bool _disposed;

    public MutationRunner(
        IVariantExecutionStage? stage = null,
        IMutationVariantSource? variantSource = null,
        IEquivalenceProver? equivalenceProver = null,
        TaskScheduler? variantScheduler = null,
        Action? drainStarting = null,
        Func<long>? timestamp = null)
    {
        _stage = stage ?? new ExecutionStageAdapter();
        _variantSource = variantSource ?? new GeneratorVariantSource();
        _equivalenceProver = equivalenceProver ?? new EquivalenceChecker();
        _variantScheduler = variantScheduler ?? TaskScheduler.Default;
        _drainStarting = drainStarting;
        _timestamp = timestamp ?? Stopwatch.GetTimestamp;
    }

    public MutationRunReport Run(
        MutationBaseline baseline,
        MutationRunOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        var effectiveOptions = options ?? new MutationRunOptions();

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _active++;
        }
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, _lifetime.Token);
            try
            {
                return RunCore(baseline, effectiveOptions, linked.Token);
            }
            catch (AggregateException e) when (linked.IsCancellationRequested
                && e.Flatten().InnerExceptions.All(inner => inner is OperationCanceledException))
            {
                throw new OperationCanceledException(e.Message, e, linked.Token);
            }
        }
        finally
        {
            lock (_gate)
            {
                _active--;
                Monitor.PulseAll(_gate);
            }
        }
    }

    public IReadOnlyList<(MutationVariant Variant, EquivalenceAssessment Assessment)> Reassess(
        MutationBaseline baseline,
        Func<string, bool> targets,
        Func<IReadOnlyList<MutationVariant>, IEnumerable<MutationVariant>> pick,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(pick);

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _active++;
        }
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, _lifetime.Token);
            var ordered = OrderedVariants(baseline, new MutationRunOptions { TargetFilter = targets }, new MutationOracleIndex(baseline));
            var chosen = pick(ordered.Select(o => o.Variant).ToList())
                .ToHashSet(ReferenceEqualityComparer.Instance);
            var results = new List<(MutationVariant, EquivalenceAssessment)>();
            foreach (var (moduleIndex, variant) in ordered)
            {
                if (!chosen.Contains(variant)) continue;
                linked.Token.ThrowIfCancellationRequested();
                results.Add((variant, _equivalenceProver.Check(
                    baseline.Modules[moduleIndex], baseline.Modules, variant, linked.Token)));
            }
            return results;
        }
        finally
        {
            lock (_gate)
            {
                _active--;
                Monitor.PulseAll(_gate);
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                while (_active > 0) Monitor.Wait(_gate);
                return;
            }
            _disposed = true;
        }
        _lifetime.Cancel();
        lock (_gate)
        {
            while (_active > 0) Monitor.Wait(_gate);
        }
        _lifetime.Dispose();
    }

    private MutationRunReport RunCore(
        MutationBaseline baseline, MutationRunOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var workScope = VerificationWork.Current.Value?.Scope("mutation");
        var oracle = new MutationOracleIndex(baseline, options.IncludeHostCallEdges);
        List<MutationVariant>? catalog = baseline.SkippedRows.Count > 0 || baseline.UntakenOutcomes.Count > 0 ? [] : null;
        var ordered = OrderedVariants(baseline, options, oracle, catalog);
        var references = new Lazy<MetadataReference[]>(VerificationPipeline.BuildReferences);
        var variantConfig = VariantAnalysisConfig(baseline.Config);

        var results = new MutationVariantResult[ordered.Count];
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, options.MaxDegreeOfParallelism),
            CancellationToken = cancellationToken,
        };
        var progress = options.Progress;
        // Stopwatch ticks each variant's workers spent, summed over the phases.
        var spent = new long[ordered.Count];
        progress?.Planned(ordered.Select(o => o.Variant).ToList());
        var links = MutationScope.LinksOf(baseline.Modules, baseline.ModulePaths);
        var scopes = ordered.Select(o => o.ModuleIndex).Distinct()
            .ToDictionary(m => m, m => MutationScope.Of(baseline, m, links));
        var forwardScopes = scopes.Keys.ToDictionary(m => m, m => BuildForwardScope(baseline, m));
        var cache = options.CacheRoot is null ? null : MutationOutcomeCache.ForRoot(options.CacheRoot);
        var anyCheckedTypes = ordered.Count > 0 && HasAnyCheckedType(baseline.Modules);
        var anyTypeTarget = anyCheckedTypes && ordered.Any(o => o.Variant.SubjectKind is not (MutationSubjectKind.Function or MutationSubjectKind.Unknown));
        var baselineHashState = ordered.Count > 0 && (anyTypeTarget || cache is not null)
            ? LogicHasher.CreateBaselineHashState(baseline.Modules)
            : null;
        var hostCode = scopes.Values.DistinctBy(scope => scope.Key)
            .ToDictionary(scope => scope.Key, scope => ExternImplSources(scope).Count > 0, StringComparer.Ordinal);
        // One full analysis per scope; a variant that changes one function body is analyzed against it (ADR-0049).
        var incremental = scopes.Values.DistinctBy(scope => scope.Key).ToDictionary(
            scope => scope.Key,
            scope => new Lazy<IncrementalAnalysis>(() => CreateIncrementalAnalysis(baseline, scope, variantConfig)),
            StringComparer.Ordinal);
        var analysisTally = new AnalysisTally();

        // The continuous oracle (ADR-0049): a pure scope runs its variants on the Core-IR evaluator only after its
        // baseline rows give the same evidence there as in the baseline's emitted C#.
        var trust = new ConcurrentDictionary<string, MutationEvaluatorStage.ScopeTrust>(StringComparer.Ordinal);
        if (_stage is ExecutionStageAdapter && options.UseEvaluator)
        {
            var pureScopes = scopes.Values.DistinctBy(scope => scope.Key).Where(scope => !hostCode[scope.Key]).ToList();
            progress?.PhaseStarted(MutationPhase.Check, pureScopes.Count, cached: 0);
            Parallel.ForEach(pureScopes, parallelOptions, scope =>
            {
                trust[scope.Key] = MutationEvaluatorStage.CheckScope(
                    baseline, scope, variantConfig, cancellationToken, incremental[scope.Key].Value.Baseline);
                progress?.Advanced(MutationPhase.Check);
            });
        }
        var evaluatorFallbacks = new ConcurrentQueue<string>();
        var pendingCacheWrites = cache is not null && !options.CacheReadOnly ? new ConcurrentBag<(string Key, byte[] Bytes)>() : null;
        var executedRows = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        progress?.PhaseStarted(MutationPhase.Prepare, ordered.Count, cached: 0);
        var prepared = new object[ordered.Count];
        var checkedList = new List<int>();
        var plainList = new List<int>(ordered.Count);
        var scopePriority = scopes.ToDictionary(
            kv => kv.Key,
            kv => (
                HasRoundingCheck: HasAnyRoundingCheck(kv.Value.Modules) ? 1 : 0,
                HasChecked: HasAnyCheckedType(kv.Value.Modules) ? 1 : 0,
                Count: kv.Value.Modules.Count));
        for (var k = 0; k < ordered.Count; k++)
        {
            if (scopePriority[ordered[k].ModuleIndex].HasChecked != 0) checkedList.Add(k);
            else plainList.Add(k);
        }
        if (checkedList.Count > 1)
        {
            checkedList.Sort((a, b) =>
            {
                var pa = scopePriority[ordered[a].ModuleIndex];
                var pb = scopePriority[ordered[b].ModuleIndex];
                var cmp = pb.HasRoundingCheck.CompareTo(pa.HasRoundingCheck);
                if (cmp != 0) return cmp;
                if (pa.HasRoundingCheck != 0)
                {
                    var ra = ordered[a].Variant.Op is MutationOp.RoundingDigitStep or MutationOp.RoundingModeFlip ? 1 : 0;
                    var rb = ordered[b].Variant.Op is MutationOp.RoundingDigitStep or MutationOp.RoundingModeFlip ? 1 : 0;
                    cmp = rb.CompareTo(ra);
                    if (cmp != 0) return cmp;
                }
                cmp = pb.Count.CompareTo(pa.Count);
                return cmp != 0 ? cmp : a.CompareTo(b);
            });
        }

        // Overlap the slowest rounding-digit landing proofs in the background while the rest of the pipeline runs.
        var deferredIndices = new List<int>();
        var deferredSet = new HashSet<int>();
        if (parallelOptions.MaxDegreeOfParallelism > 1 && ordered.Count > 8)
        {
            for (var c = 0; c < checkedList.Count && deferredIndices.Count < 4; c++)
            {
                var idx = checkedList[c];
                if (scopePriority[ordered[idx].ModuleIndex].HasRoundingCheck != 0
                    && ordered[idx].Variant.Op == MutationOp.RoundingDigitStep)
                {
                    deferredIndices.Add(idx);
                    deferredSet.Add(idx);
                }
            }
            if (deferredIndices.Count > 0)
                checkedList.RemoveAll(deferredSet.Contains);
        }

        var maxWorkers = Math.Max(1, parallelOptions.MaxDegreeOfParallelism);
        // Scale concurrent slow rounding Z3 proofs with available parallelism so linear proofs
        // and equivalence checks keep free SmtWorkerPool slots on both 4-core CI and many-core hosts.
        var roundingGateCapacity = Math.Max(1, Math.Min(4, maxWorkers / 2));
        using var roundingZ3Gate = new SemaphoreSlim(roundingGateCapacity, roundingGateCapacity);

        var scopeEquivalence = new ConcurrentDictionary<int, Lazy<ScopeEquivalenceState>>();
        ScopeEquivalenceState ScopeEqState(int moduleIndex) => scopeEquivalence.GetOrAdd(moduleIndex, static (m, arg) =>
            new Lazy<ScopeEquivalenceState>(() =>
            {
                var eqScope = EquivalenceChecker.ImportClosureOf(arg.Baseline.Modules[m], arg.Baseline.Modules);
                var graph = CallGraph.Build(eqScope);
                var taint = ExternTaintAnalyzer.From(graph);
                var hasExtern = graph.ExternNodes.Count > 0;
                var scopeKey = arg.Scopes[m].Key;
                var origProgram = arg.Trust.TryGetValue(scopeKey, out var st) ? st.Program : null;
                var origHir = m < arg.Baseline.BoundModules.Count ? arg.Baseline.BoundModules[m] : null;
                return new ScopeEquivalenceState(eqScope, origHir, origProgram, taint, graph, hasExtern);
            }), (Baseline: baseline, Scopes: scopes, Trust: trust)).Value;

        void RunPrepareItem(int index, bool reportProgress)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var started = _timestamp();
            var (moduleIndex, variant) = ordered[index];
            var scope = scopes[moduleIndex];
            var fscope = forwardScopes[moduleIndex];
            var gate = scopePriority[moduleIndex].HasRoundingCheck != 0 ? roundingZ3Gate : null;
            prepared[index] = Prepare(
                baseline, scope, fscope, baselineHashState, options, oracle, variantConfig, moduleIndex, variant,
                trust.GetValueOrDefault(scope.Key), cache, incremental[scope.Key].Value, analysisTally, ScopeEqState, cancellationToken, gate);
            if (prepared[index] is Pending { EvaluatorRefusal: { } refusal } refused)
            {
                evaluatorFallbacks.Enqueue(
                    $"{refused.Variant.TargetFqn} {refused.Variant.Op} at {refused.Variant.Location.Line}:{refused.Variant.Location.Column}: {refusal}");
            }
            else if (prepared[index] is Pending { Evaluated: { } ran, EvaluatedFromCache: false } evaluated)
            {
                // A run the evaluator finished goes to the outcome cache as a compiled run does, also when the
                // build is cancelled after it.
                foreach (var r in ran.Results)
                    executedRows.TryAdd($"{r.TargetFunction}::{r.EntryName}", 0);
                if (evaluated.CacheKey is { } key && pendingCacheWrites is not null
                    && MutationOutcomeCache.SerializeForPut(evaluated.Selected, ran) is { } bytes)
                {
                    pendingCacheWrites.Add((key, bytes));
                }
            }
            spent[index] = _timestamp() - started;
            if (reportProgress)
            {
                progress?.Advanced(MutationPhase.Prepare);
                if (prepared[index] is MutationVariantResult done)
                    progress?.Assessed(done, Stopwatch.GetElapsedTime(0, spent[index]));
            }
        }

        var deferredTasks = deferredIndices.Count > 0 ? new Task[deferredIndices.Count] : Array.Empty<Task>();
        for (var d = 0; d < deferredIndices.Count; d++)
        {
            var deferredIdx = deferredIndices[d];
            deferredTasks[d] = Task.Run(() => RunPrepareItem(deferredIdx, reportProgress: false), cancellationToken);
        }

        var checkedOrder = checkedList.ToArray();
        var plainOrder = plainList.ToArray();

        Task? cacheFlushTask = null;
        Task? hostExecTask = null;
        try
        {
            var z3Workers = checkedOrder.Length == 0 ? 0 : Math.Min(roundingGateCapacity, Math.Min(maxWorkers, checkedOrder.Length));
            var totalWorkers = Math.Min(maxWorkers, Math.Max(1, ordered.Count - deferredIndices.Count));
            var nextChecked = -1;
            var nextPlain = -1;
            Parallel.For(0, totalWorkers, parallelOptions, workerId =>
            {
                if (workerId < z3Workers)
                {
                    while (true)
                    {
                        var k = Interlocked.Increment(ref nextChecked);
                        if (k >= checkedOrder.Length) break;
                        RunPrepareItem(checkedOrder[k], reportProgress: true);
                    }
                }
                while (true)
                {
                    var k = Interlocked.Increment(ref nextPlain);
                    if (k >= plainOrder.Length) break;
                    RunPrepareItem(plainOrder[k], reportProgress: true);
                }
            });
            var pending = new List<int>();
            var fragments = new ExecutionStage.RunFragment?[ordered.Count];
            var evaluatorVariants = 0;
            var evaluatorCached = 0;
            for (var i = 0; i < prepared.Length; i++)
            {
                if (deferredSet.Contains(i)) continue;
                if (prepared[i] is MutationVariantResult done) results[i] = done;
                else pending.Add(i);
            }

            // A variant the evaluator ran, or found in the outcome cache, in its preparation needs no lookup and no run.
            var toLookUp = new List<int>(pending.Count);
            foreach (var i in pending)
            {
                if (((Pending)prepared[i]).Evaluated is { } evaluated)
                {
                    fragments[i] = evaluated;
                    if (((Pending)prepared[i]).EvaluatedFromCache) evaluatorCached++;
                    else evaluatorVariants++;
                }
                else
                {
                    toLookUp.Add(i);
                }
            }

            var keys = new string?[ordered.Count];
            var toRunFlags = new bool[toLookUp.Count];
            progress?.PhaseStarted(MutationPhase.Lookup, toLookUp.Count, cached: 0);
            var hasCacheablePending = cache is not null
                && toLookUp.Any(i => !hostCode[((Pending)prepared[i]).Scope.Key]);
            if (hasCacheablePending && baselineHashState is null)
                baselineHashState = LogicHasher.CreateBaselineHashState(baseline.Modules);
            Parallel.For(0, toLookUp.Count, parallelOptions, pIndex =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var started = _timestamp();
                var i = toLookUp[pIndex];
                var p = (Pending)prepared[i];
                keys[i] = cache is null || hostCode[p.Scope.Key] || baselineHashState is null
                    ? null
                    : cache.Key(baselineHashState, p.ModuleIndex, p.Variant.Module, p.Variant.TargetFqn, p.Selected);
                if (keys[i] is { } key && cache!.TryGet(key, p.Selected) is { } stored) fragments[i] = stored;
                else toRunFlags[pIndex] = true;
                spent[i] += _timestamp() - started;
                progress?.Advanced(MutationPhase.Lookup);
            });
            var toRun = new List<int>(toLookUp.Count);
            for (var pIndex = 0; pIndex < toLookUp.Count; pIndex++)
                if (toRunFlags[pIndex]) toRun.Add(toLookUp[pIndex]);
            cancellationToken.ThrowIfCancellationRequested();

            var compiledModules = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
            var knownModuleNames = baseline.Modules.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
            var hostRemaining = new List<int>();
            var pureRemaining = toRun;
            if (_stage is ExecutionStageAdapter && toRun.Count > 0)
            {
                var pureList = new List<int>(toRun.Count);
                foreach (var i in toRun)
                {
                    var p = (Pending)prepared[i];
                    if (hostCode[p.Scope.Key]) hostRemaining.Add(i);
                    else pureList.Add(i);
                }
                pureRemaining = pureList;
            }

            // Host scopes run as compiled C# in the background while the pure scopes compile and run.
            if (_stage is ExecutionStageAdapter && hostRemaining.Count > 0)
            {
                var bgParallelOptions = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, maxWorkers)),
                    CancellationToken = cancellationToken,
                };
                hostExecTask = Task.Run(() => RunHostVariants(
                    baseline, options, variantConfig, references.Value, bgParallelOptions,
                    knownModuleNames, hostRemaining, prepared, fragments, spent,
                    compiledModules, executedRows, cancellationToken), cancellationToken);
            }

            void Record(int i, Pending p, ExecutionStage.RunFragment fragment)
            {
                foreach (var r in fragment.Results)
                    executedRows.TryAdd($"{r.TargetFunction}::{r.EntryName}", 0);
                if (keys[i] is { } key && pendingCacheWrites is not null
                    && MutationOutcomeCache.SerializeForPut(p.Selected, fragment) is { } bytes)
                {
                    pendingCacheWrites.Add((key, bytes));
                }
            }

            var roslynPure = pureRemaining;

            ConcurrentDictionary<string, ExecutionStage.IncrementalVariantRunner>? scopedIncrementalRunners = null;
            if (_stage is ExecutionStageAdapter)
            {
                var unbatchedPure = roslynPure
                    .GroupBy(i => ((Pending)prepared[i]).Scope.Key, StringComparer.Ordinal)
                    .Where(grp => grp.Count() > 1)
                    .ToList();
                if (unbatchedPure.Count > 0)
                {
                    scopedIncrementalRunners = new ConcurrentDictionary<string, ExecutionStage.IncrementalVariantRunner>(StringComparer.Ordinal);
                    Parallel.ForEach(unbatchedPure, parallelOptions, grp =>
                    {
                        var firstPending = (Pending)prepared[grp.First()];
                        var scope = firstPending.Scope;
                        var useBaseline = firstPending.RunModules.Count == baseline.Modules.Count;
                        var runBaseModules = useBaseline ? baseline.Modules : scope.Modules;
                        var runBasePaths = useBaseline ? baseline.ModulePaths : scope.ModulePaths;
                        var scopeKnown = runBaseModules.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
                        var mutableModules = new HashSet<string>(StringComparer.Ordinal);
                        var manifestModules = new HashSet<string>(StringComparer.Ordinal);
                        foreach (var i in grp)
                        {
                            var p = (Pending)prepared[i];
                            mutableModules.Add(p.Variant.Module.Name);
                            foreach (var (targetFn, _) in p.Selected)
                            {
                                if (MutationScope.ResolveModuleName(targetFn, scopeKnown.Contains) is { } modName)
                                {
                                    mutableModules.Add(modName);
                                    manifestModules.Add(modName);
                                }
                            }
                        }
                        scopedIncrementalRunners[grp.Key] = new ExecutionStage.IncrementalVariantRunner(
                            runBaseModules, runBasePaths, variantConfig, references.Value, cancellationToken,
                            mutableModules, manifestModules);
                    });
                }
            }

            progress?.PhaseStarted(MutationPhase.Execute, toRun.Count, cached: toLookUp.Count - toRun.Count + evaluatorCached);
            ForEachVariant(roslynPure, parallelOptions, _variantScheduler, async i =>
            {
                var started = _timestamp();
                var p = (Pending)prepared[i];
                ExecutionStage.IncrementalVariantRunner? scopedRunner = null;
                scopedIncrementalRunners?.TryGetValue(p.Scope.Key, out scopedRunner);
                foreach (var m in p.RunModules)
                    compiledModules.TryAdd(m.Name, 0);
                fragments[i] = await Bounded(
                    scopedRunner is not null
                        ? IncrementalVariantCall(scopedRunner, p, cancellationToken)
                        : VariantCall(p, variantConfig, references.Value, cancellationToken),
                    options, cancellationToken).ConfigureAwait(false);
                if (fragments[i] is { } fragment)
                    Record(i, p, fragment);
                spent[i] += _timestamp() - started;
                progress?.Advanced(MutationPhase.Execute);
            });

            if (hostExecTask is not null)
            {
                hostExecTask.GetAwaiter().GetResult();
                hostExecTask = null;
                for (var h = 0; h < hostRemaining.Count; h++)
                    progress?.Advanced(MutationPhase.Execute);
            }

            // Flush remaining cache writes in parallel overlapped with Assess.
            if (pendingCacheWrites is { IsEmpty: false })
            {
                var writers = Math.Min(8, Math.Max(1, parallelOptions.MaxDegreeOfParallelism));
                cacheFlushTask = Task.Run(() =>
                {
                    Parallel.For(0, writers, new ParallelOptions { MaxDegreeOfParallelism = writers }, _ =>
                    {
                        while (pendingCacheWrites.TryTake(out var write))
                            cache!.WriteBytes(write.Key, write.Bytes);
                    });
                }, CancellationToken.None);
            }

            progress?.PhaseStarted(MutationPhase.Assess, pending.Count, cached: 0);
            Parallel.ForEach(pending, parallelOptions, i =>
            {
                var started = _timestamp();
                results[i] = Complete(baseline, options, (Pending)prepared[i], fragments[i], ScopeEqState, cancellationToken);
                spent[i] += _timestamp() - started;
                progress?.Advanced(MutationPhase.Assess);
                progress?.Assessed(results[i], Stopwatch.GetElapsedTime(0, spent[i]));
            });

            // Collect deferred background landing checks and complete any that remained pending.
            if (deferredTasks.Length > 0)
            {
                Task.WhenAll(deferredTasks).GetAwaiter().GetResult();
                foreach (var idx in deferredIndices)
                {
                    if (prepared[idx] is MutationVariantResult done)
                    {
                        results[idx] = done;
                        progress?.Assessed(done, Stopwatch.GetElapsedTime(0, spent[idx]));
                        continue;
                    }
                    var p = (Pending)prepared[idx];
                    var started = _timestamp();
                    var key = cache is null || hostCode[p.Scope.Key] || baselineHashState is null
                        ? null
                        : cache.Key(baselineHashState, p.ModuleIndex, p.Variant.Module, p.Variant.TargetFqn, p.Selected);
                    var fragment = p.Evaluated ?? (key is not null ? cache!.TryGet(key, p.Selected) : null);
                    if (p.Evaluated is not null && !p.EvaluatedFromCache)
                        evaluatorVariants++;
                    if (fragment is null)
                    {
                        foreach (var m in p.RunModules)
                            compiledModules.TryAdd(m.Name, 0);
                        fragment = Bounded(
                            VariantCall(p, variantConfig, references.Value, cancellationToken),
                            options, cancellationToken).GetAwaiter().GetResult();
                        if (fragment is not null)
                        {
                            foreach (var r in fragment.Results)
                                executedRows.TryAdd($"{r.TargetFunction}::{r.EntryName}", 0);
                            if (key is not null && !options.CacheReadOnly)
                                cache!.Put(key, p.Selected, fragment);
                        }
                    }
                    results[idx] = Complete(baseline, options, p, fragment, ScopeEqState, cancellationToken);
                    spent[idx] += _timestamp() - started;
                    progress?.Assessed(results[idx], Stopwatch.GetElapsedTime(0, spent[idx]));
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            var evaluatorUse = new MutationEvaluatorUse(
                evaluatorVariants,
                evaluatorFallbacks.Order(StringComparer.Ordinal).ToList(),
                trust.Values.SelectMany(t => t.Refusals).Order(StringComparer.Ordinal).ToList(),
                trust.Values.SelectMany(t => t.Differences).Order(StringComparer.Ordinal).ToList())
            {
                IncrementalAnalyses = analysisTally.Incremental,
                FullAnalyses = analysisTally.Full
                    .OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal)
                    .Select(pair => $"{pair.Value} variant(s): {pair.Key}").ToList(),
            };
            progress?.EvaluatorUsed(evaluatorUse);
            return new MutationRunReport(results, baseline.EffectiveOracleSize, baseline.RefusedVerifyRowCount)
            {
                Catalog = catalog,
                SkippedSubjects = oracle.FailedOwners,
                CompiledModules = compiledModules.Keys.OrderBy(n => n, StringComparer.Ordinal).ToList(),
                ExecutedRows = executedRows.Keys.OrderBy(n => n, StringComparer.Ordinal).ToList(),
                Evaluator = evaluatorUse,
            };
        }
        finally
        {
            if (deferredTasks.Length > 0)
            {
                try { Task.WhenAll(deferredTasks).GetAwaiter().GetResult(); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            }
            if (hostExecTask is not null)
            {
                try { hostExecTask.GetAwaiter().GetResult(); }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            }
            cacheFlushTask?.GetAwaiter().GetResult();
            // Writes a deferred preparation added after the flush started, or all of them when the build stopped early.
            if (pendingCacheWrites is not null)
            {
                while (pendingCacheWrites.TryTake(out var write))
                    cache!.WriteBytes(write.Key, write.Bytes);
            }
        }
    }

    private void RunHostVariants(
        MutationBaseline baseline,
        MutationRunOptions options,
        Trulic.Compiler.Config.TrulicProjectConfig? variantConfig,
        MetadataReference[] references,
        ParallelOptions parallelOptions,
        HashSet<string> knownModuleNames,
        List<int> hostIndices,
        object[] prepared,
        ExecutionStage.RunFragment?[] fragments,
        long[] spent,
        ConcurrentDictionary<string, byte> compiledModules,
        ConcurrentDictionary<string, byte> executedRows,
        CancellationToken cancellationToken)
    {
        foreach (var m in baseline.Modules)
            compiledModules.TryAdd(m.Name, 0);

        // Host code runs only as compiled C#: one incremental runner per scope, each variant in a collectible context.
        var runners = new ConcurrentDictionary<string, ExecutionStage.IncrementalVariantRunner>(StringComparer.Ordinal);
        var groups = hostIndices
            .GroupBy(i => ((Pending)prepared[i]).Scope.Key, StringComparer.Ordinal)
            .ToList();
        Parallel.ForEach(groups, parallelOptions, grp =>
        {
            var mutableModules = new HashSet<string>(StringComparer.Ordinal);
            var manifestModules = new HashSet<string>(StringComparer.Ordinal);
            foreach (var i in grp)
            {
                var p = (Pending)prepared[i];
                mutableModules.Add(p.Variant.Module.Name);
                foreach (var (targetFn, _) in p.Selected)
                {
                    if (MutationScope.ResolveModuleName(targetFn, knownModuleNames.Contains) is { } modName)
                    {
                        mutableModules.Add(modName);
                        manifestModules.Add(modName);
                    }
                }
            }
            runners[grp.Key] = new ExecutionStage.IncrementalVariantRunner(
                baseline.Modules, baseline.ModulePaths, variantConfig, references, cancellationToken,
                mutableModules, manifestModules);
        });

        ForEachVariant(hostIndices, parallelOptions, _variantScheduler, async i =>
        {
            var started = _timestamp();
            var p = (Pending)prepared[i];
            fragments[i] = await Bounded(
                IncrementalVariantCall(runners[p.Scope.Key], p, cancellationToken),
                options, cancellationToken).ConfigureAwait(false);
            if (fragments[i] is { } fragment)
            {
                foreach (var r in fragment.Results)
                    executedRows.TryAdd($"{r.TargetFunction}::{r.EntryName}", 0);
            }
            spent[i] += _timestamp() - started;
        });
    }

    private static IncrementalAnalysis CreateIncrementalAnalysis(
        MutationBaseline baseline, MutationScope scope, Trulic.Compiler.Config.TrulicProjectConfig? variantConfig)
    {
        if (baseline.Analysis is { } existing
            && existing.Modules.Count == scope.Modules.Count
            && scope.Modules.Select((m, idx) => ReferenceEquals(m, existing.Modules[idx])).All(same => same))
        {
            return IncrementalAnalysis.FromBaseline(scope.Modules, variantConfig, existing);
        }
        return IncrementalAnalysis.Of(scope.Modules, variantConfig, scope.AbsolutePaths, scope.ConfigDirectory);
    }

    internal IEnumerable<(int ModuleIndex, MutationVariant Variant)> Catalog(
        MutationBaseline baseline, Func<string, bool>? targetFilter = null)
    {
        var boundModules = _variantSource is GeneratorVariantSource ? baseline.BoundModules : null;
        for (var m = 0; m < baseline.Modules.Count; m++)
        {
            var module = baseline.Modules[m];
            var source = baseline.SourceOf(module)
                ?? throw new InvalidOperationException(
                    $"The mutation baseline holds no text for module '{module.Name}', so no variant of it can be written.");
            var variants = boundModules is not null
                ? MutationVariantGenerator.Generate(module, baseline.Modules, source, boundModules[m], targetFilter)
                : _variantSource.VariantsOf(module, baseline.Modules, source);
            foreach (var variant in MutationRatchet.InRunOrder(variants))
                yield return (m, variant);
        }
    }

    private List<(int ModuleIndex, MutationVariant Variant)> OrderedVariants(
        MutationBaseline baseline, MutationRunOptions options, MutationOracleIndex oracle, List<MutationVariant>? catalog = null)
    {
        Func<string, bool>? filter = options.TargetFqn is not null
            ? (options.TargetFilter is not null
                ? fqn => fqn == options.TargetFqn && options.TargetFilter(fqn)
                : fqn => fqn == options.TargetFqn)
            : options.TargetFilter;
        var all = new List<(int ModuleIndex, MutationVariant Variant)>();
        foreach (var (index, variant) in Catalog(baseline, filter))
        {
            if (options.TargetFqn is not null && variant.TargetFqn != options.TargetFqn
                || options.TargetFilter?.Invoke(variant.TargetFqn) == false)
                continue;
            catalog?.Add(variant);
            if (oracle.RowsFailed(variant)) continue;
            if (baseline.UntakenOutcomes.TryGetValue(MutationOracleIndex.OutcomeTarget(variant), out var untaken)
                && oracle.RequiredOutcomes(variant).Any(untaken.Contains))
                continue;
            all.Add((index, variant));
        }
        return all;
    }

    private sealed record ForwardScope(
        string Key,
        int[] Indices,
        List<ParsedModule> Modules,
        List<string> ModulePaths,
        List<string> AbsolutePaths,
        string? ConfigDirectory);

    private static ForwardScope BuildForwardScope(MutationBaseline baseline, int moduleIndex)
    {
        var byName = new Dictionary<string, int>(baseline.Modules.Count, StringComparer.Ordinal);
        for (var i = 0; i < baseline.Modules.Count; i++)
            byName[baseline.Modules[i].Name] = i;

        var reached = new HashSet<int> { moduleIndex };
        var queue = new Queue<int>();
        queue.Enqueue(moduleIndex);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            foreach (var imp in ImportsOf(baseline.Modules[cur]))
            {
                if (imp.ModulePath is { } path && byName.TryGetValue(path, out var dep) && reached.Add(dep))
                    queue.Enqueue(dep);
            }
        }

        var indices = reached.OrderBy(i => i).ToArray();
        var mods = new List<ParsedModule>(indices.Length);
        var paths = new List<string>(indices.Length);
        var abs = new List<string>(indices.Length);
        for (var k = 0; k < indices.Length; k++)
        {
            var idx = indices[k];
            mods.Add(baseline.Modules[idx]);
            paths.Add(baseline.ModulePaths[idx]);
            abs.Add(baseline.AbsolutePaths[idx]);
        }
        var key = string.Join("\0", mods.Select(m => m.Name));
        return new ForwardScope(key, indices, mods, paths, abs, baseline.ConfigDirectory);
    }

    private static bool HasUnchangedPublicInterface(ParsedModule baseMod, ParsedModule varMod)
    {
        if (IsExternModule(baseMod) || IsExternModule(varMod)
            || !string.Equals(baseMod.Name, varMod.Name, StringComparison.Ordinal)
            || baseMod.ImplPaths.Count != varMod.ImplPaths.Count)
            return false;
        for (var i = 0; i < baseMod.ImplPaths.Count; i++)
            if (!string.Equals(baseMod.ImplPaths[i], varMod.ImplPaths[i], StringComparison.Ordinal)) return false;

        var baseHir = HirBinder.Bind(baseMod, [baseMod]);
        var varHir = HirBinder.Bind(varMod, [varMod]);
        if (baseHir.Imports.Length != varHir.Imports.Length
            || baseHir.Declarations.Length != varHir.Declarations.Length)
            return false;
        for (var i = 0; i < baseHir.Imports.Length; i++)
        {
            var bi = baseHir.Imports[i];
            var vi = varHir.Imports[i];
            if (!string.Equals(bi.Module, vi.Module, StringComparison.Ordinal)
                || !string.Equals(bi.Alias, vi.Alias, StringComparison.Ordinal)
                || !bi.Types.SequenceEqual(vi.Types, StringComparer.Ordinal))
                return false;
        }

        for (var d = 0; d < baseHir.Declarations.Length; d++)
        {
            if (ReferenceEquals(baseHir.Declarations[d].Syntax, varHir.Declarations[d].Syntax)) continue;
            if (!SameDeclarationInterface(baseHir.Declarations[d], varHir.Declarations[d])) return false;
        }
        return true;
    }

    private static bool SameDeclarationInterface(BoundDecl left, BoundDecl right) => (left, right) switch
    {
        (BoundFunctionDecl a, BoundFunctionDecl b) =>
            string.Equals(a.Name, b.Name, StringComparison.Ordinal)
            && a.Kind == b.Kind
            && a.Visibility == b.Visibility
            && SameTypeRef(a.ReturnType, b.ReturnType)
            && SameTypeRefs(a.Rejects, b.Rejects)
            && SameParameters(a.Parameters, b.Parameters)
            && a.Capabilities.SequenceEqual(b.Capabilities, StringComparer.Ordinal)
            && SameTags(a.Tags, b.Tags)
            && SameTags(a.ReturnTags, b.ReturnTags)
            && a.Fulfills.SequenceEqual(b.Fulfills, StringComparer.Ordinal)
            && string.Equals(a.Because, b.Because, StringComparison.Ordinal)
            && ContainsEmitNode(a) == ContainsEmitNode(b),
        (BoundTypeAliasDecl a, BoundTypeAliasDecl b) =>
            string.Equals(a.Name, b.Name, StringComparison.Ordinal)
            && a.Visibility == b.Visibility
            && SameTypeRef(a.Base, b.Base)
            && SameCheckRejections(a.Checks, b.Checks),
        (BoundShapeDecl a, BoundShapeDecl b) =>
            string.Equals(a.Name, b.Name, StringComparison.Ordinal)
            && a.Visibility == b.Visibility
            && SameFields(a.Fields, b.Fields)
            && a.TypeParameters.SequenceEqual(b.TypeParameters, StringComparer.Ordinal)
            && SameTypeRefs(a.Traits, b.Traits)
            && SameTags(a.Tags, b.Tags)
            && SameCheckRejections(a.Checks, b.Checks)
            && SameTransitionInterface(a.Transitions, b.Transitions),
        (BoundEntityDecl a, BoundEntityDecl b) =>
            string.Equals(a.Name, b.Name, StringComparison.Ordinal)
            && a.Visibility == b.Visibility
            && SameFields(a.Fields, b.Fields)
            && a.TypeParameters.SequenceEqual(b.TypeParameters, StringComparer.Ordinal)
            && a.Identity.SequenceEqual(b.Identity, StringComparer.Ordinal)
            && SameTypeRefs(a.Traits, b.Traits)
            && SameTags(a.Tags, b.Tags)
            && SameCheckRejections(a.Checks, b.Checks)
            && SameTransitionInterface(a.Transitions, b.Transitions),
        (BoundUnionDecl a, BoundUnionDecl b) =>
            string.Equals(a.Name, b.Name, StringComparison.Ordinal)
            && a.Visibility == b.Visibility
            && SameVariants(a.Variants, b.Variants)
            && a.TypeParameters.SequenceEqual(b.TypeParameters, StringComparer.Ordinal)
            && SameTypeRefs(a.TypeCases, b.TypeCases)
            && SameTransitionInterface(a.Transitions, b.Transitions),
        (BoundErrorDecl a, BoundErrorDecl b) =>
            string.Equals(a.Name, b.Name, StringComparison.Ordinal)
            && a.Visibility == b.Visibility
            && SameVariants(a.Variants, b.Variants),
        (BoundEnumDecl a, BoundEnumDecl b) =>
            string.Equals(a.Name, b.Name, StringComparison.Ordinal)
            && a.Visibility == b.Visibility
            && a.Members.Length == b.Members.Length
            && a.Members.Zip(b.Members, (x, y) =>
                string.Equals(x.Name, y.Name, StringComparison.Ordinal)
                && x.Value == y.Value
                && string.Equals(x.Alias, y.Alias, StringComparison.Ordinal)).All(same => same),
        (BoundTraitDecl a, BoundTraitDecl b) =>
            string.Equals(a.Name, b.Name, StringComparison.Ordinal)
            && a.Visibility == b.Visibility
            && SameFields(a.Fields, b.Fields),
        (BoundTagDecl a, BoundTagDecl b) =>
            string.Equals(a.Name, b.Name, StringComparison.Ordinal)
            && a.Propagates == b.Propagates
            && a.Redacts == b.Redacts
            && SameFields(a.Fields, b.Fields),
        (BoundProjectionDecl a, BoundProjectionDecl b) =>
            string.Equals(a.Name, b.Name, StringComparison.Ordinal)
            && SameTypeRef(a.EventUnion, b.EventUnion)
            && ((a.Rejects is null && b.Rejects is null)
                || (a.Rejects is not null && b.Rejects is not null && SameTypeRef(a.Rejects, b.Rejects))),
        _ => false,
    };

    private static bool SameTypeRef(BoundTypeRef a, BoundTypeRef b) =>
        string.Equals(a.Spelling, b.Spelling, StringComparison.Ordinal);

    private static bool SameTypeRefs(ImmutableArray<BoundTypeRef> a, ImmutableArray<BoundTypeRef> b) =>
        a.Length == b.Length && a.Zip(b, SameTypeRef).All(same => same);

    private static bool SameExpr(BoundExpr? a, BoundExpr? b) =>
        AstShape.BoundDifference(a, b) is null;

    private static bool SameTags(ImmutableArray<BoundTag> a, ImmutableArray<BoundTag> b) =>
        a.Length == b.Length && a.Zip(b, (x, y) =>
            string.Equals(x.Name, y.Name, StringComparison.Ordinal)
            && x.Arguments.Length == y.Arguments.Length
            && x.Arguments.Zip(y.Arguments, SameExpr).All(same => same)).All(same => same);

    private static bool SameParameters(ImmutableArray<BoundParameter> a, ImmutableArray<BoundParameter> b) =>
        a.Length == b.Length && a.Zip(b, (x, y) =>
            string.Equals(x.Name, y.Name, StringComparison.Ordinal)
            && SameTypeRef(x.Type, y.Type)
            && SameTags(x.Tags, y.Tags)).All(same => same);

    private static bool SameFields(ImmutableArray<BoundField> a, ImmutableArray<BoundField> b) =>
        a.Length == b.Length && a.Zip(b, (x, y) =>
            string.Equals(x.Name, y.Name, StringComparison.Ordinal)
            && SameTypeRef(x.Type, y.Type)
            && SameTags(x.Tags, y.Tags)
            && SameExpr(x.Default, y.Default)).All(same => same);

    private static bool SameVariants(ImmutableArray<BoundVariant> a, ImmutableArray<BoundVariant> b) =>
        a.Length == b.Length && a.Zip(b, (x, y) =>
            string.Equals(x.Name, y.Name, StringComparison.Ordinal)
            && SameFields(x.Fields, y.Fields)).All(same => same);

    private static bool ContainsEmitNode(BoundNode node) =>
        HirWalk.DescendantsAndSelf(node).OfType<BoundEmit>().Any();

    private static bool SameCheckRejections(ImmutableArray<BoundCheck> a, ImmutableArray<BoundCheck> b)
    {
        if (a.Length != b.Length) return false;
        for (var i = 0; i < a.Length; i++)
            if (!SameExpr(a[i].Rejects, b[i].Rejects)) return false;
        return true;
    }

    private static bool SameTransitionInterface(BoundTransitions? a, BoundTransitions? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (!string.Equals(a.TargetField, b.TargetField, StringComparison.Ordinal)
            || !a.Capabilities.SequenceEqual(b.Capabilities, StringComparer.Ordinal)
            || !string.Equals(a.InitState, b.InitState, StringComparison.Ordinal)
            || a.WholeRecord != b.WholeRecord
            || a.Decorated != b.Decorated
            || a.Decorating != b.Decorating
            || a.Handles.Length != b.Handles.Length
            || !SameTransitionEntries(a.Entries, b.Entries))
            return false;
        for (var i = 0; i < a.Handles.Length; i++)
        {
            if (!SameTypeRef(a.Handles[i].Union, b.Handles[i].Union)
                || !SameTransitionEntries(a.Handles[i].Facts, b.Handles[i].Facts))
                return false;
        }
        return true;
    }

    private static bool SameTransitionEntries(ImmutableArray<BoundTransitionEntry> a, ImmutableArray<BoundTransitionEntry> b)
    {
        if (a.Length != b.Length) return false;
        for (var i = 0; i < a.Length; i++)
        {
            var ea = a[i];
            var eb = b[i];
            if (!string.Equals(ea.Name, eb.Name, StringComparison.Ordinal)
                || !SameParameters(ea.Parameters, eb.Parameters)
                || ea.IsCreation != eb.IsCreation
                || !SameExpr(ea.OtherwiseRejects, eb.OtherwiseRejects)
                || ea.Arrows.Length != eb.Arrows.Length)
                return false;
            if ((ea.Clauses is null) != (eb.Clauses is null)) return false;
            if (ea.Clauses is not null && !SameCheckRejections(ea.Clauses.Checks, eb.Clauses!.Checks))
                return false;
            for (var j = 0; j < ea.Arrows.Length; j++)
            {
                var aa = ea.Arrows[j];
                var ab = eb.Arrows[j];
                if (aa.FromInit != ab.FromInit
                    || !SameCheckRejections(aa.Checks, ab.Checks))
                    return false;
            }
        }
        return true;
    }

    private object Prepare(
        MutationBaseline baseline,
        MutationScope scope,
        ForwardScope forwardScope,
        LogicHasher.BaselineHashState? baselineHashState,
        MutationRunOptions options,
        MutationOracleIndex oracle,
        Trulic.Compiler.Config.TrulicProjectConfig? variantConfig,
        int moduleIndex,
        MutationVariant variant,
        MutationEvaluatorStage.ScopeTrust? trust,
        MutationOutcomeCache? cache,
        IncrementalAnalysis analyses,
        AnalysisTally analysisTally,
        Func<int, ScopeEquivalenceState> scopeEqState,
        CancellationToken cancellationToken,
        SemaphoreSlim? landingZ3Gate = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var target = variant.TargetFqn;

        var relevant = baseline.OracleRows
            .Where(r => scope.Holds(r.TargetFunction) && oracle.SubjectReaches(r, variant))
            .ToList();
        var qualified = new List<VerificationResult>(relevant.Count);
        var disqualifiedCount = 0;
        foreach (var row in relevant)
        {
            if (oracle.RowEntangled(row, variant)) disqualifiedCount++;
            else qualified.Add(row);
        }

        // Fast path: provably validity-preserving single-expression body mutations patch baseline HIR + CoreIR
        // directly without re-parsing text, re-running incremental semantic analysis, or re-lowering.
        if (analyses.Unavailable is null
            && trust is { Program: { } fastBaselineProgram }
            && moduleIndex < baseline.BoundModules.Count
            && variant.SubjectKind == MutationSubjectKind.Function
            && variant.Edit is not null)
        {
            var baseModName = baseline.Modules[moduleIndex].Name;
            var baseHir = baseline.BoundModules[moduleIndex];
            var fnName = SimpleName(variant.TargetFqn);
            var baseFn = fastBaselineProgram.Function(baseModName, fnName);
            if (baseFn is not null
                && analyses.CanPatchFunction(IndexOf(scope.Indices, moduleIndex), fnName)
                && Compiler.CoreIr.Evaluation.CoreMutationPatcher.TryPatch(
                    baseHir, baseFn, variant,
                    (analyses.ScopeFeatures & IncrementalAnalysis.ScopeFeatureFlags.HasCheckedType) != 0,
                    out var patchedBound, out var patchedCore))
            {
                var declIdx = FindFunctionDeclIndex(baseHir, fnName);
                if (declIdx >= 0)
                {
                    analysisTally.Record(null);
                    if (baseline.Modules.Count == 1)
                    {
                        var capturedDeclIdx = declIdx;
                        var capturedBound = patchedBound;
                        variant.Edit.SetPreboundCache(m => baseHir.WithReplacedFunction(capturedDeclIdx, capturedBound, baseHir.Analysis, m));
                    }
                    if (qualified.Count == 0 && relevant.Count > 0)
                    {
                        return Finish(
                            variant, MutationOutcomePolicy.Classify(false, oracleEmpty: true, MutationOutcomePolicy.AgreesSignal),
                            oracleRowCount: 0, disqualifiedCount, executedRowCount: 0, siteReached: false,
                            equivalenceAssessment: null);
                    }
                    var fastRequired = oracle.RequiredSteps(variant);
                    var fastCovering = qualified
                        .Where(r => oracle.RowCoversSite(r, fastRequired, variant))
                        .ToList();
                    if (fastCovering.Count == 0)
                    {
                        var uncoveredOutcome = MutationOutcomePolicy.Classify(
                            false, oracleEmpty: false, MutationOutcomePolicy.AgreesSignal);
                        var uncoveredAssessment = ApplyProofAndEquivalence(
                            baseline, [], moduleIndex, variant, options, ref uncoveredOutcome,
                            () =>
                            {
                                var fastCandHir = baseHir.WithReplacedFunction(declIdx, patchedBound, baseHir.Analysis, variant.Module);
                                var fastOverlay = fastBaselineProgram.WithReplacedFunction(baseModName, fastCandHir, patchedBound, patchedCore);
                                var eqState = scopeEqState(moduleIndex);
                                return (eqState.EqScope, new EquivalenceContext(
                                    eqState.OriginalHir, eqState.OriginalProgram, eqState.OriginalTaint, eqState.OriginalCallGraph,
                                    eqState.HasExternInScope, fastCandHir, fastOverlay));
                            },
                            cancellationToken);
                        return Finish(
                            variant, uncoveredOutcome,
                            qualified.Count, disqualifiedCount, executedRowCount: 0, siteReached: false,
                            uncoveredAssessment);
                    }
                    var fastSelected = new HashSet<(string, string)>(fastCovering.Count);
                    for (var c = 0; c < fastCovering.Count; c++)
                        fastSelected.Add((fastCovering[c].TargetFunction, fastCovering[c].EntryName));
                    if (trust.Admits(fastSelected))
                    {
                        string? fastKey = null;
                        if (cache is not null && baselineHashState is not null)
                        {
                            fastKey = cache.Key(baselineHashState, moduleIndex, variant.Module, variant.TargetFqn, fastSelected);
                            if (fastKey is not null && cache.TryGet(fastKey, fastSelected) is { } fastStored)
                            {
                                return new Pending(moduleIndex, variant, scope, [], [], fastSelected, qualified.Count, disqualifiedCount)
                                {
                                    Evaluated = fastStored,
                                    EvaluatedFromCache = true,
                                    PatchedDeclIndex = declIdx,
                                    PatchedBoundFunction = patchedBound,
                                };
                            }
                        }
                        using var fastWorkScope = VerificationWork.Current.Value?.Scope("variant");
                        var fastEvaluated = MutationEvaluatorStage.RunPatchedFunctionVariant(
                            fastBaselineProgram, baseModName, baseHir, patchedBound, patchedCore,
                            fastSelected, out var fastRefusal, out var fastOverlayProg, cancellationToken);
                        if (fastEvaluated is not null)
                        {
                            return new Pending(moduleIndex, variant, scope, [], [], fastSelected, qualified.Count, disqualifiedCount)
                            {
                                Evaluated = fastEvaluated,
                                EvaluatorRefusal = fastRefusal,
                                CacheKey = fastKey,
                                OverlayProgram = fastOverlayProg,
                                PatchedDeclIndex = declIdx,
                                PatchedBoundFunction = patchedBound,
                            };
                        }
                        // Evaluator refused patched variant: fall through to Roslyn with materialized module.
                        var fallbackSubst = Substitute(baseline.Modules, moduleIndex, variant.Module);
                        var fallbackRunMods = scope.ForRun(scope.Substitute(moduleIndex, variant.Module), baseline.Modules);
                        return new Pending(moduleIndex, variant, scope, fallbackSubst, fallbackRunMods, fastSelected, qualified.Count, disqualifiedCount)
                        {
                            EvaluatorRefusal = fastRefusal,
                            CacheKey = fastKey,
                            PatchedDeclIndex = declIdx,
                            PatchedBoundFunction = patchedBound,
                        };
                    }
                }
            }
        }

        var substituted = Substitute(baseline.Modules, moduleIndex, variant.Module);
        var scoped = scope.Substitute(moduleIndex, variant.Module);

        bool analysisRejected;
        IReadOnlyList<ParsedModule> analyzedModules;
        ModuleAnalysisSet? typed;
        IReadOnlyList<BoundModule>? analyzedBound = null;
        var changed = analyses.Analyze(IndexOf(scope.Indices, moduleIndex), variant.Module, out var fullBecause);
        analysisTally.Record(fullBecause);
        if (changed is not null)
        {
            analysisRejected = Internal.VerificationPipeline.TheBuildRejects(baseline.Judging(changed.ModuleDiagnostics), variantConfig);
            analyzedModules = changed.Modules;
            typed = changed.Typed;
            if (baseline.Modules.Count == 1
                && moduleIndex < baseline.BoundModules.Count
                && changed is { ChangedDeclarationIndex: >= 0, ChangedBoundFunction: { } changedFnBound, SkeletonHir: { } skelHirBound }
                && changed.ChangedDeclarationIndex < baseline.BoundModules[moduleIndex].Declarations.Length)
            {
                var baseHirForCache = baseline.BoundModules[moduleIndex];
                var restoredFn = changedFnBound;
                if (baseHirForCache.Declarations[changed.ChangedDeclarationIndex] is BoundFunctionDecl baseFnForCache
                    && (restoredFn.Verify.IsEmpty && !baseFnForCache.Verify.IsEmpty
                        || restoredFn.Forall.IsEmpty && !baseFnForCache.Forall.IsEmpty))
                {
                    restoredFn = restoredFn with { Verify = baseFnForCache.Verify, Forall = baseFnForCache.Forall };
                }
                HirBinder.CacheSingleModule(
                    variant.Module,
                    baseHirForCache.WithReplacedFunction(changed.ChangedDeclarationIndex, restoredFn, skelHirBound.Analysis, variant.Module));
            }
        }
        else if (forwardScope.Indices.Length < scope.Indices.Count
            && HasUnchangedPublicInterface(baseline.Modules[moduleIndex], variant.Module))
        {
            // Type-check mutations can reject constant arguments in importing modules as sure landing failures,
            // so include importers that transitively reference the mutated declaration (and their imports).
            var isTypeMutation = variant.SubjectKind != MutationSubjectKind.Function;
            var subsetIndices = new HashSet<int>();
            var scopeIdxByName = new Dictionary<string, int>(scoped.Count, StringComparer.Ordinal);
            for (var k = 0; k < scoped.Count; k++)
                scopeIdxByName[scoped[k].Name] = k;
            var queue = new Queue<int>();
            for (var k = 0; k < scoped.Count; k++)
            {
                var name = scoped[k].Name;
                var inForward = false;
                for (var f = 0; f < forwardScope.Modules.Count; f++)
                {
                    if (string.Equals(forwardScope.Modules[f].Name, name, StringComparison.Ordinal))
                    {
                        inForward = true;
                        break;
                    }
                }
                if (inForward
                    || (isTypeMutation
                        && (baselineHashState is null || baselineHashState.ModuleTransitivelyReferences(scoped[k], variant.TargetFqn))))
                {
                    if (subsetIndices.Add(k))
                        queue.Enqueue(k);
                }
            }
            while (queue.Count > 0)
            {
                var cur = queue.Dequeue();
                foreach (var imp in ImportsOf(scoped[cur]))
                {
                    if (imp.ModulePath is { } path && scopeIdxByName.TryGetValue(path, out var dep) && subsetIndices.Add(dep))
                        queue.Enqueue(dep);
                }
            }

            if (subsetIndices.Count < scoped.Count)
            {
                var orderedSubset = subsetIndices.OrderBy(k => k).ToArray();
                var subMods = new List<ParsedModule>(orderedSubset.Length);
                var subAbs = new List<string>(orderedSubset.Length);
                for (var s = 0; s < orderedSubset.Length; s++)
                {
                    var k = orderedSubset[s];
                    subMods.Add(scoped[k]);
                    subAbs.Add(scope.AbsolutePaths[k]);
                }
                var analysis = SemanticAnalyzer.AnalyzeForMutation(
                    subMods, variantConfig, subAbs, scope.ConfigDirectory);
                analysisRejected = Internal.VerificationPipeline.TheBuildRejects(baseline.Judging(analysis), variantConfig);
                var analyzedByName = new Dictionary<string, ParsedModule>(analysis.Modules.Count, StringComparer.Ordinal);
                foreach (var m in analysis.Modules)
                    analyzedByName[m.Name] = m;
                var merged = new List<ParsedModule>(scoped.Count);
                foreach (var m in scoped)
                    merged.Add(analyzedByName.TryGetValue(m.Name, out var am) ? am : m);
                analyzedModules = merged;
                typed = analysis.Analyses;
                analyzedBound = analysis.Bound;
            }
            else
            {
                var analysis = SemanticAnalyzer.AnalyzeForMutation(
                    scoped, variantConfig, scope.AbsolutePaths, scope.ConfigDirectory);
                analysisRejected = Internal.VerificationPipeline.TheBuildRejects(baseline.Judging(analysis), variantConfig);
                analyzedModules = analysis.Modules;
                typed = analysis.Analyses;
                analyzedBound = analysis.Bound;
            }
        }
        else
        {
            var analysis = SemanticAnalyzer.AnalyzeForMutation(
                scoped, variantConfig, scope.AbsolutePaths, scope.ConfigDirectory);
            analysisRejected = Internal.VerificationPipeline.TheBuildRejects(baseline.Judging(analysis), variantConfig);
            analyzedModules = analysis.Modules;
            typed = analysis.Analyses;
            analyzedBound = analysis.Bound;
        }

        var landingRejected = false;
        if (!analysisRejected && HasAnyCheckedType(scoped))
        {
            BoundModule? preboundVariantHir = null;
            if (changed is { ChangedDeclarationIndex: >= 0, ChangedBoundFunction: { } changedFn, SkeletonHir: { } skelHir }
                && moduleIndex < baseline.BoundModules.Count
                && changed.ChangedDeclarationIndex < baseline.BoundModules[moduleIndex].Declarations.Length)
            {
                preboundVariantHir = baseline.BoundModules[moduleIndex].WithReplacedFunction(
                    changed.ChangedDeclarationIndex, changedFn, skelHir.Analysis, variant.Module);
            }
            if (landingZ3Gate is not null)
            {
                landingZ3Gate.Wait(cancellationToken);
                try
                {
                    landingRejected = TargetLandingRejected(scoped, scope.ModulePaths, variant, baselineHashState, preboundVariantHir, analyzedBound, cancellationToken);
                }
                finally
                {
                    landingZ3Gate.Release();
                }
            }
            else
            {
                landingRejected = TargetLandingRejected(scoped, scope.ModulePaths, variant, baselineHashState, preboundVariantHir, analyzedBound, cancellationToken);
            }
        }

        if (analysisRejected || landingRejected)
        {
            return Finish(
                variant, MutationOutcomePolicy.Classify(true, oracleEmpty: false, MutationOutcomePolicy.AgreesSignal),
                qualified.Count, disqualifiedCount, executedRowCount: 0, siteReached: false,
                equivalenceAssessment: null);
        }

        if (qualified.Count == 0 && relevant.Count > 0)
        {
            return Finish(
                variant, MutationOutcomePolicy.Classify(false, oracleEmpty: true, MutationOutcomePolicy.AgreesSignal),
                oracleRowCount: 0, disqualifiedCount, executedRowCount: 0, siteReached: false,
                equivalenceAssessment: null);
        }

        var requiredSteps = oracle.RequiredSteps(variant);
        var covering = qualified
            .Where(r => oracle.RowCoversSite(r, requiredSteps, variant))
            .ToList();
        if (covering.Count == 0)
        {
            var uncoveredOutcome = MutationOutcomePolicy.Classify(
                false, oracleEmpty: false, MutationOutcomePolicy.AgreesSignal);
            var uncoveredAssessment = ApplyProofAndEquivalence(
                baseline, substituted, moduleIndex, variant, options, ref uncoveredOutcome,
                () => BuildEquivalenceContext(scopeEqState(moduleIndex), variant, changed, overlayProgram: null),
                cancellationToken);
            return Finish(
                variant, uncoveredOutcome,
                qualified.Count, disqualifiedCount, executedRowCount: 0, siteReached: false,
                uncoveredAssessment);
        }

        var selected = new HashSet<(string, string)>(
            covering.Select(r => (r.TargetFunction, r.EntryName)));
        var runModules = scope.ForRun(analyzedModules, baseline.Modules);
        if (trust is not null && trust.Admits(selected))
        {
            // An evaluator run is keyed in the outcome cache as a compiled run is, so a later build reuses it.
            var key = cache is null || baselineHashState is null
                ? null
                : cache.Key(baselineHashState, moduleIndex, variant.Module, variant.TargetFqn, selected);
            if (key is not null && cache!.TryGet(key, selected) is { } stored)
            {
                return new Pending(moduleIndex, variant, scope, substituted, runModules, selected, qualified.Count, disqualifiedCount)
                {
                    Evaluated = stored,
                    EvaluatedFromCache = true,
                };
            }
            // The evaluator binds over the typing this analysis did, so a variant costs no second typing (ADR-0049).
            using var workScope = VerificationWork.Current.Value?.Scope("variant");
            ExecutionStage.RunFragment? evaluated;
            string? refusal;
            Compiler.CoreIr.Evaluation.CoreProgram? overlayProgram = null;
            if (trust.Program is { } baselineProgram
                && changed is { SkeletonHir: { } skeletonHir, ChangedBoundFunction: { } changedFn })
            {
                evaluated = MutationEvaluatorStage.RunSingleFunctionVariant(
                    baselineProgram, variant.Module.Name, skeletonHir, changedFn, selected, out refusal, out overlayProgram, cancellationToken);
            }
            else if (trust.Program is { } baselineProgramForMod
                && analyzedBound is { Count: > 0 }
                && analyzedBound.FirstOrDefault(b => string.Equals(b.Name, variant.Module.Name, StringComparison.Ordinal)) is { } variantBoundMod
                && ReferenceEquals(variantBoundMod.Syntax, variant.Module))
            {
                evaluated = MutationEvaluatorStage.RunSingleModuleVariant(
                    baselineProgramForMod, variant.Module.Name, variantBoundMod, runModules, selected, out refusal, cancellationToken);
            }
            else
            {
                evaluated = MutationEvaluatorStage.RunVariant(
                    runModules, scope.RunModulePaths, variantConfig, typed, selected, out refusal, cancellationToken);
            }
            return new Pending(moduleIndex, variant, scope, substituted, runModules, selected, qualified.Count, disqualifiedCount)
            {
                Evaluated = evaluated,
                EvaluatorRefusal = refusal,
                CacheKey = key,
                IncrementalChange = changed,
                OverlayProgram = overlayProgram,
            };
        }
        return new Pending(moduleIndex, variant, scope, substituted, runModules, selected,
            qualified.Count, disqualifiedCount)
        {
            IncrementalChange = changed,
        };
    }

    private static int IndexOf(IReadOnlyList<int> indices, int moduleIndex)
    {
        for (var k = 0; k < indices.Count; k++)
        {
            if (indices[k] == moduleIndex)
                return k;
        }
        return -1;
    }

    /// <summary>How many variants were analyzed over their changed function only, and why the others were not.</summary>
    internal sealed class AnalysisTally
    {
        private int _incremental;

        public int Incremental => Volatile.Read(ref _incremental);

        public ConcurrentDictionary<string, int> Full { get; } = new(StringComparer.Ordinal);

        public void Record(string? fullBecause)
        {
            if (fullBecause is null) Interlocked.Increment(ref _incremental);
            else Full.AddOrUpdate(fullBecause, 1, (_, count) => count + 1);
        }
    }

    private static List<(string HintName, string SourceText)> ExternImplSources(MutationScope scope) =>
        VerificationPipeline.CollectExternImplSources(scope.Modules, scope.ModulePaths, out _, out _);

    private sealed record Pending(
        int ModuleIndex,
        MutationVariant Variant,
        MutationScope Scope,
        List<ParsedModule> Substituted,
        List<ParsedModule> RunModules,
        HashSet<(string, string)> Selected,
        int QualifiedCount,
        int DisqualifiedCount)
    {
        /// <summary>The rows the Core-IR evaluator gave the variant in its preparation, if it ran there.</summary>
        public ExecutionStage.RunFragment? Evaluated { get; init; }

        /// <summary>Why the evaluator refused the variant, which then runs as compiled C#.</summary>
        public string? EvaluatorRefusal { get; init; }

        public IncrementalAnalysis.Result? IncrementalChange { get; init; }

        public Compiler.CoreIr.Evaluation.CoreProgram? OverlayProgram { get; init; }

        /// <summary>Whether <see cref="Evaluated"/> came from the outcome cache rather than an evaluator run.</summary>
        public bool EvaluatedFromCache { get; init; }

        /// <summary>The outcome-cache key of the evaluator run, if the run has one.</summary>
        public string? CacheKey { get; init; }

        public int PatchedDeclIndex { get; init; } = -1;

        public BoundFunctionDecl? PatchedBoundFunction { get; init; }
    }

    private static int FindFunctionDeclIndex(BoundModule hir, string functionName)
    {
        var decls = hir.Declarations;
        for (var i = 0; i < decls.Length; i++)
            if (decls[i] is BoundFunctionDecl fn && string.Equals(fn.Name, functionName, StringComparison.Ordinal))
                return i;
        return -1;
    }

    private static void ForEachVariant(
        List<int> items, ParallelOptions options, TaskScheduler scheduler, Func<int, Task> body)
    {
        var token = options.CancellationToken;
        var failures = new ConcurrentQueue<Exception>();
        var next = -1;
        var workers = new Task[Math.Min(options.MaxDegreeOfParallelism, items.Count)];
        for (var w = 0; w < workers.Length; w++)
            workers[w] = Worker();
        Task.WhenAll(workers).GetAwaiter().GetResult();

        if (failures.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            return;
        }
        if (token.IsCancellationRequested
            && failures.All(e => e is OperationCanceledException oce && oce.CancellationToken == token))
        {
            ExceptionDispatchInfo.Throw(failures.First());
        }
        throw new AggregateException(failures);

        async Task Worker()
        {
            int item;
            while (failures.IsEmpty && !token.IsCancellationRequested
                && (item = Interlocked.Increment(ref next)) < items.Count)
            {
                try
                {
                    var index = items[item];
                    await Task.Factory.StartNew(
                            () => body(index), CancellationToken.None, TaskCreationOptions.DenyChildAttach, scheduler)
                        .Unwrap().ConfigureAwait(false);
                }
#pragma warning disable CA1031 // Every failure is kept and rethrown after the loop.
                catch (Exception e)
#pragma warning restore CA1031
                {
                    failures.Enqueue(e);
                }
            }
        }
    }

    private static Func<ExecutionStage.RunFragment> IncrementalVariantCall(
        ExecutionStage.IncrementalVariantRunner runner,
        Pending p,
        CancellationToken cancellationToken) =>
        () => runner.Run(
            p.RunModules, p.Scope.RunModulePaths,
            e => p.Selected.Contains((e.TargetFunction, e.Name)),
            cancellationToken,
            mutatedModuleName: p.Variant.Module.Name);

    private Func<ExecutionStage.RunFragment> VariantCall(
        Pending p,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        MetadataReference[] references,
        CancellationToken cancellationToken)
    {
        var stage = _stage;
        return () => stage.Run(
            p.RunModules, p.Scope.RunModulePaths, config, references,
            e => p.Selected.Contains((e.TargetFunction, e.Name)),
            cancellationToken);
    }

    private async Task<ExecutionStage.RunFragment?> Bounded(
        Func<ExecutionStage.RunFragment?> execute,
        MutationRunOptions options,
        CancellationToken cancellationToken)
    {
        // Generated code runs on pool threads only (ADR-0043).
        var stageCall = Task.Factory.StartNew(
            execute, CancellationToken.None, TaskCreationOptions.DenyChildAttach, _variantScheduler);
        if (!await Settles(stageCall, options.VariantWallClock, cancellationToken).ConfigureAwait(false))
        {
            if (cancellationToken.IsCancellationRequested)
            {
                _drainStarting?.Invoke();
                await Settles(stageCall, options.VariantWallClock, CancellationToken.None).ConfigureAwait(false);
            }
            // Nobody reads the abandoned call's result or failure.
            _ = stageCall.ContinueWith(
                static call => _ = call.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
        var fragment = await stageCall.ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return fragment;
    }

    private static async Task<bool> Settles(Task call, TimeSpan clock, CancellationToken cancellationToken)
    {
        using var expiry = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var first = await Task.WhenAny(call, Task.Delay(clock, expiry.Token)).ConfigureAwait(false);
        await expiry.CancelAsync().ConfigureAwait(false);
        return first == call;
    }

    private MutationVariantResult Complete(
        MutationBaseline baseline,
        MutationRunOptions options,
        Pending pending,
        ExecutionStage.RunFragment? timedFragment,
        Func<int, ScopeEquivalenceState> scopeEqState,
        CancellationToken cancellationToken)
    {
        var variant = pending.Variant;
        var moduleIndex = pending.ModuleIndex;
        var substituted = pending.Substituted;
        var disqualifiedCount = pending.DisqualifiedCount;
        var qualifiedCount = pending.QualifiedCount;
        if (timedFragment is null)
        {
            return Finish(
                variant,
                MutationOutcomePolicy.Classify(
                    false, oracleEmpty: false, MutationOutcomePolicy.InfrastructureLossSignal),
                qualifiedCount, disqualifiedCount, executedRowCount: 0, siteReached: true,
                equivalenceAssessment: null);
        }
        var fragment = timedFragment;

        var infrastructureLoss = !fragment.Executed || fragment.Diagnostics.Any(
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var folded = infrastructureLoss
            ? MutationOutcomePolicy.InfrastructureLossSignal
            : MutationOutcomePolicy.FoldRows(fragment.Results);
        var outcome = MutationOutcomePolicy.Classify(false, oracleEmpty: false, folded);

        var equivalenceAssessment = ApplyProofAndEquivalence(
            baseline, substituted, moduleIndex, variant, options, ref outcome,
            () => BuildEquivalenceContext(scopeEqState(moduleIndex), variant, pending.IncrementalChange, pending.OverlayProgram, pending.PatchedDeclIndex, pending.PatchedBoundFunction),
            cancellationToken);

        var result = Finish(
            variant, outcome, qualifiedCount, disqualifiedCount,
            executedRowCount: infrastructureLoss ? 0 : fragment.Results.Count,
            siteReached: true, equivalenceAssessment);
        if (result.Outcome is not (MutationVariantOutcome.DistinguishedByRowFailure or MutationVariantOutcome.DistinguishedByDefect))
            return result;
        return result with
        {
            FailedRows = fragment.Results.Where(row => row.State == VerificationState.Failed)
                .OrderBy(row => row.TargetFunction, StringComparer.Ordinal).ThenBy(row => row.EntryName, StringComparer.Ordinal)
                .Select(row => (row.TargetFunction, row.EntryName)).ToArray(),
        };
    }

    private sealed record ScopeEquivalenceState(
        ParsedModule[] EqScope,
        BoundModule? OriginalHir,
        Compiler.CoreIr.Evaluation.CoreProgram? OriginalProgram,
        ExternTaintAnalyzer OriginalTaint,
        CallGraph OriginalCallGraph,
        bool HasExternInScope);

    private static (ParsedModule[] EqScope, EquivalenceContext Context) BuildEquivalenceContext(
        ScopeEquivalenceState state,
        MutationVariant variant,
        IncrementalAnalysis.Result? changed,
        Compiler.CoreIr.Evaluation.CoreProgram? overlayProgram,
        int patchedDeclIndex = -1,
        BoundFunctionDecl? patchedBoundFunction = null)
    {
        BoundModule? candidateHir = null;
        if (state.OriginalHir is { } origHir)
        {
            if (patchedDeclIndex >= 0 && patchedBoundFunction is not null && patchedDeclIndex < origHir.Declarations.Length)
            {
                candidateHir = origHir.WithReplacedFunction(
                    patchedDeclIndex, patchedBoundFunction, origHir.Analysis, variant.Module);
            }
            else if (changed is { ChangedDeclarationIndex: >= 0, ChangedBoundFunction: { } changedFn, SkeletonHir: { } skelHir }
                && changed.ChangedDeclarationIndex < origHir.Declarations.Length)
            {
                candidateHir = origHir.WithReplacedFunction(
                    changed.ChangedDeclarationIndex, changedFn, skelHir.Analysis, variant.Module);
            }
        }
        var candidateProgram = overlayProgram;
        if (candidateProgram is null && state.OriginalProgram is { } origProg && candidateHir is not null)
        {
            var fn = patchedBoundFunction ?? changed?.ChangedBoundFunction;
            if (fn is not null)
            {
                try
                {
                    var lowered = Compiler.CoreIr.CoreLowerer.LowerFunction(candidateHir, fn);
                    candidateProgram = origProg.WithReplacedFunction(variant.Module.Name, candidateHir, fn, lowered);
                }
#pragma warning disable CA1031
                catch (Exception)
#pragma warning restore CA1031
                {
                    candidateProgram = null;
                }
            }
        }
        return (state.EqScope, new EquivalenceContext(
            state.OriginalHir, state.OriginalProgram, state.OriginalTaint, state.OriginalCallGraph,
            state.HasExternInScope, candidateHir, candidateProgram));
    }

    private EquivalenceAssessment? ApplyProofAndEquivalence(
        MutationBaseline baseline,
        List<ParsedModule> substituted,
        int moduleIndex,
        MutationVariant variant,
        MutationRunOptions options,
        ref Policy.MutationOutcome outcome,
        Func<(ParsedModule[] EqScope, EquivalenceContext Context)> buildEq,
        CancellationToken cancellationToken)
    {
        var work = VerificationWork.Current.Value;
        var next = Policy.MutationPolicyFunctions.Plan(outcome, options.IncludeProofTier, options.CheckEquivalence);
        if (next is Policy.NextCheck.Variants.CheckClaims)
        {
            var effectiveSubst = substituted.Count > 0 ? substituted : Substitute(baseline.Modules, moduleIndex, variant.Module);
            outcome = MutationOutcomePolicy.ApplyProofTier(
                outcome, ProofTierDistinguishes(baseline, effectiveSubst, moduleIndex, variant, cancellationToken));
            next = Policy.MutationPolicyFunctions.Plan(outcome, false, options.CheckEquivalence);
        }
        if (next is not Policy.NextCheck.Variants.CompareResults) return null;
        work?.Decision(variant.TargetFqn, nameof(Policy.NextCheck.Variants.CompareResults));

        var eq = buildEq();
        using var workScope = VerificationWork.Current.Value?.Scope("equivalence");
        var assessment = _equivalenceProver is EquivalenceChecker checker
            ? checker.Check(baseline.Modules[moduleIndex], eq.EqScope, variant, eq.Context, cancellationToken)
            : _equivalenceProver.Check(baseline.Modules[moduleIndex], eq.EqScope, variant, cancellationToken);
        outcome = MutationOutcomePolicy.ApplyEquivalence(outcome, assessment.Verdict);
        return assessment;
    }

    private static bool ProofTierDistinguishes(
        MutationBaseline baseline,
        List<ParsedModule> substituted,
        int moduleIndex,
        MutationVariant variant,
        CancellationToken cancellationToken)
    {
        if (variant.SubjectKind is not (MutationSubjectKind.Function or MutationSubjectKind.Union
            or MutationSubjectKind.Shape or MutationSubjectKind.Entity))
            return false;
        var targetName = SimpleName(variant.TargetFqn);
        var baselineProofs = baseline.Results
            .Where(r => r.State == VerificationState.Verified
                && string.Equals(r.TargetFunction, variant.TargetFqn, StringComparison.Ordinal)
                && VerificationStatePolicy.IsForall(r))
            .ToList();
        if (baselineProofs.Count == 0) return false;

        VerificationWork.Current.Value?.Decision(variant.TargetFqn, nameof(Policy.NextCheck.Variants.CheckClaims));
        using var workScope = VerificationWork.Current.Value?.Scope("variantClaim");
        var output = RerunForallClaims(baseline, substituted, moduleIndex, targetName, cancellationToken,
            baselineProofs.Select(r => r.EntryName).ToHashSet(StringComparer.Ordinal));
        return output.Results.Any(r => MutationOutcomePolicy.ProofFlipDistinguishes(r.State));
    }

    internal static ProofConjectureDispatcher.Output RerunForallClaims(
        MutationBaseline baseline,
        IReadOnlyList<ParsedModule> substituted,
        int moduleIndex,
        string targetName,
        CancellationToken cancellationToken,
        IReadOnlySet<string>? verified = null) =>
        ProofConjectureDispatcher.RunForVariant(
            substituted, baseline.ModulePaths,
            substituted[moduleIndex].Name, targetName, verified,
            targetHashes: baseline.TargetHashes,
            cancellationToken: cancellationToken);

    private static MutationVariantResult Finish(
        MutationVariant variant,
        Policy.MutationOutcome outcome,
        int oracleRowCount,
        int disqualifiedCount,
        int executedRowCount,
        bool siteReached,
        EquivalenceAssessment? equivalenceAssessment)
    {
        if (VerificationWork.Current.Value is { } work)
        {
            var reason = outcome is Policy.MutationOutcome.Variants.Indistinguishable && equivalenceAssessment is not null
                ? "open" + equivalenceAssessment.Verdict
                : Policy.MutationPolicyFunctions.Plan(outcome, false, false).GetType().Name;
            work.Decision(variant.TargetFqn, reason);
        }
        return new(variant,
            MutationOutcomePolicy.FromPolicy(outcome),
            oracleRowCount,
            disqualifiedCount,
            executedRowCount,
            siteReached,
            MutationOutcomePolicy.CountsInDenominator(outcome),
            equivalenceAssessment);
    }

    internal static Trulic.Compiler.Config.TrulicProjectConfig? VariantAnalysisConfig(
        Trulic.Compiler.Config.TrulicProjectConfig? config)
    {
        if (config?.ModuleNames is null
            || config.ModuleNames.Mode == Trulic.Compiler.Config.ModuleNamesMode.Declared)
        {
            return config;
        }
        return config with { ModuleNames = null };
    }

    private static readonly HashSet<ModuleVcClaim> LandingClaimsOnly = [ModuleVcClaim.AliasLanding];
    private static readonly HashSet<ModuleVcClaim> LandingAndInvariantClaims =
        [ModuleVcClaim.AliasLanding, ModuleVcClaim.InvariantPreservation];

    private static IEnumerable<CheckClauseSyntax> TypeChecks(IReadOnlyList<ParsedModule> modules) =>
        modules.SelectMany(module => module.Declarations).SelectMany(declaration => declaration switch
        {
            TypeAliasDeclarationSyntax alias => alias.Checks,
            RecordDeclarationSyntax record => record.Checks,
            _ => [],
        });

    private static bool HasAnyRoundingCheck(IReadOnlyList<ParsedModule> modules) =>
        TypeChecks(modules).Any(check => check.Condition?.Node.DescendantNodesAndSelf()
            .Any(node => node.Kind == SyntaxKind.RoundedExpression) == true);

    private static bool HasAnyCheckedType(IReadOnlyList<ParsedModule> modules) => TypeChecks(modules).Any();

    private static bool TargetLandingRejected(
        List<ParsedModule> modules, IReadOnlyList<string> modulePaths, MutationVariant variant,
        LogicHasher.BaselineHashState? baselineHashState,
        BoundModule? preboundVariantHir,
        IReadOnlyList<BoundModule>? analyzedBound,
        CancellationToken cancellationToken)
    {
        var target = variant.TargetFqn;
        var typeTarget = variant.Module.Declarations.Any(declaration =>
            declaration is TypeAliasDeclarationSyntax or RecordDeclarationSyntax { Checks.Count: > 0 }
            && $"{variant.Module.Name}.{declaration.Name}" == target);
        if (!typeTarget && preboundVariantHir is not null)
        {
            var fnName = SimpleName(target);
            if (preboundVariantHir.Declaration<BoundFunctionDecl>(fnName) is { } fn
                && !Compiler.CoreIr.Evaluation.CoreMutationPatcher.FunctionUsesCheckedTypes(fn, preboundVariantHir.Analysis))
            {
                return false;
            }
        }
        var judged = new HashSet<string>(StringComparer.Ordinal) { variant.Module.Name };
        if (typeTarget)
        {
            ImportersOf(modules, judged);
            if (baselineHashState is not null)
            {
                for (var m = 0; m < modules.Count; m++)
                {
                    var mod = modules[m];
                    if (string.Equals(mod.Name, variant.Module.Name, StringComparison.Ordinal))
                        continue;
                    if (judged.Contains(mod.Name) && !baselineHashState.ModuleTransitivelyReferences(mod, target))
                        judged.Remove(mod.Name);
                }
            }
        }
        Func<string, bool> rootFilter = typeTarget
            ? (baselineHashState is not null
                ? fqn => baselineHashState.TransitivelyReferences(fqn, target)
                : static _ => true)
            : fqn => string.Equals(fqn, target, StringComparison.Ordinal);
        Func<int, BoundModule?>? prebound = null;
        if (!typeTarget && preboundVariantHir is not null)
        {
            prebound = i => string.Equals(modules[i].Name, variant.Module.Name, StringComparison.Ordinal) ? preboundVariantHir : null;
        }
        else if (analyzedBound is { Count: > 0 })
        {
            Dictionary<string, BoundModule>? byName = null;
            prebound = i =>
            {
                byName ??= analyzedBound.ToDictionary(b => b.Name, StringComparer.Ordinal);
                return byName.TryGetValue(modules[i].Name, out var b) && ReferenceEquals(b.Syntax, modules[i]) ? b : null;
            };
        }
        var subjects = ModuleVcGenerator.CollectSubjects(
                modules, modulePaths, judged,
                landingCache: null,
                claimFilter: typeTarget ? LandingAndInvariantClaims : LandingClaimsOnly,
                proveOnly: true,
                rootFilter: rootFilter,
                prebound: prebound,
                cancellationToken: cancellationToken)
            .Where(subject => subject.Claim == ModuleVcClaim.AliasLanding
                    && (typeTarget || string.Equals(subject.TargetFunction, target, StringComparison.Ordinal))
                || subject.Claim == ModuleVcClaim.InvariantPreservation
                    && subject.TargetFunction.StartsWith(target + ".", StringComparison.Ordinal))
            .OrderBy(subject => subject.TargetFunction.StartsWith(variant.Module.Name + ".", StringComparison.Ordinal) ? 0 : 1)
            .ToList();
        for (var i = 0; i < subjects.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var output = ModuleVcGenerator.Discharge([subjects[i]], maxParallelSmt: 1, cancellationToken: cancellationToken);
            if (MutationOutcomePolicy.ProofFlipDistinguishes(output.Results[0].State))
                return true;
        }
        return false;
    }

    private static void ImportersOf(List<ParsedModule> modules, HashSet<string> names)
    {
        bool added;
        do
        {
            added = false;
            foreach (var module in modules)
                if (!names.Contains(module.Name)
                    && ImportsOf(module).Any(import => import.ModulePath is { } path && names.Contains(path)))
                    added |= names.Add(module.Name);
        }
        while (added);
    }

    private static IReadOnlyList<ImportSyntax> ImportsOf(ParsedModule module) =>
        module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax ? syntax.Imports : [];

    private static bool IsExternModule(ParsedModule module) =>
        module.SyntaxTree is { } tree && ModuleSyntax.Of(tree)?.IsExtern == true;

    private static List<ParsedModule> Substitute(
        IReadOnlyList<ParsedModule> modules, int index, ParsedModule replacement)
    {
        var list = new List<ParsedModule>(modules.Count);
        for (var i = 0; i < modules.Count; i++)
            list.Add(i == index ? replacement : modules[i]);
        return list;
    }

    private static string SimpleName(string qualified)
    {
        var idx = qualified.LastIndexOf('.');
        return idx >= 0 ? qualified.Substring(idx + 1) : qualified;
    }
}
