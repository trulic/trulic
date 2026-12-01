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

/// <summary>
/// The mutation orchestration layer (ADR-0019 §Layout, #82 item 4). For a
/// green <see cref="MutationBaseline"/>: enumerate every variant of every
/// module, filter each variant's oracle (closure entanglement, then the
/// coverage pre-filter), execute only the covering rows through the shared
/// <see cref="ExecutionStage"/> seam, and classify with the dogfooded
/// <c>MutationPolicy.trulic</c> fold. Each variant is analyzed on its own,
/// over its <see cref="MutationScope"/>; the variants of one scope that reach
/// execution share one compiled batch where the stage offers one
/// (<see cref="IVariantBatchStage"/>, ADR-0037), and the rest run
/// emit → compile → load → execute one by one. The equivalence check runs
/// for indistinguishable variants by default. The forall tier and proof cache
/// do not — the stage seam has no cache parameter, so <c>cacheRoot: null</c>
/// holds by construction.
/// <para>
/// Concurrency: variants run in parallel (bounded by
/// <see cref="MutationRunOptions.MaxDegreeOfParallelism"/>) into
/// pre-ordered slots, so results are deterministic — module order, then
/// site location, then generation order — regardless of scheduling.
/// Lifecycle: <see cref="Dispose"/> cancels in-flight runs and DRAINS them
/// (blocks until every active <see cref="Run"/> returns); a disposed runner
/// refuses new runs loudly. Z3-bound tiers (forall claims, equivalence) are
/// serialised on one gate — the native solver context is not a place to
/// discover parallelism.
/// </para>
/// </summary>
internal sealed class MutationRunner : IMutationRunner
{
    private readonly IVariantExecutionStage _stage;
    private readonly IMutationVariantSource _variantSource;
    private readonly IEquivalenceProver _equivalenceProver;
    // Where each variant's body and its stage call run: the pool, or a test's
    // scheduler with one free worker. The caller's one wait stays outside it.
    private readonly TaskScheduler _variantScheduler;
    // Called when a cancelled run starts to drain a call its wait gave up on:
    // the one point a test can order a late stage result after. Null in production.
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
                // A parallel loop wraps a cancellation its body observed on a
                // token of its own, such as the solver's linked one. The run
                // was still cancelled, so the caller gets a cancellation.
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

    /// <summary>
    /// The equivalence verdict, asked again, on each variant
    /// <paramref name="pick"/> chooses among the derived variants of the
    /// declarations <paramref name="targets"/> admits. No row runs.
    /// <paramref name="pick"/> sees each declaration's variants together, in
    /// the order a run derives them.
    /// </summary>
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

