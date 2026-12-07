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
        var prepared = new object[ordered.Count];
        var prepareOrder = new int[ordered.Count];
        for (var k = 0; k < ordered.Count; k++) prepareOrder[k] = k;
        if (parallelOptions.MaxDegreeOfParallelism > 1 && ordered.Count > 1)
        {
            var scopePriority = scopes.ToDictionary(
                kv => kv.Key,
                kv => (HasChecked: HasAnyCheckedType(kv.Value.Modules) ? 1 : 0, Count: kv.Value.Modules.Count));
            Array.Sort(prepareOrder, (a, b) =>
            {
                var pa = scopePriority[ordered[a].ModuleIndex];
                var pb = scopePriority[ordered[b].ModuleIndex];
                var cmp = pb.HasChecked.CompareTo(pa.HasChecked);
                if (cmp != 0) return cmp;
                cmp = pb.Count.CompareTo(pa.Count);
                return cmp != 0 ? cmp : a.CompareTo(b);
            });
        }
        Parallel.For(0, prepareOrder.Length, parallelOptions, k =>
        {
            var index = prepareOrder[k];
            var started = _timestamp();
            var (moduleIndex, variant) = ordered[index];
            prepared[index] = Prepare(
                baseline, scopes[moduleIndex], options, oracle, references, variantConfig, moduleIndex, variant,
                cancellationToken);
            spent[index] = _timestamp() - started;
            progress?.Advanced(MutationPhase.Prepare);
            if (prepared[index] is MutationVariantResult done)
                progress?.Assessed(done, Stopwatch.GetElapsedTime(0, spent[index]));
        });
        var pending = new List<int>();
        for (var i = 0; i < prepared.Length; i++)
        {
            if (prepared[i] is MutationVariantResult done) results[i] = done;
            else pending.Add(i);
        }

        var fragments = new ExecutionStage.RunFragment?[ordered.Count];
        var cache = options.CacheRoot is null ? null : MutationOutcomeCache.ForRoot(options.CacheRoot);
        var hostCode = scopes.Values.DistinctBy(scope => scope.Key)
            .ToDictionary(scope => scope.Key, scope => ExternImplSources(scope).Count > 0, StringComparer.Ordinal);
        var keys = new string?[ordered.Count];
        var toRunFlags = new bool[pending.Count];
        progress?.PhaseStarted(MutationPhase.Lookup, pending.Count, cached: 0);
        var hasCacheablePending = cache is not null
            && pending.Any(i => !hostCode[((Pending)prepared[i]).Scope.Key]);
        var baselineHashState = hasCacheablePending
            ? LogicHasher.CreateBaselineHashState(baseline.Modules)
            : null;
        Parallel.For(0, pending.Count, parallelOptions, pIndex =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var started = _timestamp();
            var i = pending[pIndex];
            var p = (Pending)prepared[i];
            keys[i] = hostCode[p.Scope.Key] || baselineHashState is null
                ? null
                : cache!.Key(baselineHashState, p.ModuleIndex, p.Variant.Module, p.Variant.TargetFqn, p.Selected);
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
        using var batches = new ScopeBatches();
        if (_stage is IVariantBatchStage batchStage)
        {
            var groups = toRun.GroupBy(i => ((Pending)prepared[i]).Scope.Key, StringComparer.Ordinal)
                .OrderByDescending(g => g.Count())
                .ToList();
            var loaded = new IVariantBatch[groups.Count];
            progress?.PhaseStarted(MutationPhase.Compile, groups.Count, cached: 0);
            try
            {
                if (_stage is ExecutionStageAdapter)
                {
                    var groupInputs = new (MutationScope Scope, IReadOnlyList<VariantBatchRequest> Requests)[groups.Count];
                    for (var g = 0; g < groups.Count; g++)
                    {
                        var scope = ((Pending)prepared[groups[g].First()]).Scope;
                        foreach (var m in scope.RunNames)
                            compiledModules.TryAdd(m, 0);
                        groupInputs[g] = (scope, groups[g].Select(i =>
                        {
                            var p = (Pending)prepared[i];
                            return new VariantBatchRequest(i + 1, p.RunModules, p.Selected, p.Variant.Module.Name);
                        }).ToList());
                    }
                    loaded = MutationSchemaStage.PrepareAll(
                        groupInputs, variantConfig, references, parallelOptions,
                        onGroupCompleted: () => progress?.Advanced(MutationPhase.Compile),
                        cancellationToken);
                }
                else
                {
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
                            parallelOptions, cancellationToken);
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
        ExecutionStage.IncrementalVariantRunner? incrementalRunner = null;
        if (_stage is ExecutionStageAdapter
            && toRun.Any(i => batches.For(i + 1) is null && ((Pending)prepared[i]).RunModules.Count == baseline.Modules.Count))
        {
            foreach (var m in baseline.Modules)
                compiledModules.TryAdd(m.Name, 0);
            incrementalRunner = new ExecutionStage.IncrementalVariantRunner(
                baseline.Modules, baseline.ModulePaths, variantConfig, references, cancellationToken);
        }
        progress?.PhaseStarted(MutationPhase.Execute, toRun.Count, cached: pending.Count - toRun.Count);
        ForEachVariant(toRun, parallelOptions, _variantScheduler, async i =>
        {
            var started = _timestamp();
            var p = (Pending)prepared[i];
            if (batches.For(i + 1) is null)
            {
                foreach (var m in p.RunModules)
                    compiledModules.TryAdd(m.Name, 0);
            }
            fragments[i] = await Bounded(
                batches.For(i + 1) is { } batch
                    ? BatchCall(batch, i + 1, cancellationToken)
                    : incrementalRunner is not null && p.RunModules.Count == baseline.Modules.Count
                        ? IncrementalVariantCall(incrementalRunner, p, cancellationToken)
                        : VariantCall(p, variantConfig, references, cancellationToken),
                options, cancellationToken).ConfigureAwait(false);
            if (fragments[i] is { } fragment)
            {
                foreach (var r in fragment.Results)
                    executedRows.TryAdd($"{r.TargetFunction}::{r.EntryName}", 0);
                if (keys[i] is { } key) cache!.Put(key, p.Selected, fragment);
            }
            spent[i] += _timestamp() - started;
            progress?.Advanced(MutationPhase.Execute);
        });

        progress?.PhaseStarted(MutationPhase.Assess, pending.Count, cached: 0);
        Parallel.ForEach(pending, parallelOptions, i =>
        {
            var started = _timestamp();
            results[i] = Complete(baseline, options, (Pending)prepared[i], fragments[i], cancellationToken);
            spent[i] += _timestamp() - started;
            progress?.Advanced(MutationPhase.Assess);
            progress?.Assessed(results[i], Stopwatch.GetElapsedTime(0, spent[i]));
        });

        cancellationToken.ThrowIfCancellationRequested();
        return new MutationRunReport(results, baseline.EffectiveOracleSize, baseline.RefusedVerifyRowCount)
        {
            CompiledModules = compiledModules.Keys.OrderBy(n => n, StringComparer.Ordinal).ToList(),
            ExecutedRows = executedRows.Keys.OrderBy(n => n, StringComparer.Ordinal).ToList(),
        };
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

    private object Prepare(
        MutationBaseline baseline,
        MutationScope scope,
        MutationRunOptions options,
        MutationOracleIndex oracle,
        MetadataReference[] references,
        Trulic.Compiler.Config.TrulicProjectConfig? variantConfig,
        int moduleIndex,
        MutationVariant variant,
        CancellationToken cancellationToken)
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
        var analysis = SemanticAnalyzer.Analyze(
            scoped, variantConfig, scope.AbsolutePaths, scope.ConfigDirectory);
        var analysisRejected = Internal.VerificationPipeline.TheBuildRejects(analysis.Diagnostics, variantConfig);
        if (analysisRejected
            || !TargetLandingsProve(scoped, scope.ModulePaths, variant, cancellationToken))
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
        return new Pending(moduleIndex, variant, scope, substituted, scope.ForRun(analysis.Modules, baseline.Modules), selected,
            qualified.Count, disqualifiedCount);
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
        int DisqualifiedCount);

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
            cancellationToken);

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

        var assessment = _equivalenceProver.Check(
            baseline.Modules[moduleIndex], baseline.Modules, variant, cancellationToken);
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
            ImportersOf(modules, judged);
        var subjects = ModuleVcGenerator.CollectSubjects(
                modules, modulePaths, judged,
                landingCache: null,
                claimFilter: typeTarget ? LandingAndInvariantClaims : LandingClaimsOnly,
                cancellationToken: cancellationToken)
            .Where(subject => subject.Claim == ModuleVcClaim.AliasLanding
                    && (typeTarget || string.Equals(subject.TargetFunction, target, StringComparison.Ordinal))
                || subject.Claim == ModuleVcClaim.InvariantPreservation
                    && subject.TargetFunction.StartsWith(target + ".", StringComparison.Ordinal))
            .OrderBy(subject => subject.TargetFunction.StartsWith(variant.Module.Name + ".", StringComparison.Ordinal) ? 0 : 1)
            .ToList();
        if (subjects.Count == 0)
            return true;
        if (subjects.Count == 1)
        {
            var output = ModuleVcGenerator.Discharge(subjects, maxParallelSmt: 1, cancellationToken: cancellationToken);
            return output.Results[0].State == VerificationState.Verified;
        }
        using var failFast = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var allVerified = 1;
        var degree = Math.Min(subjects.Count, Environment.ProcessorCount);
        try
        {
            SmtWorkScheduler.For(subjects.Count, degree, i =>
            {
                if (Volatile.Read(ref allVerified) == 0) return;
                var output = ModuleVcGenerator.Discharge([subjects[i]], maxParallelSmt: 1, cancellationToken: failFast.Token);
                if (output.Results[0].State != VerificationState.Verified
                    && Interlocked.Exchange(ref allVerified, 0) == 1)
                {
                    failFast.Cancel();
                }
            }, failFast.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && Volatile.Read(ref allVerified) == 0)
        {
            return false;
        }
        return Volatile.Read(ref allVerified) == 1;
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
