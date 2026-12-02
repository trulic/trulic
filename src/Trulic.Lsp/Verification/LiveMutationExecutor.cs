using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Verification;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;

namespace Trulic.Lsp.Verification;

/// <summary>
/// Production <see cref="ILiveMutationExecutor"/>: reuses the live row
/// pipeline's warm instrumented <see cref="IncrementalDriver"/> when a single
/// shard covers the batch's <see cref="MutationScope.RunNames"/> and its
/// module hashes match the requested snapshot (zero second baseline compile),
/// falling back to a scoped whole-workspace baseline otherwise. Executes
/// rows-only mutation (<c>IncludeProofTier = false</c>,
/// <c>CheckEquivalence = false</c>, <c>IncludeHostCallEdges = true</c>)
/// through <see cref="MutationRunner"/> with the shared outcome cache under
/// <c>&lt;root&gt;/.trulic/mutation-cache/</c>.
/// </summary>
internal sealed class LiveMutationExecutor : ILiveMutationExecutor
{
    private readonly Func<IReadOnlySet<string>, string?, CancellationToken, Task<WarmMutationBaseline?>> _captureWarmBaseline;
    private readonly MutationRunner _runner;
    private int _fallbackBaselineLoads;

    public LiveMutationExecutor(LiveVerificationCoordinator? liveCoordinator)
        : this(
            liveCoordinator is null
                ? static (_, _, _) => Task.FromResult<WarmMutationBaseline?>(null)
                : (runModules, configDir, ct) =>
                    liveCoordinator.TryCaptureMutationBaselineAsync(runModules, configDir, ct),
            runner: null)
    {
    }

    internal LiveMutationExecutor(LiveVerificationCoordinator liveCoordinator, MutationRunner runner)
        : this(
            (runModules, configDir, ct) =>
                liveCoordinator.TryCaptureMutationBaselineAsync(runModules, configDir, ct),
            runner)
    {
        ArgumentNullException.ThrowIfNull(liveCoordinator);
    }

    internal LiveMutationExecutor(
        Func<IReadOnlySet<string>, string?, CancellationToken, Task<WarmMutationBaseline?>> captureWarmBaseline,
        MutationRunner? runner = null)
    {
        _captureWarmBaseline = captureWarmBaseline ?? throw new ArgumentNullException(nameof(captureWarmBaseline));
        _runner = runner ?? new MutationRunner();
    }