    /// <summary>Cancel in-flight runs and block until they drain. Idempotent;
    /// a variant mid-stage cannot be aborted, so the drain waits it out —
    /// bounded by <see cref="MutationRunOptions.VariantWallClock"/>, so a
    /// non-returning stage call is abandoned rather than hanging Dispose.</summary>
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
        // Prepare every variant first, so one batch per scope can serve the ones that reach execution.
        // When parallel, dispatch scopes with checked types or larger module closures first so
        // Z3-backed landing/equivalence checks start immediately rather than forming a tail.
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
        // Host C# can keep state across rows, so an outcome can depend on the
        // order they run in, which no key holds.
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
            // Schedule largest scopes first (LPT) so heavy batches start immediately
            // rather than creating a straggler tail at the end of Compile.
            var groups = toRun.GroupBy(i => ((Pending)prepared[i]).Scope.Key, StringComparer.Ordinal)
                .OrderByDescending(g => g.Count())
                .ToList();
            var loaded = new IVariantBatch[groups.Count];
            progress?.PhaseStarted(MutationPhase.Compile, groups.Count, cached: 0);
            try
            {
                Parallel.For(0, groups.Count, parallelOptions, g =>
                {
                    var scope = ((Pending)prepared[groups[g].First()]).Scope;
                    foreach (var m in scope.RunNames)
                        compiledModules.TryAdd(m, 0);
                    loaded[g] = batchStage.Prepare(
                        scope, variantConfig, references,
                        groups[g].Select(i => new VariantBatchRequest(
                            i + 1, ((Pending)prepared[i]).RunModules, ((Pending)prepared[i]).Selected)).ToList(),
                        parallelOptions, cancellationToken);
                    progress?.Advanced(MutationPhase.Compile);
                });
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

    /// <summary>Every variant of every module — scoped to
    /// <see cref="MutationRunOptions.TargetFqn"/> when set — pre-ordered
    /// deterministically: module order, then edited-site location, then
    /// generation order. A variant inside an outcome TRULIC3005 names is left
    /// out (<see cref="MutationBaseline.UntakenOutcomes"/>): no row reaches
    /// it, which that diagnostic already says.</summary>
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

        // Oracle closure (ADR-0019): rows of the scope whose subject can reach
        // the mutated declaration are the candidate judges; among them, a row whose
        // input/expected expression closure contains the declaration — and
        // whose subject is not the declaration itself — is disqualified.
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

        // Analysis gate: a variant the type system rejects is Distinguished
        // (ByAnalysis) WITHOUT ever being compiled or executed — it is
        // evidence about the type system and leaves the denominator. It is
        // judged as the build judges it, at the severities the system
        // configures: an error the system lowers is in every variant, and read
        // raw it rejected them all, so no survivor was ever reported (#1276);
        // a warning the system raises to an error rejects the variant, as it
        // fails the build (pass 8, N17).
        var substituted = Substitute(baseline.Modules, moduleIndex, variant.Module);
        var scoped = scope.Substitute(moduleIndex, variant.Module);
        var analysis = SemanticAnalyzer.AnalyzeForBuildErrors(
            scoped, variantConfig, scope.AbsolutePaths, scope.ConfigDirectory);
        var analysisRejected = Internal.VerificationPipeline.TheBuildRejects(analysis.Diagnostics, variantConfig);
        // The landing gate (#751) is part of the build: a variant whose target
        // lands a value Z3 cannot prove valid (TRULIC3020) is rejected as an
        // ill-typed one is, judged per variant.
        if (analysisRejected
            || !TargetLandingsProve(scoped, scope.ModulePaths, variant, cancellationToken))
        {
            return Finish(
                variant, MutationOutcomePolicy.Classify(true, oracleEmpty: false, MutationOutcomePolicy.AgreesSignal),
                qualified.Count, disqualifiedCount, executedRowCount: 0, siteReached: false,
                equivalenceAssessment: null);
        }

        // Every candidate judge entangled → the mirroring tautology made
        // visible: "no independent oracle", a finding in its own right.
        if (qualified.Count == 0 && relevant.Count > 0)
        {
            return Finish(
                variant, MutationOutcomePolicy.Classify(false, oracleEmpty: true, MutationOutcomePolicy.AgreesSignal),
                oracleRowCount: 0, disqualifiedCount, executedRowCount: 0, siteReached: false,
                equivalenceAssessment: null);
        }

        // A row whose baseline execution misses the edited site cannot
        // distinguish the variant.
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

        // Execute the covering rows against the substituted module set. The
        // resolved-identity modules re-analyze to themselves, so the manifest
        // entry keys (target FQN + entry name) are stable across the runs.
        var selected = new HashSet<(string, string)>(
            covering.Select(r => (r.TargetFunction, r.EntryName)));
        // The stage call is bounded by the defensive wall clock (ADR-0019):
        // an extern host implementation is purity-gated but not
        // termination-checked, so a variant can drive a covering row into a
        // body that never returns. On expiry the call is abandoned (the
        // leaked thread is the documented cost of the pathological path) and
        // the variant classifies as infrastructure loss below — the run, and
        // the CI gate on it, always complete.
        return new Pending(moduleIndex, variant, scope, substituted, scope.ForRun(analysis.Modules, baseline.Modules), selected,
            qualified.Count, disqualifiedCount);
    }

    private static List<(string HintName, string SourceText)> ExternImplSources(MutationScope scope) =>
        VerificationPipeline.CollectExternImplSources(scope.Modules, scope.ModulePaths, out _, out _);

    /// <summary>The loaded batches of one run, by variant id; disposing unloads them all.</summary>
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

    /// <summary>
    /// Run <paramref name="body"/> for each item on <paramref name="scheduler"/>,
    /// at most <see cref="ParallelOptions.MaxDegreeOfParallelism"/> at once, and
    /// block until every started body ends. This is the run's one blocking
    /// wait: a body awaits its stage call, so no worker waits for each variant.
    /// Each body is queued on the scheduler, not run on the thread the previous
    /// one ended on, so every item takes a worker the scheduler grants. As in
    /// <see cref="Parallel.ForEach{TSource}(IEnumerable{TSource}, ParallelOptions, Action{TSource})"/>,
    /// no item starts after a failure or a cancellation, and failures surface
    /// the same way.
    /// </summary>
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

    // A stage call's closure holds only these arguments, so an abandoned call
    // does not keep the run's state alive.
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

    /// <summary>
    /// Run one variant's execution under the defensive wall clock
    /// (<see cref="MutationRunOptions.VariantWallClock"/>), which starts when
    /// the call is queued. Null means the clock expired: the call is
    /// abandoned and the variant is Unassessed.
    /// </summary>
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
            // Cancelled: wait out the in-flight call, which observes
            // cancellation between entries, still bounded by the clock.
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

    /// <summary>Whether <paramref name="call"/> ends within <paramref name="clock"/>
    /// and before <paramref name="cancellationToken"/> is cancelled. Which task
    /// ends first decides, so a call that fails with its own
    /// <see cref="TimeoutException"/> still counts as ended.</summary>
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

