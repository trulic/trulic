using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Verification.Internal;
using Trulic.Verification.Smt;
using Policy = Trulic.Verification.MutationPolicy;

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
        var oracle = new MutationOracleIndex(baseline, options.IncludeHostCallEdges);
        var ordered = OrderedVariants(baseline, options, oracle);
        var references = VerificationPipeline.BuildReferences();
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
        progress?.PhaseStarted(MutationPhase.Prepare, ordered.Count, cached: 0);
        var hostNames = MutationScope.HostNamesOf(baseline.Modules, baseline.ModulePaths);
        var scopes = ordered.Select(o => o.ModuleIndex).Distinct()
            .ToDictionary(m => m, m => MutationScope.Of(baseline, m, hostNames));
        var forwardScopes = scopes.Keys.ToDictionary(m => m, m => BuildForwardScope(baseline, m));
        var distinctForwardScopes = forwardScopes.Values.DistinctBy(s => s.Key).ToList();
        var scopeContextsByKey = new ConcurrentDictionary<string, SemanticAnalyzer.ScopeMutationContext>(StringComparer.Ordinal);
        Parallel.ForEach(distinctForwardScopes, parallelOptions, fscope =>
        {
            scopeContextsByKey[fscope.Key] = SemanticAnalyzer.CreateScopeMutationContext(
                fscope.Modules, variantConfig, fscope.AbsolutePaths, fscope.ConfigDirectory);
        });
        var cache = options.CacheRoot is null ? null : MutationOutcomeCache.ForRoot(options.CacheRoot);
        var anyCheckedTypes = ordered.Count > 0 && HasAnyCheckedType(baseline.Modules);
        var baselineHashState = ordered.Count > 0 && (anyCheckedTypes || cache is not null)
            ? LogicHasher.CreateBaselineHashState(baseline.Modules)
            : null;
        var hostCode = scopes.Values.DistinctBy(scope => scope.Key)
            .ToDictionary(scope => scope.Key, scope => ExternImplSources(scope).Count > 0, StringComparer.Ordinal);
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

        void RunPrepareItem(int index, bool reportProgress)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var started = _timestamp();
            var (moduleIndex, variant) = ordered[index];
            var scope = scopes[moduleIndex];
            var fscope = forwardScopes[moduleIndex];
            var gate = scopePriority[moduleIndex].HasRoundingCheck != 0 ? roundingZ3Gate : null;
            prepared[index] = Prepare(
                baseline, scope, fscope, scopeContextsByKey[fscope.Key], baselineHashState, options, oracle, references, variantConfig, moduleIndex, variant,
                cancellationToken, gate);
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

        Task? directCacheFlushTask = null;
        Task? cacheFlushTask = null;
        Task? hostExecTask = null;
        var directCacheWrites = cache is not null ? new ConcurrentBag<(string Key, byte[] Bytes)>() : null;
        var pendingCacheWrites = cache is not null ? new ConcurrentBag<(string Key, byte[] Bytes)>() : null;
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
            for (var i = 0; i < prepared.Length; i++)
            {
                if (deferredSet.Contains(i)) continue;
                if (prepared[i] is MutationVariantResult done) results[i] = done;
                else pending.Add(i);
            }

            var fragments = new ExecutionStage.RunFragment?[ordered.Count];
            var keys = new string?[ordered.Count];
            var toRunFlags = new bool[pending.Count];
            progress?.PhaseStarted(MutationPhase.Lookup, pending.Count, cached: 0);
            var hasCacheablePending = cache is not null
                && pending.Any(i => !hostCode[((Pending)prepared[i]).Scope.Key]);
            if (hasCacheablePending && baselineHashState is null)
                baselineHashState = LogicHasher.CreateBaselineHashState(baseline.Modules);
            Parallel.For(0, pending.Count, parallelOptions, pIndex =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var started = _timestamp();
                var i = pending[pIndex];
                var p = (Pending)prepared[i];
                keys[i] = cache is null || hostCode[p.Scope.Key] || baselineHashState is null
                    ? null
                    : cache.Key(baselineHashState, p.ModuleIndex, p.Variant.Module, p.Variant.TargetFqn, p.Selected, p.PreResolutions, p.RewrittenFunction, p.RewrittenAnalysis);
                if (keys[i] is { } key && cache!.TryGet(key, p.Selected) is { } stored) fragments[i] = stored;
                else toRunFlags[pIndex] = true;
                spent[i] += _timestamp() - started;
                progress?.Advanced(MutationPhase.Lookup);
            });
            var toRun = new List<int>(pending.Count);
            for (var pIndex = 0; pIndex < pending.Count; pIndex++)
                if (toRunFlags[pIndex]) toRun.Add(pending[pIndex]);
            cancellationToken.ThrowIfCancellationRequested();

            // One batch per scope. Batch ids are the slot index plus one: 0 selects the baseline.
            var compiledModules = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
            var executedRows = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
            var remainingToRun = toRun;
            var directExecutedCount = 0;
            ConjectureSampler.DirectVerifySession? directSession = null;
            if (_stage is ExecutionStageAdapter && toRun.Count > 0)
            {
                directSession = new ConjectureSampler.DirectVerifySession(baseline.Modules);
                var directHandled = new bool[toRun.Count];
                Parallel.For(0, toRun.Count, parallelOptions, idx =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var i = toRun[idx];
                    var p = (Pending)prepared[i];
                    if (hostCode[p.Scope.Key]) return;
                    var started = _timestamp();
                    if (directSession.TryRunVariant(p.Variant, p.VariantAnalyses, p.Selected, cancellationToken) is not { } fragment)
                        return;
                    directHandled[idx] = true;
                    fragments[i] = fragment;
                    foreach (var m in p.Scope.RunNames)
                        compiledModules.TryAdd(m, 0);
                    foreach (var r in fragment.Results)
                        executedRows.TryAdd($"{r.TargetFunction}::{r.EntryName}", 0);
                    if (keys[i] is { } key && directCacheWrites is not null)
                    {
                        if (MutationOutcomeCache.SerializeForPut(p.Selected, fragment) is { } bytes)
                            directCacheWrites.Add((key, bytes));
                    }
                    spent[i] += _timestamp() - started;
                });
                var nextToRun = new List<int>(toRun.Count);
                for (var idx = 0; idx < toRun.Count; idx++)
                {
                    if (directHandled[idx]) directExecutedCount++;
                    else nextToRun.Add(toRun[idx]);
                }
                remainingToRun = nextToRun;
            }

            // Flush direct-verified cache entries in parallel while Compile and Execute run.
            if (directCacheWrites is { IsEmpty: false })
            {
                var toWrite = directCacheWrites.ToArray();
                var flushParallelism = Math.Min(8, Math.Max(1, maxWorkers));
                directCacheFlushTask = Task.Run(() =>
                {
                    Parallel.For(0, toWrite.Length, new ParallelOptions { MaxDegreeOfParallelism = flushParallelism }, idx =>
                    {
                        cache!.WriteBytes(toWrite[idx].Key, toWrite[idx].Bytes);
                    });
                }, CancellationToken.None);
            }

            var knownModuleNames = baseline.Modules.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
            var hostRemaining = new List<int>();
            var pureRemaining = remainingToRun;
            if (_stage is ExecutionStageAdapter && remainingToRun.Count > 0)
            {
                var pureList = new List<int>(remainingToRun.Count);
                foreach (var i in remainingToRun)
                {
                    var p = (Pending)prepared[i];
                    if (hostCode[p.Scope.Key]) hostRemaining.Add(i);
                    else pureList.Add(i);
                }
                pureRemaining = pureList;
            }

            // Run host-bound scopes on one merged isolated spliced batch (fresh ALC per variant) in parallel with pure compile.
            if (_stage is ExecutionStageAdapter && hostRemaining.Count > 0)
            {
                var bgParallelOptions = new ParallelOptions
                {
                    MaxDegreeOfParallelism = Math.Max(1, Math.Min(4, maxWorkers)),
                    CancellationToken = cancellationToken,
                };
                hostExecTask = Task.Run(() => RunHostVariants(
                    baseline, options, variantConfig, references, bgParallelOptions,
                    knownModuleNames, hostRemaining, prepared, fragments, spent,
                    compiledModules, executedRows, cancellationToken), cancellationToken);
            }

            using var batches = new ScopeBatches();
            if (_stage is IVariantBatchStage batchStage)
            {
                var groups = pureRemaining.GroupBy(i => ((Pending)prepared[i]).Scope.Key, StringComparer.Ordinal)
                    .OrderByDescending(g => g.Count())
                    .ToList();
                var loaded = new IVariantBatch[groups.Count];
                progress?.PhaseStarted(MutationPhase.Compile, groups.Count, cached: 0);
                try
                {
                    if (_stage is ExecutionStageAdapter)
                    {
                        if (groups.Count > 0)
                        {
                            var batchGroups = new List<MutationSchemaStage.ScopeBatchGroup>(groups.Count);
                            for (var g = 0; g < groups.Count; g++)
                            {
                                var scope = ((Pending)prepared[groups[g].First()]).Scope;
                                foreach (var m in scope.RunNames)
                                    compiledModules.TryAdd(m, 0);
                                batchGroups.Add(new MutationSchemaStage.ScopeBatchGroup(
                                    scope,
                                    groups[g].Select(i =>
                                    {
                                        var p = (Pending)prepared[i];
                                        return new VariantBatchRequest(i + 1, p.RunModules, p.Selected, p.Variant.Module.Name);
                                    }).ToList()));
                            }
                            loaded = MutationSchemaStage.PrepareAll(
                                batchGroups, variantConfig, references, parallelOptions, cancellationToken,
                                onGroupCompleted: () => progress?.Advanced(MutationPhase.Compile),
                                baselineAnalyzed: true);
                        }
                    }
                    else
                    {
                        var innerParallel = groups.Count >= parallelOptions.MaxDegreeOfParallelism
                            ? new ParallelOptions { MaxDegreeOfParallelism = 1, CancellationToken = cancellationToken }
                            : parallelOptions;
                        Parallel.For(0, groups.Count, parallelOptions, g =>
                        {
                            var scope = ((Pending)prepared[groups[g].First()]).Scope;
                            foreach (var m in scope.RunNames)
                                compiledModules.TryAdd(m, 0);
                            loaded[g] = batchStage.Prepare(
                                scope, variantConfig, references,
                                groups[g].Select(i =>
                                {
                                    var p = (Pending)prepared[i];
                                    return new VariantBatchRequest(i + 1, p.RunModules, p.Selected, p.Variant.Module.Name);
                                }).ToList(),
                                innerParallel, cancellationToken);
                            progress?.Advanced(MutationPhase.Compile);
                        });
                    }
                }
                finally
                {
                    for (var g = 0; g < groups.Count; g++)
                        if (loaded[g] is { } batch)
                            batches.Add(batch, groups[g].Select(i => i + 1));
                }
            }

            ConcurrentDictionary<string, ExecutionStage.IncrementalVariantRunner>? scopedIncrementalRunners = null;
            if (_stage is ExecutionStageAdapter)
            {
                var unbatchedPure = pureRemaining
                    .Where(i => batches.For(i + 1) is null)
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
                            runBaseModules, runBasePaths, variantConfig, references, cancellationToken,
                            mutableModules, manifestModules);
                    });
                }
            }

            progress?.PhaseStarted(MutationPhase.Execute, toRun.Count, cached: pending.Count - toRun.Count);
            for (var d = 0; d < directExecutedCount; d++)
                progress?.Advanced(MutationPhase.Execute);
            ForEachVariant(pureRemaining, parallelOptions, _variantScheduler, async i =>
            {
                var started = _timestamp();
                var p = (Pending)prepared[i];
                var batch = batches.For(i + 1);
                ExecutionStage.IncrementalVariantRunner? scopedRunner = null;
                if (batch is null && scopedIncrementalRunners is not null)
                    scopedIncrementalRunners.TryGetValue(p.Scope.Key, out scopedRunner);
                if (batch is null)
                {
                    foreach (var m in p.RunModules)
                        compiledModules.TryAdd(m.Name, 0);
                }
                fragments[i] = await Bounded(
                    batch is not null
                        ? BatchCall(batch, i + 1, cancellationToken)
                        : scopedRunner is not null
                            ? IncrementalVariantCall(scopedRunner, p, cancellationToken)
                            : VariantCall(p, variantConfig, references, cancellationToken),
                    options, cancellationToken).ConfigureAwait(false);
                if (fragments[i] is { } fragment)
                {
                    foreach (var r in fragment.Results)
                        executedRows.TryAdd($"{r.TargetFunction}::{r.EntryName}", 0);
                    if (keys[i] is { } key && pendingCacheWrites is not null)
                    {
                        if (MutationOutcomeCache.SerializeForPut(p.Selected, fragment) is { } bytes)
                            pendingCacheWrites.Add((key, bytes));
                    }
                }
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
                var toWrite = pendingCacheWrites.ToArray();
                cacheFlushTask = Task.Run(() =>
                {
                    Parallel.For(0, toWrite.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, Math.Max(1, parallelOptions.MaxDegreeOfParallelism)) }, idx =>
                    {
                        cache!.WriteBytes(toWrite[idx].Key, toWrite[idx].Bytes);
                    });
                }, CancellationToken.None);
            }

            progress?.PhaseStarted(MutationPhase.Assess, pending.Count, cached: 0);
            Parallel.ForEach(pending, parallelOptions, i =>
            {
                var started = _timestamp();
                results[i] = Complete(baseline, options, (Pending)prepared[i], fragments[i], cancellationToken);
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
                        : cache.Key(baselineHashState, p.ModuleIndex, p.Variant.Module, p.Variant.TargetFqn, p.Selected, p.PreResolutions, p.RewrittenFunction, p.RewrittenAnalysis);
                    var fragment = key is not null ? cache!.TryGet(key, p.Selected) : null;
                    if (fragment is null)
                    {
                        fragment = directSession?.TryRunVariant(p.Variant, p.VariantAnalyses, p.Selected, cancellationToken);
                        if (fragment is not null)
                        {
                            foreach (var m in p.Scope.RunNames)
                                compiledModules.TryAdd(m, 0);
                        }
                        else
                        {
                            foreach (var m in p.RunModules)
                                compiledModules.TryAdd(m.Name, 0);
                            fragment = Bounded(
                                VariantCall(p, variantConfig, references, cancellationToken),
                                options, cancellationToken).GetAwaiter().GetResult();
                        }
                        if (fragment is not null)
                        {
                            foreach (var r in fragment.Results)
                                executedRows.TryAdd($"{r.TargetFunction}::{r.EntryName}", 0);
                            if (key is not null)
                                cache!.Put(key, p.Selected, fragment);
                        }
                    }
                    results[idx] = Complete(baseline, options, p, fragment, cancellationToken);
                    spent[idx] += _timestamp() - started;
                    progress?.Assessed(results[idx], Stopwatch.GetElapsedTime(0, spent[idx]));
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            return new MutationRunReport(results, baseline.EffectiveOracleSize, baseline.RefusedVerifyRowCount)
            {
                CompiledModules = compiledModules.Keys.OrderBy(n => n, StringComparer.Ordinal).ToList(),
                ExecutedRows = executedRows.Keys.OrderBy(n => n, StringComparer.Ordinal).ToList(),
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
            if (directCacheFlushTask is not null)
            {
                directCacheFlushTask.GetAwaiter().GetResult();
            }
            else if (directCacheWrites is { IsEmpty: false })
            {
                foreach (var (key, bytes) in directCacheWrites)
                    cache!.WriteBytes(key, bytes);
            }
            if (cacheFlushTask is not null)
            {
                cacheFlushTask.GetAwaiter().GetResult();
            }
            else if (pendingCacheWrites is { IsEmpty: false })
            {
                foreach (var (key, bytes) in pendingCacheWrites)
                    cache!.WriteBytes(key, bytes);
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

        var mutableModules = new HashSet<string>(StringComparer.Ordinal);
        var manifestModules = new HashSet<string>(StringComparer.Ordinal);
        var requests = new List<VariantBatchRequest>(hostIndices.Count);
        foreach (var i in hostIndices)
        {
            var p = (Pending)prepared[i];
            mutableModules.Add(p.Variant.Module.Name);
            requests.Add(new VariantBatchRequest(i + 1, p.RunModules, p.Selected, p.Variant.Module.Name));
            foreach (var (targetFn, _) in p.Selected)
            {
                if (MutationScope.ResolveModuleName(targetFn, knownModuleNames.Contains) is { } modName)
                {
                    mutableModules.Add(modName);
                    manifestModules.Add(modName);
                }
            }
        }

        var batch = MutationSchemaStage.TryPrepareIsolatedHostBatch(
            baseline.Modules, baseline.ModulePaths, mutableModules, manifestModules, requests,
            variantConfig, references, parallelOptions, cancellationToken);

        ConcurrentDictionary<string, ExecutionStage.IncrementalVariantRunner>? fallbackRunners = null;
        var unsplicedGroups = hostIndices
            .Where(i => batch is null || !batch.Contains(i + 1))
            .GroupBy(i => ((Pending)prepared[i]).Scope.Key, StringComparer.Ordinal)
            .ToList();
        if (unsplicedGroups.Count > 0)
        {
            fallbackRunners = new ConcurrentDictionary<string, ExecutionStage.IncrementalVariantRunner>(StringComparer.Ordinal);
            Parallel.ForEach(unsplicedGroups, parallelOptions, grp =>
            {
                var grpMutable = new HashSet<string>(StringComparer.Ordinal);
                var grpManifest = new HashSet<string>(StringComparer.Ordinal);
                foreach (var i in grp)
                {
                    var p = (Pending)prepared[i];
                    grpMutable.Add(p.Variant.Module.Name);
                    foreach (var (targetFn, _) in p.Selected)
                    {
                        if (MutationScope.ResolveModuleName(targetFn, knownModuleNames.Contains) is { } modName)
                        {
                            grpMutable.Add(modName);
                            grpManifest.Add(modName);
                        }
                    }
                }
                fallbackRunners[grp.Key] = new ExecutionStage.IncrementalVariantRunner(
                    baseline.Modules, baseline.ModulePaths, variantConfig, references, cancellationToken,
                    grpMutable, grpManifest);
            });
        }

        try
        {
            ForEachVariant(hostIndices, parallelOptions, _variantScheduler, async i =>
            {
                var started = _timestamp();
                var p = (Pending)prepared[i];
                var hasBatch = batch is not null && batch.Contains(i + 1);
                fragments[i] = await Bounded(
                    hasBatch
                        ? BatchCall(batch!, i + 1, cancellationToken)
                        : IncrementalVariantCall(fallbackRunners![p.Scope.Key], p, cancellationToken),
                    options, cancellationToken).ConfigureAwait(false);
                if (fragments[i] is { } fragment)
                {
                    foreach (var r in fragment.Results)
                        executedRows.TryAdd($"{r.TargetFunction}::{r.EntryName}", 0);
                }
                spent[i] += _timestamp() - started;
            });
        }
        finally
        {
            batch?.Dispose();
        }
    }

    internal List<(int ModuleIndex, MutationVariant Variant)> OrderedVariants(
        MutationBaseline baseline, MutationRunOptions options, MutationOracleIndex oracle)
    {
        var all = new List<(int ModuleIndex, MutationVariant Variant)>();
        for (var m = 0; m < baseline.Modules.Count; m++)
        {
            var variants = MutationRatchet.InRunOrder(_variantSource.VariantsOf(baseline.Modules[m], baseline.Modules));
            for (var i = 0; i < variants.Count; i++)
            {
                if (options.TargetFqn is not null
                    && !string.Equals(variants[i].TargetFqn, options.TargetFqn, StringComparison.Ordinal))
                {
                    continue;
                }
                var outcomeTarget = MutationOracleIndex.OutcomeTarget(variants[i]);
                if (options.TargetFilter?.Invoke(variants[i].TargetFqn) == false
                    || oracle.RowsFailed(variants[i]))
                {
                    continue;
                }
                if (baseline.UntakenOutcomes.TryGetValue(outcomeTarget, out var untaken)
                    && oracle.RequiredOutcomes(variants[i]).Any(untaken.Contains))
                {
                    continue;
                }
                all.Add((m, variants[i]));
            }
        }
        return all;
    }

    private sealed record ForwardScope(
        string Key,
        int[] Indices,
        int TargetLocalIndex,
        List<ModuleDecl> Modules,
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
            foreach (var imp in baseline.Modules[cur].Imports)
            {
                if (byName.TryGetValue(imp.ModulePath, out var dep) && reached.Add(dep))
                    queue.Enqueue(dep);
            }
        }

        var indices = reached.OrderBy(i => i).ToArray();
        var mods = new List<ModuleDecl>(indices.Length);
        var paths = new List<string>(indices.Length);
        var abs = new List<string>(indices.Length);
        var targetLocal = -1;
        for (var k = 0; k < indices.Length; k++)
        {
            var idx = indices[k];
            if (idx == moduleIndex) targetLocal = k;
            mods.Add(baseline.Modules[idx]);
            paths.Add(baseline.ModulePaths[idx]);
            abs.Add(baseline.AbsolutePaths[idx]);
        }
        var key = string.Join("\0", mods.Select(m => m.Name));
        return new ForwardScope(key, indices, targetLocal, mods, paths, abs, baseline.ConfigDirectory);
    }

    private static bool HasUnchangedPublicInterface(ModuleDecl baseMod, ModuleDecl varMod)
    {
        if (baseMod.IsExtern || varMod.IsExtern
            || !string.Equals(baseMod.Name, varMod.Name, StringComparison.Ordinal)
            || baseMod.Imports.Count != varMod.Imports.Count
            || baseMod.ImplPaths.Count != varMod.ImplPaths.Count
            || baseMod.Declarations.Count != varMod.Declarations.Count)
            return false;
        for (var i = 0; i < baseMod.Imports.Count; i++)
            if (!Equals(baseMod.Imports[i], varMod.Imports[i])) return false;
        for (var i = 0; i < baseMod.ImplPaths.Count; i++)
            if (!string.Equals(baseMod.ImplPaths[i], varMod.ImplPaths[i], StringComparison.Ordinal)) return false;

        var changed = -1;
        for (var d = 0; d < baseMod.Declarations.Count; d++)
        {
            if (ReferenceEquals(baseMod.Declarations[d], varMod.Declarations[d])) continue;
            if (changed >= 0) return false;
            changed = d;
        }
        if (changed < 0) return true;

        return (baseMod.Declarations[changed], varMod.Declarations[changed]) switch
        {
            (FunctionDecl a, FunctionDecl b) =>
                string.Equals(a.Name, b.Name, StringComparison.Ordinal)
                && a.Kind == b.Kind
                && a.Visibility == b.Visibility
                && a.IsCheckOwnerProjection == b.IsCheckOwnerProjection
                && Equals(a.ReturnType, b.ReturnType)
                && Equals(a.Rejects, b.Rejects)
                && a.MoreRejects.SequenceEqual(b.MoreRejects)
                && a.Params.SequenceEqual(b.Params)
                && a.Capabilities.SequenceEqual(b.Capabilities, StringComparer.Ordinal)
                && a.ReturnTags.SequenceEqual(b.ReturnTags)
                && a.Fulfills.SequenceEqual(b.Fulfills, StringComparer.Ordinal)
                && string.Equals(a.Because, b.Because, StringComparison.Ordinal)
                && ContainsEmitNode(a) == ContainsEmitNode(b),
            (TypeAliasDecl a, TypeAliasDecl b) =>
                string.Equals(a.Name, b.Name, StringComparison.Ordinal)
                && a.Visibility == b.Visibility
                && Equals(a.BaseType, b.BaseType)
                && SameCheckRejections(a.Checks, b.Checks),
            (ShapeDecl a, ShapeDecl b) =>
                string.Equals(a.Name, b.Name, StringComparison.Ordinal)
                && a.Visibility == b.Visibility
                && a.Fields.SequenceEqual(b.Fields)
                && a.TypeParams.SequenceEqual(b.TypeParams, StringComparer.Ordinal)
                && a.TraitImpls.SequenceEqual(b.TraitImpls)
                && a.Tags.SequenceEqual(b.Tags)
                && SameCheckRejections(a.Checks, b.Checks)
                && SameTransitionInterface(a.Transitions, b.Transitions),
            (EntityDecl a, EntityDecl b) =>
                string.Equals(a.Name, b.Name, StringComparison.Ordinal)
                && a.Visibility == b.Visibility
                && a.Fields.SequenceEqual(b.Fields)
                && a.TypeParams.SequenceEqual(b.TypeParams, StringComparer.Ordinal)
                && a.TraitImpls.SequenceEqual(b.TraitImpls)
                && a.Tags.SequenceEqual(b.Tags)
                && SameCheckRejections(a.Checks, b.Checks)
                && SameTransitionInterface(a.Transitions, b.Transitions),
            (UnionDecl a, UnionDecl b) =>
                string.Equals(a.Name, b.Name, StringComparison.Ordinal)
                && a.Visibility == b.Visibility
                && a.Variants.SequenceEqual(b.Variants)
                && a.TypeParams.SequenceEqual(b.TypeParams, StringComparer.Ordinal)
                && a.TypeCases.SequenceEqual(b.TypeCases)
                && SameTransitionInterface(a.Transitions, b.Transitions),
            _ => false,
        };
    }

    private static bool ContainsEmitNode(AstNode node)
    {
        if (node is EmitStatement) return true;
        foreach (var child in AstWalk.Children(node))
            if (ContainsEmitNode(child)) return true;
        return false;
    }

    private static bool SameCheckRejections(IReadOnlyList<CheckClause> a, IReadOnlyList<CheckClause> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
            if (!Equals(a[i].RejectsExpr, b[i].RejectsExpr)) return false;
        return true;
    }

    private static bool SameTransitionInterface(TransitionsBlock? a, TransitionsBlock? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null) return false;
        if (!string.Equals(a.TargetField, b.TargetField, StringComparison.Ordinal)
            || !a.Capabilities.SequenceEqual(b.Capabilities, StringComparer.Ordinal)
            || !string.Equals(a.InitState, b.InitState, StringComparison.Ordinal)
            || a.WholeRecord != b.WholeRecord
            || !string.Equals(a.LentErrorUnion, b.LentErrorUnion, StringComparison.Ordinal)
            || !string.Equals(a.LentErrorModule, b.LentErrorModule, StringComparison.Ordinal)
            || a.Handles.Count != b.Handles.Count
            || !SameTransitionEntries(a.Entries, b.Entries))
            return false;
        for (var i = 0; i < a.Handles.Count; i++)
        {
            if (!Equals(a.Handles[i].Union, b.Handles[i].Union)
                || !SameTransitionEntries(a.Handles[i].Facts, b.Handles[i].Facts))
                return false;
        }
        return true;
    }

    private static bool SameTransitionEntries(IReadOnlyList<TransitionEntry> a, IReadOnlyList<TransitionEntry> b)
    {
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
        {
            var ea = a[i];
            var eb = b[i];
            if (!string.Equals(ea.Name, eb.Name, StringComparison.Ordinal)
                || !ea.Params.SequenceEqual(eb.Params)
                || ea.EmptyParens != eb.EmptyParens
                || ea.IsCreation != eb.IsCreation
                || !Equals(ea.OtherwiseRejects, eb.OtherwiseRejects)
                || ea.Arrows.Count != eb.Arrows.Count)
                return false;
            if ((ea.Clauses is null) != (eb.Clauses is null)) return false;
            if (ea.Clauses is not null && !SameCheckRejections(ea.Clauses.Checks, eb.Clauses!.Checks))
                return false;
            for (var j = 0; j < ea.Arrows.Count; j++)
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
        SemanticAnalyzer.ScopeMutationContext scopeContext,
        LogicHasher.BaselineHashState? baselineHashState,
        MutationRunOptions options,
        MutationOracleIndex oracle,
        MetadataReference[] references,
        Trulic.Compiler.Config.TrulicProjectConfig? variantConfig,
        int moduleIndex,
        MutationVariant variant,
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

        var substituted = Substitute(baseline.Modules, moduleIndex, variant.Module);
        var scoped = scope.Substitute(moduleIndex, variant.Module);

        bool analysisRejected;
        IReadOnlyList<ModuleDecl> analyzedModules;
        ModuleAnalysisSet? landingAnalyses;
        ModuleAnalysisSet? directAnalyses;
        PreRewriteResolutions? preResolutions = null;
        FunctionDecl? rewrittenFn = null;
        ModuleAnalysis? rewrittenAnalysis = null;
        if (forwardScope.TargetLocalIndex >= 0
            && SemanticAnalyzer.TryAnalyzeSingleFunctionMutation(
                scopeContext, forwardScope.TargetLocalIndex, variant.Module,
                out var fastDiagnostics, out var fastAnalyses, out var fastPre, out var fastRewrittenFn, out var fastRewrittenAnalysis))
        {
            analysisRejected = Internal.VerificationPipeline.TheBuildRejects(fastDiagnostics, variantConfig);
            analyzedModules = scoped;
            landingAnalyses = null;
            directAnalyses = fastAnalyses;
            preResolutions = fastPre;
            rewrittenFn = fastRewrittenFn;
            rewrittenAnalysis = fastRewrittenAnalysis;
        }
        else if (forwardScope.Indices.Length < scope.Indices.Count
            && HasUnchangedPublicInterface(baseline.Modules[moduleIndex], variant.Module))
        {
            // Type-check mutations can reject constant arguments in importing modules via LandingConstantJudge,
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
                foreach (var imp in scoped[cur].Imports)
                {
                    if (scopeIdxByName.TryGetValue(imp.ModulePath, out var dep) && subsetIndices.Add(dep))
                        queue.Enqueue(dep);
                }
            }

            if (subsetIndices.Count < scoped.Count)
            {
                var orderedSubset = subsetIndices.OrderBy(k => k).ToArray();
                var subMods = new List<ModuleDecl>(orderedSubset.Length);
                var subAbs = new List<string>(orderedSubset.Length);
                for (var s = 0; s < orderedSubset.Length; s++)
                {
                    var k = orderedSubset[s];
                    subMods.Add(scoped[k]);
                    subAbs.Add(scope.AbsolutePaths[k]);
                }
                var analysis = SemanticAnalyzer.AnalyzeForMutation(
                    subMods, variantConfig, subAbs, scope.ConfigDirectory);
                analysisRejected = Internal.VerificationPipeline.TheBuildRejects(analysis.Diagnostics, variantConfig);
                var analyzedByName = new Dictionary<string, ModuleDecl>(analysis.Modules.Count, StringComparer.Ordinal);
                foreach (var m in analysis.Modules)
                    analyzedByName[m.Name] = m;
                var merged = new List<ModuleDecl>(scoped.Count);
                foreach (var m in scoped)
                    merged.Add(analyzedByName.TryGetValue(m.Name, out var am) ? am : m);
                analyzedModules = merged;
                landingAnalyses = analysis.Analyses;
                directAnalyses = analysis.Analyses;
            }
            else
            {
                var analysis = SemanticAnalyzer.AnalyzeForMutation(
                    scoped, variantConfig, scope.AbsolutePaths, scope.ConfigDirectory);
                analysisRejected = Internal.VerificationPipeline.TheBuildRejects(analysis.Diagnostics, variantConfig);
                analyzedModules = analysis.Modules;
                landingAnalyses = analysis.Analyses;
                directAnalyses = analysis.Analyses;
            }
        }
        else
        {
            var analysis = SemanticAnalyzer.AnalyzeForMutation(
                scoped, variantConfig, scope.AbsolutePaths, scope.ConfigDirectory);
            analysisRejected = Internal.VerificationPipeline.TheBuildRejects(analysis.Diagnostics, variantConfig);
            analyzedModules = analysis.Modules;
            landingAnalyses = analysis.Analyses;
            directAnalyses = analysis.Analyses;
        }

        var landingFailed = false;
        if (!analysisRejected && HasAnyCheckedType(scoped))
        {
            if (landingZ3Gate is not null)
            {
                landingZ3Gate.Wait(cancellationToken);
                try
                {
                    landingFailed = !TargetLandingsProve(scoped, scope.ModulePaths, variant, baselineHashState, landingAnalyses, cancellationToken);
                }
                finally
                {
                    landingZ3Gate.Release();
                }
            }
            else
            {
                landingFailed = !TargetLandingsProve(scoped, scope.ModulePaths, variant, baselineHashState, landingAnalyses, cancellationToken);
            }
        }

        if (analysisRejected || landingFailed)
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
                baseline, substituted, moduleIndex, variant, options, ref uncoveredOutcome, cancellationToken);
            return Finish(
                variant, uncoveredOutcome,
                qualified.Count, disqualifiedCount, executedRowCount: 0, siteReached: false,
                uncoveredAssessment);
        }

        var selected = new HashSet<(string, string)>(
            covering.Select(r => (r.TargetFunction, r.EntryName)));
        return new Pending(moduleIndex, variant, scope, substituted, scope.ForRun(analyzedModules, baseline.Modules), selected,
            qualified.Count, disqualifiedCount, directAnalyses, preResolutions, rewrittenFn, rewrittenAnalysis);
    }

    private static List<(string HintName, string SourceText)> ExternImplSources(MutationScope scope) =>
        VerificationPipeline.CollectExternImplSources(scope.Modules, scope.ModulePaths, out _, out _);

    private sealed class ScopeBatches : IDisposable
    {
        private readonly List<IVariantBatch> _batches = [];
        private readonly Dictionary<int, IVariantBatch> _byId = [];

        public void Add(IVariantBatch batch, IEnumerable<int> ids)
        {
            _batches.Add(batch);
            foreach (var id in ids)
                if (batch.Contains(id))
                    _byId[id] = batch;
        }

        public IVariantBatch? For(int id) => _byId.GetValueOrDefault(id);

        public void Dispose()
        {
            foreach (var batch in _batches)
                batch.Dispose();
        }
    }

    private sealed record Pending(
        int ModuleIndex,
        MutationVariant Variant,
        MutationScope Scope,
        List<ModuleDecl> Substituted,
        List<ModuleDecl> RunModules,
        HashSet<(string, string)> Selected,
        int QualifiedCount,
        int DisqualifiedCount,
        ModuleAnalysisSet? VariantAnalyses = null,
        PreRewriteResolutions? PreResolutions = null,
        FunctionDecl? RewrittenFunction = null,
        ModuleAnalysis? RewrittenAnalysis = null);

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

    private static Func<ExecutionStage.RunFragment> BatchCall(
        IVariantBatch batch, int id, CancellationToken cancellationToken) =>
        () => batch.Run(id, cancellationToken);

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
        Func<ExecutionStage.RunFragment> execute,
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
            baseline, substituted, moduleIndex, variant, options, ref outcome, cancellationToken);

        return Finish(
            variant, outcome, qualifiedCount, disqualifiedCount,
            executedRowCount: infrastructureLoss ? 0 : fragment.Results.Count,
            siteReached: true, equivalenceAssessment);
    }

    private EquivalenceAssessment? ApplyProofAndEquivalence(
        MutationBaseline baseline,
        List<ModuleDecl> substituted,
        int moduleIndex,
        MutationVariant variant,
        MutationRunOptions options,
        ref Policy.MutationOutcome outcome,
        CancellationToken cancellationToken)
    {
        if (options.IncludeProofTier && outcome is Policy.MutationOutcome.Variants.Indistinguishable)
        {
            outcome = MutationOutcomePolicy.ApplyProofTier(
                outcome, ProofTierDistinguishes(baseline, substituted, moduleIndex, variant, cancellationToken));
        }

        if (!options.CheckEquivalence
            || outcome is not Policy.MutationOutcome.Variants.Indistinguishable)
        {
            return null;
        }

        var eqScope = EquivalenceChecker.ImportClosureOf(baseline.Modules[moduleIndex], baseline.Modules);
        var assessment = _equivalenceProver.Check(
            baseline.Modules[moduleIndex], eqScope, variant, cancellationToken);
        outcome = MutationOutcomePolicy.ApplyEquivalence(outcome, assessment.Verdict);
        return assessment;
    }

    private static bool ProofTierDistinguishes(
        MutationBaseline baseline,
        List<ModuleDecl> substituted,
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

        var output = RerunForallClaims(baseline, substituted, moduleIndex, targetName, cancellationToken);

        var byEntry = output.Results.ToDictionary(r => r.EntryName, r => r, StringComparer.Ordinal);
        foreach (var baselineProof in baselineProofs)
        {
            if (byEntry.TryGetValue(baselineProof.EntryName, out var rerun)
                && MutationOutcomePolicy.ProofFlipDistinguishes(RerunVerdict(baselineProof, rerun)))
            {
                return true;
            }
        }
        return false;
    }

    internal static ProofConjectureDispatcher.Output RerunForallClaims(
        MutationBaseline baseline,
        IReadOnlyList<ModuleDecl> substituted,
        int moduleIndex,
        string targetName,
        CancellationToken cancellationToken)
    {
        var scoped = new List<ModuleDecl>(substituted.Count);
        for (var i = 0; i < substituted.Count; i++)
        {
            scoped.Add(i == moduleIndex
                ? ScopeForallClaimsToTarget(substituted[i], targetName)
                : substituted[i]);
        }

        return ProofConjectureDispatcher.Run(
            scoped, baseline.ModulePaths, cache: null, targetHashes: baseline.TargetHashes,
            limitToModules: new HashSet<string>(StringComparer.Ordinal)
            {
                substituted[moduleIndex].Name,
            },
            cancellationToken: cancellationToken);
    }

    private static VerificationState RerunVerdict(VerificationResult baseline, VerificationResult rerun) =>
        VerificationStatePolicy.IsProven(baseline) && rerun.SampledCases is not null
            ? VerificationState.Refused
            : rerun.State;

    private static ModuleDecl ScopeForallClaimsToTarget(ModuleDecl module, string targetName)
    {
        var declarations = new List<AstNode>(module.Declarations.Count);
        foreach (var decl in module.Declarations)
        {
            declarations.Add(decl switch
            {
                FunctionDecl fn => fn with { ForallBlocks = Keep(fn.Name, fn.ForallBlocks) },
                UnionDecl { Transitions: { } block } union => union with { Transitions = Scope(union.Name, block) },
                ShapeDecl { Transitions: { } block } shape => shape with { Transitions = Scope(shape.Name, block) },
                EntityDecl { Transitions: { } block } entity => entity with { Transitions = Scope(entity.Name, block) },
                _ => decl,
            });
        }
        return module with { Declarations = declarations };

        IReadOnlyList<ForallBlock> Keep(string name, IReadOnlyList<ForallBlock> blocks) =>
            string.Equals(name, targetName, StringComparison.Ordinal) ? blocks : Array.Empty<ForallBlock>();

        TransitionsBlock Scope(string host, TransitionsBlock block) =>
            block.ForallBlocks.Count == 0 || string.Equals(host, targetName, StringComparison.Ordinal)
                ? block
                : block with { ForallBlocks = Array.Empty<ForallBlock>() };
    }

    private static MutationVariantResult Finish(
        MutationVariant variant,
        Policy.MutationOutcome outcome,
        int oracleRowCount,
        int disqualifiedCount,
        int executedRowCount,
        bool siteReached,
        EquivalenceAssessment? equivalenceAssessment) =>
        new(variant,
            MutationOutcomePolicy.FromPolicy(outcome),
            oracleRowCount,
            disqualifiedCount,
            executedRowCount,
            siteReached,
            MutationOutcomePolicy.CountsInDenominator(outcome),
            equivalenceAssessment);

    private static Trulic.Compiler.Config.TrulicProjectConfig? VariantAnalysisConfig(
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

    private static bool HasAnyRoundingCheck(IReadOnlyList<ModuleDecl> modules)
    {
        for (var i = 0; i < modules.Count; i++)
        {
            var decls = modules[i].Declarations;
            for (var d = 0; d < decls.Count; d++)
            {
                var checks = decls[d] switch
                {
                    TypeAliasDecl a => a.Checks,
                    ShapeDecl s => s.Checks,
                    EntityDecl e => e.Checks,
                    _ => null,
                };
                if (checks is null) continue;
                for (var c = 0; c < checks.Count; c++)
                    if (ContainsRoundedNode(checks[c].Condition)) return true;
            }
        }
        return false;
    }

    private static bool ContainsRoundedNode(AstNode node)
    {
        if (node is RoundedExpr) return true;
        foreach (var child in AstWalk.Children(node))
            if (ContainsRoundedNode(child)) return true;
        return false;
    }

    private static bool HasAnyCheckedType(IReadOnlyList<ModuleDecl> modules)
    {
        for (var i = 0; i < modules.Count; i++)
        {
            var decls = modules[i].Declarations;
            for (var d = 0; d < decls.Count; d++)
            {
                switch (decls[d])
                {
                    case TypeAliasDecl { Checks.Count: > 0 }:
                    case ShapeDecl { Checks.Count: > 0 }:
                    case EntityDecl { Checks.Count: > 0 }:
                        return true;
                }
            }
        }
        return false;
    }

    private static bool TargetLandingsProve(
        List<ModuleDecl> modules, IReadOnlyList<string> modulePaths, MutationVariant variant,
        LogicHasher.BaselineHashState? baselineHashState,
        ModuleAnalysisSet? precomputedAnalyses,
        CancellationToken cancellationToken)
    {
        if (!HasAnyCheckedType(modules))
            return true;
        var target = variant.TargetFqn;
        bool Named(string name) => string.Equals($"{variant.Module.Name}.{name}", target, StringComparison.Ordinal);
        var typeTarget = variant.Module.Declarations.Any(declaration => declaration switch
        {
            TypeAliasDecl alias => Named(alias.Name),
            _ => AliasRejectionKinds.CheckedRecordOf(declaration) is { } record && Named(record.Name),
        });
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
        var subjects = ModuleVcGenerator.CollectSubjects(
                modules, modulePaths, judged,
                landingCache: null,
                claimFilter: typeTarget ? LandingAndInvariantClaims : LandingClaimsOnly,
                proveOnly: true,
                rootFilter: rootFilter,
                precomputedAnalyses: precomputedAnalyses,
                cancellationToken: cancellationToken)
            .Where(subject => subject.Claim == ModuleVcClaim.AliasLanding
                    && (typeTarget || string.Equals(subject.TargetFunction, target, StringComparison.Ordinal))
                || subject.Claim == ModuleVcClaim.InvariantPreservation
                    && subject.TargetFunction.StartsWith(target + ".", StringComparison.Ordinal))
            .OrderBy(subject => subject.TargetFunction.StartsWith(variant.Module.Name + ".", StringComparison.Ordinal) ? 0 : 1)
            .ToList();
        if (subjects.Count == 0)
            return true;
        for (var i = 0; i < subjects.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var output = ModuleVcGenerator.Discharge([subjects[i]], maxParallelSmt: 1, cancellationToken: cancellationToken);
            if (output.Results[0].State != VerificationState.Verified)
                return false;
        }
        return true;
    }

    private static void ImportersOf(List<ModuleDecl> modules, HashSet<string> names)
    {
        bool added;
        do
        {
            added = false;
            foreach (var module in modules)
                if (!names.Contains(module.Name)
                    && module.Imports.Any(import => names.Contains(import.ModulePath)))
                    added |= names.Add(module.Name);
        }
        while (added);
    }

    private static List<ModuleDecl> Substitute(
        IReadOnlyList<ModuleDecl> modules, int index, ModuleDecl replacement)
    {
        var list = new List<ModuleDecl>(modules.Count);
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
