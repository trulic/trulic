using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Config;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax.Views;
using Trulic.Verification;
using Trulic.Verification.Internal;
using Trulic.Verification.Mutation;
using Trulic.Compiler.Syntax;

namespace Trulic.Lsp.Verification;

/// <summary>Runs one batch of live mutation (ADR-0046). A pure import closure takes its baseline rows on the Core-IR
/// evaluator (ADR-0049); a closure with an extern module, or one whose rows the evaluator refuses, compiles its own
/// baseline as C#, so the load reports what host code lacks. A run over an evaluated baseline reads the outcome cache
/// but writes nothing to it.</summary>
internal sealed class LiveMutationExecutor : ILiveMutationExecutor
{
    private readonly MutationRunner _runner;
    private readonly bool _evaluateBaseline;
    private int _compiledBaselineLoads;

    /// <param name="runner">The mutation runner; a new one when null.</param>
    /// <param name="evaluateBaseline">Whether a pure closure's baseline runs on the evaluator. Off, every baseline
    /// compiles, as a build's does, and the run writes the outcome cache.</param>
    public LiveMutationExecutor(MutationRunner? runner = null, bool evaluateBaseline = true)
    {
        _runner = runner ?? new MutationRunner();
        _evaluateBaseline = evaluateBaseline;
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

        var baselineStart = Stopwatch.GetTimestamp();
        var captured = await Task.Run(() => CaptureBaseline(request, cancellationToken), cancellationToken)
            .ConfigureAwait(false);
        var baselineRowsMs = Stopwatch.GetElapsedTime(baselineStart).TotalMilliseconds;

        if (!captured.Baseline.IsOk)
        {
            return new LiveMutationBatchOutput(
                BaselineUnavailable: true,
                CountsByTarget: new Dictionary<string, DocMutationCounts>(StringComparer.Ordinal),
                MeasuredHashes: ExtractMeasuredHashes(captured.Modules, targetSet),
                SkippedDeclarations: new HashSet<string>(StringComparer.Ordinal),
                BaselineHostStamps: captured.HostStamps,
                BaselineLoadCount: captured.BaselineLoadCount,
                EvaluatedBaseline: captured.Evaluated,
                BaselineModules: captured.BaselineModules,
                BaselineRefusal: captured.BaselineRefusal,
                CompiledModules: captured.CompiledModules,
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
            CacheReadOnly = captured.Evaluated,
            Progress = phaseClock,
        };

        var report = _runner.Run(baseline, options, cancellationToken);
        phaseClock.Complete();

        var modulesByName = baseline.Modules.ToDictionary(m => m.Name, m => m, StringComparer.Ordinal);
        var declaredTargets = new HashSet<string>(StringComparer.Ordinal);
        var shared = new HashSet<string>(StringComparer.Ordinal);
        void Declare(string target)
        {
            if (!declaredTargets.Add(target)) shared.Add(target);
        }
        foreach (var module in baseline.Modules)
        {
            if (module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax)
            {
                foreach (var decl in syntax.Declarations)
                {
                    if (decl is FunctionDeclarationSyntax or RecordDeclarationSyntax or UnionDeclarationSyntax
                            or EnumDeclarationSyntax or ErrorDeclarationSyntax or TraitDeclarationSyntax
                            or TypeAliasDeclarationSyntax
                        && decl.Name is { } declName)
                        Declare(module.Name + "." + declName);
                }
            }
            else
            {
                foreach (var decl in HirBinder.Bind(module, [module]).Declarations)
                {
                    if (LogicHasher.DeclName(decl) is { } declName)
                        Declare(module.Name + "." + declName);
                }
            }
        }

        var identities = report.Identities();
        var variantsByTarget = new Dictionary<string, List<DocMutationVariant>>(StringComparer.Ordinal);
        foreach (var target in targetSet)
        {
            if (declaredTargets.Contains(target) && (!baseline.SkippedDeclarations.Contains(target) || shared.Contains(target)))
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
        var sharedNames = new Dictionary<string, SharedNameCounts>(StringComparer.Ordinal);
        foreach (var (target, variants) in variantsByTarget)
        {
            var total = DocMutationCounts.Of(variants);
            countsByTarget[target] = total;
            if (!shared.Contains(target)) continue;
            DocMutationCounts? Counts(bool function) =>
                report.SkippedSubjects.Any(s => s.Target == target && (s.Kind == MutationSubjectKind.Unknown || (s.Kind == MutationSubjectKind.Function) == function))
                    ? null : MutationStatus.CountsFor(target, function, variants, total);
            sharedNames[target] = new SharedNameCounts(Counts(true), Counts(false));
        }

        var compiledModules = new HashSet<string>(report.CompiledModules, StringComparer.Ordinal);
        compiledModules.UnionWith(captured.CompiledModules);

        var timings = new LiveMutationStageTimings(
            PlanMs: 0,
            BaselineRowsMs: baselineRowsMs,
            PrepareMs: phaseClock.DurationMs(MutationPhase.Prepare),
            CacheLookupMs: phaseClock.DurationMs(MutationPhase.Lookup),
            CheckMs: phaseClock.DurationMs(MutationPhase.Check),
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
            EvaluatedBaseline: captured.Evaluated,
            BaselineModules: captured.BaselineModules,
            BaselineRefusal: captured.BaselineRefusal,
            CompiledModules: compiledModules.OrderBy(n => n, StringComparer.Ordinal).ToList(),
            ExecutedRows: report.ExecutedRows,
            VariantExecutedRowCount: variantExecutedRows,
            Timings: timings,
            SharedNames: sharedNames,
            Exploration: ExplorationStatus.AfterEdit(request, cancellationToken));
    }

    private static Dictionary<string, (string Logic, string Rows)> ExtractMeasuredHashes(
        IReadOnlyList<ParsedModule> modules,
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

    /// <summary>The baseline one batch measures its variants against.</summary>
    /// <param name="Modules">The analyzed modules the baseline ran over.</param>
    /// <param name="Evaluated">The baseline rows ran on the Core-IR evaluator; nothing was compiled.</param>
    /// <param name="BaselineModules">The modules whose rows the baseline ran.</param>
    /// <param name="CompiledModules">The modules the baseline compiled as C#; empty when it was evaluated.</param>
    /// <param name="BaselineLoadCount">How many baselines this executor has compiled so far.</param>
    /// <param name="BaselineRefusal">Why the evaluator did not run the baseline of a pure closure, if it did not.</param>
    private sealed record CapturedBaseline(
        Trulic.Runtime.Result<MutationBaseline, MutationBaselineRejection> Baseline,
        IReadOnlyList<ParsedModule> Modules,
        IReadOnlyDictionary<string, string> HostStamps,
        bool Evaluated,
        IReadOnlyList<string> BaselineModules,
        IReadOnlyList<string> CompiledModules,
        int BaselineLoadCount,
        string? BaselineRefusal = null);

    private CapturedBaseline CaptureBaseline(
        LiveMutationBatchRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var modules = new List<ParsedModule>();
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
        var moduleNames = modules.Select(m => m.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();

        var analysis = SemanticAnalyzer.AnalyzeComponent(modules, request.Config);
        if (VerificationPipeline.StopTheRun(analysis.Diagnostics, request.Config))
        {
            return new CapturedBaseline(
                Rejected(analysis.Diagnostics, request.Config),
                analysis.Modules,
                HostSourceStamps.ComputeForModules(modules, paths),
                Evaluated: false,
                moduleNames,
                CompiledModules: [],
                Volatile.Read(ref _compiledBaselineLoads));
        }

        string? refusal = null;
        if (_evaluateBaseline
            && request.BoundImplFiles.Count == 0
            && !analysis.Modules.Any(m => m.IsExtern || m.ImplPaths.Count > 0)
            && EvaluatedMutationBaseline.Capture(
                analysis, paths, request.Sources, request.RunModuleNames, request.Config, request.RootPath, out refusal, cancellationToken) is { } evaluated)
        {
            return new CapturedBaseline(
                evaluated,
                analysis.Modules,
                HostSourceStamps.ComputeForModules(analysis.Modules, paths),
                Evaluated: true,
                moduleNames,
                CompiledModules: [],
                Volatile.Read(ref _compiledBaselineLoads));
        }

        var loadCount = Interlocked.Increment(ref _compiledBaselineLoads);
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
            return new CapturedBaseline(
                Rejected([.. analysis.Diagnostics, .. load.Diagnostics], request.Config),
                analysis.Modules,
                hostStamps,
                Evaluated: false,
                moduleNames,
                moduleNames,
                loadCount,
                refusal);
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
            Sources = request.Sources,
        };
        var baseline = MutationBaseline.From(
            verifyRun, request.Config, request.RootPath, skipFailedDeclarations: true);

        return new CapturedBaseline(
            baseline,
            analysis.Modules,
            hostStamps,
            Evaluated: false,
            moduleNames,
            moduleNames,
            loadCount,
            refusal);
    }

    private static Trulic.Runtime.Result<MutationBaseline, MutationBaselineRejection> Rejected(
        IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> diagnostics,
        TrulicProjectConfig? config)
    {
        var effective = config is null
            ? diagnostics
            : TrulicProjectConfigLoader.ApplyOverrides(diagnostics, config);
        var offenders = effective
            .Where(d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error)
            .Select(d => $"{d.Code}: {d.Message}")
            .ToList();
        return Trulic.Runtime.Result.Error<MutationBaseline, MutationBaselineRejection>(
            new MutationBaselineRejection("baseline run has error diagnostics", offenders));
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