    /// <summary>
    /// The opt-in forall tier: re-discharge the baseline-Verified
    /// <c>verify … forall</c> claims whose target is the mutated declaration
    /// against the variant module — proven and sampled claims both judge the
    /// variant (#922), and claims on other declarations are stripped, so the
    /// dispatcher discharges exactly the scoped set with
    /// no cache (<c>cache: null</c>; every variant Logic Hash is fresh, so a
    /// cache entry would be permanent garbage). A Verified→Failed/Refused
    /// flip distinguishes; solver loss (Unverified) is evidence of nothing. A
    /// sampled claim re-samples under the seed the baseline drew it with (the
    /// baseline's target hashes are passed, ADR-0019), so the variant is
    /// judged on the same cases, and a Failed rerun carries the
    /// counterexample that separates it.
    /// </summary>
    private static bool ProofTierDistinguishes(
        MutationBaseline baseline,
        List<ModuleDecl> substituted,
        int moduleIndex,
        MutationVariant variant,
        CancellationToken cancellationToken)
    {
        // A function's claims, or a transitions block's (#744): those are
        // grouped under the block's host, which is the mutated declaration.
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

    /// <summary>
    /// Re-discharge the target function's <c>verify … forall</c> claims
    /// against <paramref name="substituted"/>, discharging only the mutated
    /// module. The caller holds the SMT gate.
    /// </summary>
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

        // The BASELINE's hashes, not the variant's: with no cache the hashes
        // only seed the sampler, and the baseline's give each claim the seed
        // it held under, so the variant is judged on the same case set.
        // The run checks Z3's answers here too (#1049), and only the state
        // reaches the verdict: a proof the run falsifies tells the variant
        // apart, and a counterexample the run refutes is Unverified, which
        // tells nothing apart. The rerun's TRULIC3024 is not reported: the
        // variant is not the user's program, and the baseline run reports a
        // disagreement on the program itself.
        return ProofConjectureDispatcher.Run(
            scoped, baseline.ModulePaths, cache: null, targetHashes: baseline.TargetHashes,
            limitToModules: new HashSet<string>(StringComparer.Ordinal)
            {
                substituted[moduleIndex].Name,
            },
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// The verdict a rerun is judged by. A claim Z3 proved at baseline is
    /// judged by Z3: if the variant ran the sampler, Z3 refused the variant,
    /// and a refusal is a flip whatever the sampler then said (the variant no
    /// longer even encodes, which is the judgement the proof tier made before
    /// #922). A claim the sampler held at baseline is judged by the sampler.
    /// </summary>
    private static VerificationState RerunVerdict(VerificationResult baseline, VerificationResult rerun) =>
        VerificationStatePolicy.IsProven(baseline) && rerun.SampledCases is not null
            ? VerificationState.Refused
            : rerun.State;

    /// <summary>The module with only the target's forall claims kept, so
    /// the dispatcher's discharge scope IS the forall tier's contract. The
    /// target is a function, or the union, shape or entity whose transitions
    /// block states the claims (#744).</summary>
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

    /// <summary>
    /// The config variant re-analysis runs under: identical to the baseline's,
    /// except <c>module_names</c> coerced to declared mode. The baseline's
    /// modules already CARRY their folder-derived identities (ADR-0014 —
    /// <c>VerifyRunner</c> analyzes the raw parse and keeps the resolved
    /// modules), and derivation is not idempotent: re-deriving would prefix
    /// the resolved name's segments again, silently renaming every module so
    /// no baseline oracle row's manifest key matches — the covering filter
    /// would select nothing and every variant would fold the identity. The
    /// config directory stays threaded for any other analysis concern.
    /// </summary>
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

    /// <summary>
    /// Whether every landing the variant's target makes proves (#751): the
    /// landings in the target function, or, for a mutated alias, shape or
    /// entity with checks, every landing in its module and in each module that
    /// imports it, directly or through another, since each one may be read
    /// against the type's checks. A shape's or an entity's variant also owes
    /// its transition arrows' proofs (S6b): an arrow whose update no longer
    /// keeps the record's checks does not build.
    /// </summary>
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
            // Check subjects in the mutated module before transitive importers so
            // local landing failures short-circuit without discharging importers.
            .OrderBy(subject => subject.TargetFunction.StartsWith(variant.Module.Name + ".", StringComparison.Ordinal) ? 0 : 1)
            .ToList();
        if (subjects.Count == 0)
            return true;
        if (subjects.Count == 1)
        {
            var output = ModuleVcGenerator.Discharge(subjects, maxParallelSmt: 1, cancellationToken: cancellationToken);
            return output.Results[0].State == VerificationState.Verified;
        }
        // Discharge subjects in parallel while failing fast as soon as any
        // landing fails so passing type targets fan out across idle cores and
        // failing ones cancel remaining importer proofs immediately.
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

    /// <summary>Adds to <paramref name="names"/> every module that imports
    /// one of them, until none is left to add.</summary>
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