    public async Task<LiveMutationBatchOutput> ExecuteAsync(
        LiveMutationBatchRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        var targetSet = request.Targets
            .Select(t => t.TargetFqn)
            .ToHashSet(StringComparer.Ordinal);
        var expectedHashes = MutationStatus.CurrentHashes(request.AllModules);

        var baselineStart = Stopwatch.GetTimestamp();
        WarmMutationBaseline? warm = null;
        // Reuse the warm driver only for pure scopes without a namespace prefix:
        // host C# impls can hold mutable static readonly arrays (PurityGate), so
        // host scopes always execute in an isolated fallback assembly.
        if (request.Config?.NamespacePrefix is null && request.BoundImplFiles.Count == 0)
        {
            warm = await _captureWarmBaseline(
                request.RunModuleNames, request.RootPath, cancellationToken).ConfigureAwait(false);
        }

        bool usedWarmDriver;
        WarmMutationBaseline captured;
        if (warm is not null && WarmBaselineMatchesRequest(warm, request, expectedHashes))
        {
            usedWarmDriver = true;
            captured = warm;
        }
        else
        {
            usedWarmDriver = false;
            captured = CaptureFallbackBaseline(request, cancellationToken);
        }
        var baselineRowsMs = Stopwatch.GetElapsedTime(baselineStart).TotalMilliseconds;

        if (!captured.Baseline.IsOk)
        {
            return new LiveMutationBatchOutput(
                BaselineUnavailable: true,
                CountsByTarget: new Dictionary<string, DocMutationCounts>(StringComparer.Ordinal),
                MeasuredHashes: ExtractMeasuredHashes(captured.DriverModules, targetSet),
                SkippedDeclarations: new HashSet<string>(StringComparer.Ordinal),
                BaselineHostStamps: captured.HostStamps,
                BaselineLoadCount: captured.BaselineLoadCount,
                UsedWarmDriver: usedWarmDriver,
                CompiledModules: captured.BaselineCompiledModules,
                ExecutedRows: [],
                VariantExecutedRowCount: 0,
                Timings: new LiveMutationStageTimings(0, baselineRowsMs, 0, 0, 0, 0, 0, 0));
        }

        var baseline = captured.Baseline.Value;
        var phaseClock = new PhaseTimingProgress();
        var options = new MutationRunOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, request.MaxVariantParallelism),
            IncludeProofTier = false,
            CheckEquivalence = false,
            IncludeHostCallEdges = true,
            TargetFilter = targetSet.Contains,
            CacheRoot = request.RootPath,
            Progress = phaseClock,
        };

        var report = _runner.Run(baseline, options, cancellationToken);
        phaseClock.Complete();

        var modulesByName = baseline.Modules.ToDictionary(m => m.Name, m => m, StringComparer.Ordinal);
        var declaredTargets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in baseline.Modules)
        {
            foreach (var decl in module.Declarations)
            {
                if (LogicHasher.DeclName(decl) is { } declName)
                    declaredTargets.Add(module.Name + "." + declName);
            }
        }

        var identities = MutationRatchet.Identities(report.Variants.Select(v => v.Variant));
        var variantsByTarget = new Dictionary<string, List<DocMutationVariant>>(StringComparer.Ordinal);
        foreach (var target in targetSet)
        {
            if (declaredTargets.Contains(target) && !baseline.SkippedDeclarations.Contains(target))
                variantsByTarget[target] = [];
        }

        var variantExecutedRows = 0;
        foreach (var variantResult in report.Variants)
        {
            variantExecutedRows += variantResult.ExecutedRowCount;
            var targetFqn = variantResult.Variant.TargetFqn;
            if (!variantsByTarget.TryGetValue(targetFqn, out var bucket))
                variantsByTarget[targetFqn] = bucket = [];

            var moduleName = MutationScope.ResolveModuleName(targetFqn, modulesByName.ContainsKey);
            var originalModule = moduleName is not null && modulesByName.TryGetValue(moduleName, out var mod)
                ? mod
                : baseline.Modules[0];
            bucket.Add(MutationEvidence.Of(variantResult, identities[variantResult.Variant], originalModule));
        }

        var countsByTarget = new Dictionary<string, DocMutationCounts>(StringComparer.Ordinal);
        foreach (var (target, variants) in variantsByTarget)
            countsByTarget[target] = DocMutationCounts.Of(variants);

        var compiledModules = new HashSet<string>(report.CompiledModules, StringComparer.Ordinal);
        if (captured.DidCompileBaseline)
            compiledModules.UnionWith(captured.BaselineCompiledModules);

        var timings = new LiveMutationStageTimings(
            PlanMs: 0,
            BaselineRowsMs: baselineRowsMs,
            PrepareMs: phaseClock.DurationMs(MutationPhase.Prepare),
            CacheLookupMs: phaseClock.DurationMs(MutationPhase.Lookup),
            CompileMs: phaseClock.DurationMs(MutationPhase.Compile),
            ExecuteMs: phaseClock.DurationMs(MutationPhase.Execute),
            AssessMs: phaseClock.DurationMs(MutationPhase.Assess),
            PublishMs: 0);

        return new LiveMutationBatchOutput(
            BaselineUnavailable: false,
            CountsByTarget: countsByTarget,
            MeasuredHashes: ExtractMeasuredHashes(baseline.Modules, targetSet),
            SkippedDeclarations: baseline.SkippedDeclarations,
            BaselineHostStamps: captured.HostStamps,
            BaselineLoadCount: captured.BaselineLoadCount,
            UsedWarmDriver: usedWarmDriver,
            CompiledModules: compiledModules.OrderBy(n => n, StringComparer.Ordinal).ToList(),
            ExecutedRows: report.ExecutedRows,
            VariantExecutedRowCount: variantExecutedRows,
            Timings: timings);
    }

    /// <summary>
    /// Require the warm driver's loaded modules to match the requested
    /// workspace snapshot on every declaration in <see cref="LiveMutationBatchRequest.RunModuleNames"/>
    /// (and on bound host impl stamps) before reusing it. If the warm driver
    /// has not yet received an edit or rescan, fall back to compiling from
    /// <see cref="LiveMutationBatchRequest.AllModules"/>.
    /// </summary>
    private static bool WarmBaselineMatchesRequest(
        WarmMutationBaseline warm,
        LiveMutationBatchRequest request,
        IReadOnlyDictionary<string, MutationRatchet.Entry> expectedHashes)
    {
        var warmModuleNames = warm.DriverModules.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        if (!warmModuleNames.IsSupersetOf(request.RunModuleNames))
            return false;

        var requestModuleNames = request.AllModules.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        var warmHashes = MutationStatus.CurrentHashes(warm.DriverModules);

        var expectedCountInScope = 0;
        foreach (var (target, expected) in expectedHashes)
        {
            var mod = MutationScope.ResolveModuleName(target, requestModuleNames.Contains);
            if (mod is null || !request.RunModuleNames.Contains(mod))
                continue;
            expectedCountInScope++;
            if (!warmHashes.TryGetValue(target, out var actual)
                || !string.Equals(actual.Logic, expected.Logic, StringComparison.Ordinal)
                || !string.Equals(actual.Rows, expected.Rows, StringComparison.Ordinal))
            {
                return false;
            }
        }

        var warmCountInScope = 0;
        foreach (var target in warmHashes.Keys)
        {
            var mod = MutationScope.ResolveModuleName(target, warmModuleNames.Contains);
            if (mod is not null && request.RunModuleNames.Contains(mod))
                warmCountInScope++;
        }
        if (warmCountInScope != expectedCountInScope)
            return false;

        if (request.BoundImplFiles.Count > 0)
        {
            foreach (var implPath in request.BoundImplFiles)
            {
                if (!request.InitialHostStamps.TryGetValue(implPath, out var expectedStamp)
                    || !warm.HostStamps.TryGetValue(implPath, out var warmStamp)
                    || !string.Equals(expectedStamp, warmStamp, StringComparison.Ordinal))
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static Dictionary<string, (string Logic, string Rows)> ExtractMeasuredHashes(
        IReadOnlyList<ModuleDecl> modules,
        HashSet<string> targetSet)
    {
        var current = MutationStatus.CurrentHashes(modules);
        var map = new Dictionary<string, (string Logic, string Rows)>(StringComparer.Ordinal);
        foreach (var target in targetSet)
        {
            if (current.TryGetValue(target, out var entry))
                map[target] = (entry.Logic, entry.Rows);
        }
        return map;
    }

    private WarmMutationBaseline CaptureFallbackBaseline(
        LiveMutationBatchRequest request,
        CancellationToken cancellationToken)
    {
        var loadCount = Interlocked.Increment(ref _fallbackBaselineLoads);

        // Scope fallback analysis and compilation to request.RunModuleNames so
        // an error in a disconnected module never poisons a pure scope (while
        // host C# scopes already carry the full system in RunModuleNames).
        var modules = new List<ModuleDecl>();
        var paths = new List<string>();
        for (var i = 0; i < request.AllModules.Count && i < request.AllModulePaths.Count; i++)
        {
            if (request.RunModuleNames.Contains(request.AllModules[i].Name))
            {
                modules.Add(request.AllModules[i]);
                paths.Add(request.AllModulePaths[i]);
            }
        }
        if (modules.Count == 0)
        {
            modules.AddRange(request.AllModules);
            paths.AddRange(request.AllModulePaths);
        }
        var compiledNames = modules.Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();

        var analysis = SemanticAnalyzer.Analyze(modules, request.Config);
        if (VerificationPipeline.StopTheRun(analysis.Diagnostics, request.Config))
        {
            var effective = request.Config is null
                ? analysis.Diagnostics
                : TrulicProjectConfigLoader.ApplyOverrides(analysis.Diagnostics, request.Config);
            var offenders = effective
                .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
                .Select(d => $"{d.Code}: {d.Message}")
                .ToList();
            return new WarmMutationBaseline(
                Trulic.Runtime.Result.Error<MutationBaseline, MutationBaselineRejection>(
                    new MutationBaselineRejection("baseline run has error diagnostics", offenders)),
                analysis.Modules,
                HostSourceStamps.ComputeForModules(modules, paths),
                loadCount,
                DidCompileBaseline: false,
                BaselineCompiledModules: []);
        }

        var load = ExecutionStage.Load(
            analysis.Modules,
            paths,
            request.Config,
            VerificationPipeline.BuildReferences(),
            cancellationToken);
        var hostStamps = load.ImplStamps is not null
            ? new Dictionary<string, string>(load.ImplStamps, StringComparer.Ordinal)
            : HostSourceStamps.ComputeForModules(analysis.Modules, paths);

        if (load.Stage is null)
        {
            var allDiags = analysis.Diagnostics.Concat(load.Diagnostics).ToList();
            var effective = request.Config is null
                ? allDiags
                : TrulicProjectConfigLoader.ApplyOverrides(allDiags, request.Config);
            var offenders = effective
                .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
                .Select(d => $"{d.Code}: {d.Message}")
                .ToList();
            return new WarmMutationBaseline(
                Trulic.Runtime.Result.Error<MutationBaseline, MutationBaselineRejection>(
                    new MutationBaselineRejection("baseline run has error diagnostics", offenders)),
                analysis.Modules,
                hostStamps,
                loadCount,
                DidCompileBaseline: true,
                BaselineCompiledModules: compiledNames);
        }

        var allModuleNames = analysis.Modules.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        IReadOnlyList<VerificationResult> results;
        try
        {
            results = load.Stage.ExecuteSelected(
                entry =>
                {
                    var mod = MutationScope.ResolveModuleName(entry.TargetFunction, allModuleNames.Contains);
                    return mod is not null && request.RunModuleNames.Contains(mod);
                },
                cancellationToken,
                recordCalls: true);
        }
        finally
        {
            load.Stage.Dispose();
        }

        var allDiagnostics = analysis.Diagnostics.Concat(load.Diagnostics).ToList();
        var verifyRun = new VerifyRun(allDiagnostics, results)
        {
            Modules = analysis.Modules,
            ModulePaths = paths,
            BranchTables = load.BranchTables,
        };
        var baseline = MutationBaseline.From(
            verifyRun, request.Config, request.RootPath, skipFailedDeclarations: true);

        return new WarmMutationBaseline(
            baseline,
            analysis.Modules,
            hostStamps,
            loadCount,
            DidCompileBaseline: true,
            BaselineCompiledModules: compiledNames);
    }

    public void Dispose() => _runner.Dispose();

    private sealed class PhaseTimingProgress : IMutationProgress
    {
        private readonly Dictionary<MutationPhase, long> _ticks = [];
        private MutationPhase? _current;
        private long _started;

        public void Planned(IReadOnlyList<MutationVariant> variants) { }

        public void PhaseStarted(MutationPhase phase, int items, int cached)
        {
            var now = Stopwatch.GetTimestamp();
            if (_current is { } prev)
                _ticks[prev] = _ticks.GetValueOrDefault(prev) + (now - _started);
            _current = phase;
            _started = now;
        }

        public void Advanced(MutationPhase phase) { }

        public void Assessed(MutationVariantResult result, TimeSpan elapsed) { }

        public void Complete()
        {
            var now = Stopwatch.GetTimestamp();
            if (_current is { } prev)
                _ticks[prev] = _ticks.GetValueOrDefault(prev) + (now - _started);
            _current = null;
        }

        public double DurationMs(MutationPhase phase) =>
            _ticks.TryGetValue(phase, out var ticks)
                ? Stopwatch.GetElapsedTime(0, ticks).TotalMilliseconds
                : 0.0;
    }
}
