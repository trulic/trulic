using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Loader;
using System.Threading;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Boundary;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Config;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Verification.Internal;
using Trulic.Verification.Smt;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Verification;

public static class VerifyRunner
{
    private static readonly AsyncLocal<Action<AssemblyLoadContext>?> LoadContextObserver = new();

    internal static IDisposable ObserveLoadContextsForTests(Action<AssemblyLoadContext> observer)
    {
        var previous = LoadContextObserver.Value;
        LoadContextObserver.Value = observer;
        return new ObserverScope(() => LoadContextObserver.Value = previous);
    }

    public static VerifyRun Run(
        string inputDir,
        string? cacheRoot = null,
        Trulic.Compiler.Config.TrulicProjectConfig? config = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inputDir);

        var files = Directory.GetFiles(inputDir, "*.trulic", SearchOption.AllDirectories);
        var configPath = Trulic.Compiler.Config.TrulicProjectConfigLoader.FindConfigFile(inputDir);
        var configDirectory = configPath is not null ? Path.GetDirectoryName(configPath) : null;
        return RunFiles(files, cacheRoot, config, configDirectory, cancellationToken);
    }

    internal static VerifyRun RunWithProofQueries(
        IReadOnlyList<string> filePaths,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        string? configDirectory,
        Action<ProofExportClaim> proofClaimSink,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        ArgumentNullException.ThrowIfNull(proofClaimSink);

        return RunFilesCore(
            filePaths, cacheRoot: null, config, configDirectory, proofClaimSink, cancellationToken);
    }

    public static VerifyRun RunFiles(
        IReadOnlyList<string> filePaths,
        string? cacheRoot = null,
        Trulic.Compiler.Config.TrulicProjectConfig? config = null,
        string? configDirectory = null,
        CancellationToken cancellationToken = default)
        => RunFilesCore(filePaths, cacheRoot, config, configDirectory, proofClaimSink: null, cancellationToken);

    private static VerifyRun RunFilesCore(
        IReadOnlyList<string> filePaths,
        string? cacheRoot,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        string? configDirectory,
        Action<ProofExportClaim>? proofClaimSink,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filePaths);

        var sources = new List<ParsedSource>(filePaths.Count);
        foreach (var path in filePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sources.Add(ParsedSource.Parse(path, File.ReadAllText(path)));
        }
        return RunParsedCore(sources, cacheRoot, config, configDirectory, proofClaimSink, cancellationToken);
    }

    internal static VerifyRun RunParsed(
        IReadOnlyList<ParsedSource> sources,
        string? cacheRoot,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        string? configDirectory,
        Action<ProofExportClaim>? proofClaimSink,
        CancellationToken cancellationToken,
        bool execute = true,
        ProjectBoundaries? projects = null,
        IReadOnlyList<string>? claimedSubdirectories = null, bool collectInputs = false,
        IReadOnlyList<string>? reviewFiles = null, bool decisionsOnly = false)
    {
        ArgumentNullException.ThrowIfNull(sources);
        return RunParsedCore(
            sources, cacheRoot,
            config, configDirectory, proofClaimSink, cancellationToken, execute, projects, claimedSubdirectories, collectInputs, reviewFiles, decisionsOnly);
    }

    private static VerifyRun RunParsedCore(
        IReadOnlyList<ParsedSource> sources,
        string? cacheRoot,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        string? configDirectory,
        Action<ProofExportClaim>? proofClaimSink,
        CancellationToken cancellationToken,
        bool execute = true,
        ProjectBoundaries? projects = null,
        IReadOnlyList<string>? claimedSubdirectories = null, bool collectInputs = false,
        IReadOnlyList<string>? reviewFiles = null, bool decisionsOnly = false)
    {
        using var project = VerificationWork.Current.Value?.Scope("project");
        var diagnostics = new List<CompilerDiagnostic>();
        // The modules of referenced projects, by resolved name, and every name a diagnostic of one may carry.
        var referenceModules = new HashSet<string>(StringComparer.Ordinal);
        var referenceNames = new HashSet<string>(StringComparer.Ordinal);
        ProjectBoundaries.Project? ReferenceOf(string? file) =>
            projects?.ProjectOf(file) is { } project && !ReferenceEquals(project, projects.Projects[0]) ? project : null;
        var moduleDiagnostics = new List<ModuleDiagnostic>();
        var moduleFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        var parsedModules = new List<ParsedModule>();
        var parsedSources = new Dictionary<string, SourceModule>(StringComparer.Ordinal);
        var parsedInOrder = new List<SourceModule>();
        var modulePaths = new List<string>();
        var absolutePaths = new List<string>();

        void AddDiagnostics(string? moduleName, IEnumerable<CompilerDiagnostic> newDiagnostics) =>
            AddAttributedDiagnostics(newDiagnostics.Select(d => new ModuleDiagnostic(moduleName, d)));

        // A referenced project's findings are its own compile's to report (ADR-0050).
        void AddAttributedDiagnostics(IEnumerable<ModuleDiagnostic> attributed)
        {
            foreach (var md in attributed)
            {
                if (md.ModuleName is not null && referenceNames.Contains(md.ModuleName))
                    continue;
                diagnostics.Add(md.Diagnostic);
                moduleDiagnostics.Add(md);
            }
        }

        bool IsOwnResult(string? sourceFile) => ReferenceOf(sourceFile) is null;

        IReadOnlyDictionary<string, IReadOnlyList<Trulic.Compiler.Lowering.EmittedBranchSite>> branchTables =
            new Dictionary<string, IReadOnlyList<Trulic.Compiler.Lowering.EmittedBranchSite>>();

        IReadOnlyList<SkippedClaim> skippedClaims = Array.Empty<SkippedClaim>();
        AnalysisResult? analysisResult = null;
        IReadOnlyDictionary<string, IReadOnlyList<Coverage.OutcomeKey>> claimOutcomes =
            new Dictionary<string, IReadOnlyList<Coverage.OutcomeKey>>();
        IReadOnlyDictionary<string, IReadOnlySet<Coverage.OutcomeKey>> deadOutcomes =
            new Dictionary<string, IReadOnlySet<Coverage.OutcomeKey>>();
        IReadOnlyList<DeadOutcomeRule.Finding> deadOutcomeFindings = [];
        IReadOnlyDictionary<string, IReadOnlySet<Coverage.OutcomeKey>> untakenOutcomes =
            new Dictionary<string, IReadOnlySet<Coverage.OutcomeKey>>();
        IReadOnlyList<RowSuggestion.Suggested> suggestedRows = [];
        IReadOnlyList<Coverage.FunctionCoverage>? outcomeCoverage = null;

        ExplorationInputs? inputs = null;
        IReadOnlyDictionary<string, string>? implTexts = null;
        IReadOnlyDictionary<string, string>? implStamps = null;
        HashSet<string>? landingFailedKeys = null;
        var executed = false;
        DecisionSelection? selected = null;

        VerifyRun MakeRun(IReadOnlyList<VerificationResult> results) =>
            new(diagnostics, referenceModules.Count == 0 ? results : [.. results.Where(r => IsOwnResult(r.SourceFile))])
            {
                ReferenceModules = referenceModules,
                Config = config,
                StoppedBeforeRunning = StoppedBeforeRunning(
                    execute, parsedModules.Any(m => ManifestSurface.EmitsManifest(m, parsedModules)), executed),
                ModuleDiagnostics = moduleDiagnostics,
                ModuleFiles = moduleFiles,
                Modules = parsedModules,
                Sources = parsedSources,
                ModulePaths = modulePaths,
                ImplTexts = implTexts,
                ImplStamps = implStamps,
                LandingFailedKeys = landingFailedKeys,
                BranchTables = branchTables,
                SkippedClaims = referenceModules.Count == 0 ? skippedClaims : [.. skippedClaims.Where(c => IsOwnResult(c.SourceFile))],
                Analysis = analysisResult,
                OutcomeCoverage = outcomeCoverage,
                ClaimOutcomes = claimOutcomes,
                DeadOutcomes = deadOutcomes,
                DeadOutcomeFindings = deadOutcomeFindings,
                UntakenOutcomes = untakenOutcomes,
                SuggestedRows = suggestedRows,
                Inputs = inputs,
            };

        VerifyRun Complete(IReadOnlyList<VerificationResult> results)
        {
            var run = MakeRun(results);
            if (analysisResult is null || analysisResult.Decisions == DecisionIndex.Empty && reviewFiles is not { Count: > 0 }) return run;
            var parsed = sources.All(s => s.Module is not null);
            var examples = selected?.Examples ?? new DecisionExamples(analysisResult);
            var reviews = DecisionReviews.Compare(analysisResult, moduleFiles, configDirectory, run.Results,
                diagnostic => AddAttributedDiagnostics([diagnostic]), run.LandingFailedKeys,
                ExternImplPaths.FilesOf(parsedModules, modulePaths, (_, _, path) =>
                    run.ImplTexts?.GetValueOrDefault(path) is { } text ? Digest.OfText(text) : null), run.Ledger, reviewFiles, examples);
            if (parsed)
                run.Ledger.FindPending(analysisResult.Decisions, diagnostic => AddAttributedDiagnostics([diagnostic]), examples);
            return run with { DecisionReviews = reviews, ReusedRows = selected?.Reused ?? 0 };
        }

        foreach (var (path, source, fileDiagnostics) in sources)
        {
            var module = source?.Module;
            var attributionKey = module?.Name ?? path;
            if (ReferenceOf(path) is null)
            {
                AddDiagnostics(attributionKey, fileDiagnostics);
                moduleFiles[attributionKey] = path;
            }
            if (module is not null)
            {
                parsedModules.Add(module);
                parsedInOrder.Add(source!);
                modulePaths.Add(path);
                absolutePaths.Add(Path.GetFullPath(path));
            }
        }

        if (parsedModules.Count > 0)
        {
            var written = parsedModules;
            int? ownPrefixCount = null;
            if (projects is not null)
            {
                var ownEnd = 0;
                while (ownEnd < absolutePaths.Count && ReferenceOf(absolutePaths[ownEnd]) is null)
                    ownEnd++;
                var allRefsAfter = true;
                for (var k = ownEnd; k < absolutePaths.Count; k++)
                {
                    if (ReferenceOf(absolutePaths[k]) is null)
                    {
                        allRefsAfter = false;
                        break;
                    }
                }
                if (allRefsAfter && ownEnd < parsedModules.Count)
                    ownPrefixCount = ownEnd;
            }
            var analysis = SemanticAnalyzer.AnalyzeProject(parsedModules, sources.All(s => s.Module is not null || ReferenceOf(s.Path) is not null),
                config, absolutePaths, configDirectory, projects, ownModuleCount: ownPrefixCount);
            analysisResult = analysis;
            parsedModules = analysis.Modules.ToList();
            if (projects is not null)
            {
                var ownership = ReferenceAnalysis.Own(projects, written, parsedModules, absolutePaths);
                referenceModules.UnionWith(ownership.ReferenceModules);
                referenceNames.UnionWith(ownership.ReferenceNames);
                AddDiagnostics(null, ownership.Clashes);
            }
            for (var i = 0; i < parsedModules.Count && i < absolutePaths.Count; i++)
                if (ReferenceOf(absolutePaths[i]) is null)
                    moduleFiles[parsedModules[i].Name] = modulePaths[i];
            // By the name the analysis gives, which a folder-named project derives from the file's place.
            for (var i = 0; i < parsedModules.Count && i < parsedInOrder.Count; i++)
                parsedSources.TryAdd(parsedModules[i].Name, parsedInOrder[i]);
            if (projects is not null)
                config = projects.WithReferencePrefixes(config, parsedModules, absolutePaths);
            AddAttributedDiagnostics(analysis.ModuleDiagnostics);
        }
        if (projects is not null)
            AddAttributedDiagnostics(ReferenceFailures(projects, sources, cancellationToken));
        ValidateProjectCSharpBoundary(
            sources, parsedModules, absolutePaths, config, configDirectory, claimedSubdirectories, ReferenceOf, AddDiagnostics, cancellationToken);
        if (HasErrors(diagnostics, config) || !execute) return Complete(Array.Empty<VerificationResult>());

        // Only the project's own rows, claims and landings run; its references are verified by their own compile.
        var referencePaths = new HashSet<string>(
            modulePaths.Where((path, i) => referenceModules.Contains(parsedModules[i].Name)), StringComparer.Ordinal);
        IReadOnlySet<string>? ownModules = projects is null
            ? null
            : parsedModules.Select(m => m.Name).Where(name => !referenceModules.Contains(name)).ToHashSet(StringComparer.Ordinal);

        if (collectInputs) inputs = new ExplorationInputs(Coverage.CallerRows.BindModules(parsedModules, analysisResult));
        Action<VerificationResult, CapturingRunContext>? observe = inputs is null ? null : inputs.Trace;
        if (analysisResult is not null && !decisionsOnly)
            observe += HistoryObservations.Recorder(analysisResult.Hir);
        if (analysisResult?.Decisions.Entries.Any(d => d.Settled &&
            d.Targets.Any(t => DecisionFingerprintBuilder.IsSpecification(t.Owner))) == true)
        {
            observe += DecisionEvidence.Observe;
            selected = new DecisionSelection(analysisResult, parsedModules, cacheRoot, config);
        }
        if (decisionsOnly && selected is null && !parsedModules.Any(m => m.IsExtern))
            return Complete([]);
        var references = VerificationPipeline.BuildReferences(includeAllBcl: parsedModules.Any(m => m.IsExtern));
        var fragment = ExecutionStage.Run(
            parsedModules, modulePaths, config, references,
            entryFilter: referencePaths.Count == 0 && selected is null && !decisionsOnly ? null :
                entry => !referencePaths.Contains(entry.SourceFile) && (selected?.Execute(entry, decisionsOnly) ?? !decisionsOnly),
            cancellationToken,
            loadContextObserver: alc => LoadContextObserver.Value?.Invoke(alc),
            observe: observe,
            precomputedAnalyses: analysisResult?.Analyses);
        branchTables = fragment.BranchTables;
        // A reference's module or host implementation file that does not build is the reference's error.
        ProjectBoundaries.Project? BuiltBy(string? file) =>
            file is null || projects is null ? null
            : referencePaths.Contains(file) ? ReferenceOf(Path.GetFullPath(file))
            : projects.ProjectAt(file) is { } owner && !ReferenceEquals(owner, projects.Projects[0]) ? owner : null;
        var referenceBuildErrors = fragment.Diagnostics
            .Select(d => (Project: BuiltBy(d.SourceFile), Diagnostic: d))
            .Where(found => found.Project is not null).ToList();
        // Generated code has no folder. When a reference's file failed to build and no file of this project did,
        // the generated code's errors follow from it (a partial method the broken file was to implement).
        var failedReferences = referenceBuildErrors.Select(found => found.Project).Distinct().ToList();
        if (failedReferences.Count == 1
            && !fragment.Diagnostics.Any(d => d.SourceFile is { } file && Path.IsPathRooted(file) && BuiltBy(file) is null))
        {
            referenceBuildErrors.AddRange(fragment.Diagnostics
                .Where(d => d.Code == DiagnosticCodes.GeneratedCodeCompileFailure && d.SourceFile is { } file && !Path.IsPathRooted(file))
                .Select(d => (failedReferences[0], d)));
        }
        AddDiagnostics(null, fragment.Diagnostics.Except(referenceBuildErrors.Select(found => found.Diagnostic)));
        AddAttributedDiagnostics(ReferenceAnalysis.Failures(referenceBuildErrors.Select(found =>
            (found.Project!, found.Diagnostic.SourceFile, found.Diagnostic))));
        if (!fragment.Executed || HasErrors(diagnostics, config))
            return Complete(Array.Empty<VerificationResult>());
        executed = true;
        implTexts = fragment.ImplTexts?
            .DistinctBy(impl => ProjectFolders.CanonicalOrParent(impl.Path), StringComparer.Ordinal)
            .ToDictionary(impl => ProjectFolders.CanonicalOrParent(impl.Path), impl => impl.Text, StringComparer.Ordinal);
        implStamps = fragment.ImplStamps;

        IReadOnlyList<VerificationResult> results = selected?.Combine(fragment.Results) ?? fragment.Results;

        var maxParallelSmt = SmtParallelism.Resolve(config?.Verify?.MaxParallelSmt);
        if (decisionsOnly)
        {
            if (selected is null) return Complete(results);
            var proofs = cacheRoot is null ? null : ProofCache.ForRoot(cacheRoot);
            var claims = ProofConjectureDispatcher.RunSelected(parsedModules, modulePaths, proofs, ownModules,
                maxParallelSmt, selected, cancellationToken);
            proofs?.Flush();
            AddAttributedDiagnostics(claims.ModuleDiagnostics);
            return Complete([.. results, .. claims.Results]);
        }
        var deadOutput = DeadOutcomeRule.Run(
            parsedModules, OutcomesTakenByRows(results, branchTables), maxParallelSmt,
            targets: null, limitToModules: ownModules, precomputedAnalyses: analysisResult?.Analyses,
            cancellationToken: cancellationToken);
        results = results.Concat(DeadOutcomeRule.ResourceResults(deadOutput, parsedModules, modulePaths)).ToArray();
        deadOutcomes = deadOutput.Dead;
        deadOutcomeFindings = deadOutput.Findings;
        AddAttributedDiagnostics(deadOutput.Findings.Select(f =>
            new ModuleDiagnostic(parsedModules[f.ModuleIndex].Name, f.Diagnostic)));

        var targetHashes = analysisResult?.Analyses is { } reusedAnalyses
            ? LogicHasher.ComputeTargetHashes(parsedModules, reusedAnalyses)
            : LogicHasher.ComputeTargetHashes(parsedModules);
        var cache = cacheRoot is not null && proofClaimSink is null ? ProofCache.ForRoot(cacheRoot) : null;
        var rowsFailed = FunctionsWithFailedRows(results);
        var propertyOutput = proofClaimSink is null
            ? ProofConjectureDispatcher.Run(
                parsedModules, modulePaths, cache, targetHashes,
                limitToModules: ownModules,
                collectProofEvidence: config?.Verify?.CollectProofEvidence ?? false,
                maxParallelSmt: maxParallelSmt,
                skipTargets: rowsFailed,
                precomputedAnalyses: analysisResult?.Analyses,
                preboundModules: analysisResult?.Bound,
                cancellationToken: cancellationToken)
            : ProofConjectureDispatcher.RunWithProofQueries(
                parsedModules, modulePaths, cache, targetHashes,
                collectProofEvidence: config?.Verify?.CollectProofEvidence ?? false,
                proofClaimSink,
                maxParallelSmt,
                skipTargets: rowsFailed,
                limitToModules: ownModules,
                precomputedAnalyses: analysisResult?.Analyses,
                preboundModules: analysisResult?.Bound,
                cancellationToken: cancellationToken);
        cache?.Flush();
        skippedClaims = propertyOutput.Skipped;
        claimOutcomes = propertyOutput.ClaimOutcomes;
        AddAttributedDiagnostics(propertyOutput.ModuleDiagnostics);
        if (propertyOutput.Results.Count > 0)
        {
            var merged = new List<VerificationResult>(results.Count + propertyOutput.Results.Count);
            merged.AddRange(results);
            merged.AddRange(propertyOutput.Results);
            results = merged;
        }

        outcomeCoverage = Coverage.TrulicCoverage.Compute(MakeRun(results));
        var callerContext = cacheRoot is null ? null : CallerContext.ForRoot(cacheRoot);
        callerContext?.Update(parsedModules, outcomeCoverage, completePopulation: true, preboundModules: analysisResult?.Bound);
        var obligation = OutcomeObligationRule.Check(
            parsedModules, outcomeCoverage,
            suggest: rowsFailed.Count == 0,
            rows: inputs is null ? null : asked => RowSuggestion.Rows(parsedModules, asked, inputs, cancellationToken),
            config: config, callerContext: callerContext, preboundModules: analysisResult?.Bound,
            cancellationToken: cancellationToken);
        AddAttributedDiagnostics(obligation.Select(f =>
            new VerificationDiagnostic(parsedModules[f.ModuleIndex].Name, f.Diagnostic, f.Target)));
        untakenOutcomes = UntakenByTarget(obligation);
        suggestedRows = [.. obligation.Where(f => f.Row is not null && !referenceModules.Contains(parsedModules[f.Row.ModuleIndex].Name)).Select(f => f.Row!)];

        var verifiedProofs = BuildVerifiedProofIndex(propertyOutput.Results);
        var witnessedVariants = RejectionWitnessIndex.Build(HirBinder.ReuseOrBind(parsedModules, analysisResult?.Bound), results);
        var landingCache = cache is not null ? new LandingProofCache(cache, targetHashes) : null;
        var moduleVcOutput = ModuleVcGenerator.Run(
            parsedModules, modulePaths, verifiedProofs,
            limitToModules: ownModules,
            witnessedVariants: witnessedVariants,
            maxParallelSmt: maxParallelSmt,
            landingCache: landingCache,
            preboundModules: analysisResult?.Bound,
            cancellationToken: cancellationToken);
        cache?.Flush();
        AddAttributedDiagnostics(AttributeModuleDiagnostics(
            moduleVcOutput, parsedModules, modulePaths));
        var landingFailures = LandingRunFailuresWithResults(
            results, moduleVcOutput, parsedModules, modulePaths).ToList();
        if (landingFailures.Count > 0)
        {
            landingFailedKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (_, source) in landingFailures)
                landingFailedKeys.Add(VerifyRun.ClaimKey(source.TargetFunction, source.EntryName));
            AddAttributedDiagnostics(landingFailures.Select(f => f.Diagnostic));
        }
        if (moduleVcOutput.Results.Count > 0)
        {
            var merged = new List<VerificationResult>(results.Count + moduleVcOutput.Results.Count);
            merged.AddRange(results);
            merged.AddRange(moduleVcOutput.Results);
            results = merged;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (cacheRoot is not null) callerContext?.Save(cacheRoot);
        return Complete(results);
    }

    internal static void ValidateProjectCSharpBoundary(
        IReadOnlyList<ParsedSource> sources,
        List<ParsedModule> parsedModules,
        List<string> absolutePaths,
        TrulicProjectConfig? config,
        string? configDirectory,
        IReadOnlyList<string>? claimedSubdirectories,
        Func<string?, ProjectBoundaries.Project?> referenceOf,
        Action<string?, IEnumerable<CompilerDiagnostic>> addDiagnostics,
        CancellationToken cancellationToken)
    {
        var ownBoundaryModules = new List<ParsedModule>();
        var ownModulePaths = new List<string>();
        for (var i = 0; i < parsedModules.Count && i < absolutePaths.Count; i++)
        {
            if (referenceOf(absolutePaths[i]) is not null)
                continue;
            ownBoundaryModules.Add(parsedModules[i]);
            ownModulePaths.Add(absolutePaths[i]);
        }

        var declaredImpls = ExternImplPaths.CollectDeclaredTargets(ownBoundaryModules, ownModulePaths);
        var unparsedOwn = sources
            .Where(s => referenceOf(s.Path) is null && s.Module is null)
            .Select(s => (s.Path, Content: TryReadText(s.Path)))
            .ToList();
        var unparsedHeaderImpls = unparsedOwn.Count > 0
            ? ExternImplPaths.CollectRawHeaderImplPaths(unparsedOwn)
            : null;

        void Emit(IEnumerable<CompilerDiagnostic> diags) => addDiagnostics(null, diags);

        Emit(ExternImplPaths.ResolutionFailures(ownBoundaryModules, ownModulePaths));

        // With a .csproj, dotnet build owns TRULIC4024: only the compiler sees every C# input (ADR-0058).
        if (config is { Layout: ProjectLayout.Library } && configDirectory is not null && !HasCSharpProject(configDirectory))
        {
            foreach (var csPath in TrulicSources.ScanCSharpFiles(configDirectory, config.Exclude, claimedSubdirectories))
            {
                var canonical = ProjectFolders.CanonicalOrParent(csPath);
                if (declaredImpls.ContainsKey(canonical))
                    continue;
                if (unparsedHeaderImpls is not null && unparsedHeaderImpls.Contains(canonical))
                    continue;
                var display = TrulicSources.RelativeToRoot(configDirectory, csPath) ?? csPath;
                Emit([LibraryBoundary.UndeclaredHostSourceDiagnostic(csPath, display)]);
            }
        }

        // Checked here as well as at load time so that a run without execution still reports TRULIC4025.
        foreach (var (canonicalImpl, targets) in declaredImpls)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var text = TryReadText(canonicalImpl);
            if (text is null)
                continue;
            var tree = CSharpSyntaxTree.ParseText(
                text, new CSharpParseOptions(LanguageVersion.CSharp15), canonicalImpl, cancellationToken: cancellationToken);
            Emit(LibraryBoundary.ValidateExternImplTree(tree, targets, cancellationToken));
        }
    }

    private static bool HasCSharpProject(string directory)
    {
        try { return Directory.EnumerateFiles(directory, "*.csproj", SearchOption.TopDirectoryOnly).Any(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string? TryReadText(string path)
    {
        try { return File.Exists(path) ? File.ReadAllText(path) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Each referenced project analyzed as its own compile would, and the host implementation files its
    /// own build requires. One error per project that does not analyze clean.</summary>
    internal static IEnumerable<ModuleDiagnostic> ReferenceFailures(
        ProjectBoundaries projects, IReadOnlyList<ParsedSource> sources, CancellationToken cancellationToken) =>
        ReferenceFailures(projects, sources, cache: null, cancellationToken);

    internal static IEnumerable<ModuleDiagnostic> ReferenceFailures(
        ProjectBoundaries projects,
        IReadOnlyList<ParsedSource> sources,
        IDictionary<string, ModuleDiagnostic?>? cache,
        CancellationToken cancellationToken) =>
        ReferenceAnalysis.Failures(
            projects,
            sources.Select(s => (s.Path, s.Module, s.Diagnostics)),
            (modules, paths) =>
            {
                VerificationPipeline.CollectExternImplSources(modules, paths, out var implDiagnostics, out _);
                return implDiagnostics.Select(d => (d.SourceFile, (CompilerDiagnostic)d));
            },
            cache,
            cancellationToken);

    private static IEnumerable<ModuleDiagnostic> AttributeModuleDiagnostics(
        ModuleVcGenerator.Output output,
        List<ParsedModule> modules,
        List<string> modulePaths)
    {
        foreach (var diagnostic in output.Diagnostics)
        {
            var claim = output.Claims![diagnostic];
            var file = modulePaths.IndexOf(claim.SourceFile);
            var module = file >= 0 ? modules[file].Name : null;
            // A guard warning covers the whole transition. Whichever arrow reports it first still has its own result.
            var shared = diagnostic.Code == DiagnosticCodes.ProofRefusedNonExactOperation;
            yield return new VerificationDiagnostic(module, diagnostic, claim.TargetFunction, shared ? null : claim);
        }
    }

    internal static IEnumerable<ModuleDiagnostic> LandingRunFailures(
        IReadOnlyList<VerificationResult> results,
        ModuleVcGenerator.Output output,
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths) =>
        LandingRunFailuresWithResults(results, output.Results, modules, modulePaths).Select(f => f.Diagnostic);

    internal static IEnumerable<ModuleDiagnostic> LandingRunFailures(
        IReadOnlyList<VerificationResult> results,
        IReadOnlyList<VerificationResult> landings,
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths) =>
        LandingRunFailuresWithResults(results, landings, modules, modulePaths).Select(f => f.Diagnostic);

    internal static IEnumerable<(ModuleDiagnostic Diagnostic, VerificationResult Source)> LandingRunFailuresWithResults(
        IReadOnlyList<VerificationResult> results,
        ModuleVcGenerator.Output output,
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths) =>
        LandingRunFailuresWithResults(results, output.Results, modules, modulePaths);

    internal static IEnumerable<(ModuleDiagnostic Diagnostic, VerificationResult Source)> LandingRunFailuresWithResults(
        IReadOnlyList<VerificationResult> results,
        IReadOnlyList<VerificationResult> landings,
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths)
    {
        var anyCandidate = false;
        for (var i = 0; i < results.Count; i++)
        {
            var r = results[i];
            if (r.Claim == ModuleVcClaim.None && (
                VerifyEntryNaming.IsValueJudgement(r.EntryName)
                || (r.State != VerificationState.Verified && r.Message is not null && r.ThrownValidation is { OwnerName.Length: > 0 })))
            {
                anyCandidate = true;
                break;
            }
        }
        if (!anyCandidate)
            yield break;

        var paths = modulePaths.ToList();
        foreach (var result in results)
        {
            if (result.Claim == ModuleVcClaim.None
                && VerifyEntryNaming.IsValueJudgement(result.EntryName))
            {
                if (ValueJudgementFailure(result, landings, modules, paths) is { } judged)
                    yield return (judged, result);
                continue;
            }
            if (result.Claim != ModuleVcClaim.None
                || result.State == VerificationState.Verified
                || result.Message is null
                || result.ThrownValidation is not { OwnerName: { Length: > 0 } alias })
                continue;
            var file = paths.IndexOf(result.SourceFile);
            if (file < 0)
                continue;
            var module = modules[file];
            var target = result.TargetFunction;
            var row = new SourceLocation(result.Line, result.Column);
            var hir = HirBinder.Bind(module, modules);
            if (hir.DeclarationsOf<BoundTypeAliasDecl>()
                .Any(a => string.Equals($"{hir.Name}.{a.Name}", target, StringComparison.Ordinal)))
            {
                // An alias's own row: its input is the value that lands.
                yield return (new ModuleDiagnostic(module.Name, new CompilerDiagnostic(
                    DiagnosticCodes.SureLandingFailure,
                    $"`{result.EntryName}` lands a value that is not a valid {alias}: {result.Message}. "
                    + "The value fails on every path, so a declared rejection does not make it valid.",
                    DiagnosticSeverity.Error, row)), result);
                continue;
            }
            if (RowInputAt(hir, target, row, alias) is { } input)
            {
                // A tag that hides the parameter hides the input and the message that quotes its value.
                var passed = input.Hidden ? "an input" : $"`{AstShape.Format(input.Value)}`";
                var why = input.Hidden ? "" : $": {result.Message}";
                yield return (new ModuleDiagnostic(module.Name, new CompilerDiagnostic(
                    DiagnosticCodes.SureLandingFailure,
                    $"`{result.EntryName}` passes {passed} as `{input.Parameter}`, "
                    + $"which is not a valid {alias}{why}. The row's own input fails on every run, "
                    + $"before the {input.Subject} does anything.",
                    DiagnosticSeverity.Error, input.Value.Location)
                {
                    Help = $"give the row an input the checks of {alias} accept.",
                }), result);
                continue;
            }
            var proved = landings
                .Where(r => r.Claim == ModuleVcClaim.AliasLanding
                    && string.Equals(r.TargetFunction, target, StringComparison.Ordinal)
                    && r.EntryName.Contains($".{alias}.", StringComparison.Ordinal))
                .ToList();
            if (proved.Count == 0 || proved.Any(r => r.State != VerificationState.Verified))
                continue;
            yield return (new ModuleDiagnostic(module.Name, new CompilerDiagnostic(
                DiagnosticCodes.LandingSoundnessAlarm,
                $"`{result.EntryName}` threw at a landing the gate proved valid: {result.Message}. "
                + "The proof and the run disagree; report it as a soundness defect of the landing gate.",
                DiagnosticSeverity.Error, row)), result);
        }
    }

    private static ModuleDiagnostic? ValueJudgementFailure(
        VerificationResult result, IReadOnlyList<VerificationResult> landings,
        IReadOnlyList<ParsedModule> modules, List<string> paths)
    {
        if (result.State == VerificationState.Verified)
            return null;
        var file = paths.IndexOf(result.SourceFile);
        if (file < 0)
            return null;
        var module = modules[file];
        var owner = result.TargetFunction.StartsWith(module.Name + ".", StringComparison.Ordinal)
            ? result.TargetFunction[(module.Name.Length + 1)..]
            : result.TargetFunction;
        var isSeed = result.EntryName.StartsWith(VerifyEntryNaming.SeedEntryPrefix, StringComparison.Ordinal);
        var what = isSeed
            ? "the `init { … }` seed"
            : $"example `{result.EntryName[(VerifyEntryNaming.ExampleEntryPrefix.Length + owner.Length + 1)..]}`";
        var at = new SourceLocation(result.Line, result.Column);
        var message = result.Message ?? "";
        var bound = HirBinder.Bind([module, .. modules.Where(other => !ReferenceEquals(other, module))]);
        // The row that shows this result hides its message by the same rule.
        var hidden = DocDiagnosticRedaction.ForBoundModules(bound)
            .ProtectsResult(module.Name, at, message, null, null, generated: true);
        if (result.ThrownValidation is { OwnerName: { Length: > 0 } type })
        {
            if (isSeed && GateFailed(landings, result.TargetFunction, type, bound[0], owner))
                return null;
            return new ModuleDiagnostic(module.Name, new CompilerDiagnostic(
                DiagnosticCodes.SureLandingFailure,
                $"{what} {(type == owner ? "is not a valid" : "holds no valid")} {type}"
                + (hidden ? "" : $": {WhyNotValid(message, type, bound)}")
                + ". The build read it, and it fails on every read, so a declared rejection does not make it valid.",
                DiagnosticSeverity.Error, at)
            {
                Help = $"build a {type} its checks accept.",
            });
        }
        return new ModuleDiagnostic(module.Name, new CompilerDiagnostic(
            DiagnosticCodes.UnprovenLanding,
            $"{what} could not be evaluated when the build ran" + (hidden ? "." : $": {message}"),
            DiagnosticSeverity.Error, at)
        {
            Help = $"build the {owner} from values the build can read, such as constants and calls that do not throw.",
        });
    }

    /// <summary>Whether the gate already reports the value of <paramref name="type"/> that failed in the seed of
    /// <paramref name="owner"/>. The run does not say which value failed, and it can be in a function the seed calls. So
    /// the gate must find one in the seed that fails a check, and leave no other of the type open.</summary>
    private static bool GateFailed(
        IReadOnlyList<VerificationResult> landings, string target, string type, BoundModule module, string owner)
    {
        if (module.DeclarationsOf<BoundRecordDecl>().FirstOrDefault(record => record.Name == owner)
                ?.Transitions?.InitRecord is not { Length: > 0 } seed
            || seed[^1].End is not { } end)
            return false;
        var start = seed[0].Location;
        var unproven = landings.Where(landing => landing.Claim == ModuleVcClaim.AliasLanding
            && landing.State != VerificationState.Verified
            && landing.EntryName.Contains($".{type}.", StringComparison.Ordinal)).ToList();
        return unproven.All(landing => landing.State == VerificationState.Failed)
            && unproven.Any(landing => string.Equals(landing.TargetFunction, target, StringComparison.Ordinal)
                && (landing.Line, landing.Column).CompareTo((start.Line, start.Column)) >= 0
                && (landing.Line, landing.Column).CompareTo((end.Line, end.Column)) <= 0);
    }

    private static string WhyNotValid(string thrown, string type, IReadOnlyList<BoundModule> bound)
    {
        var prefix = $"Not a valid {type}";
        if (!thrown.StartsWith(prefix, StringComparison.Ordinal))
            return thrown;
        var said = thrown[prefix.Length..].TrimEnd('.');
        if (said.StartsWith(": ", StringComparison.Ordinal) && said.Length > 2)
            return said[2..];
        var named = bound
            .SelectMany(m => m.DeclarationsOf<BoundRecordDecl>())
            .Where(record => record.Name == type)
            .Select(record => record.Checks)
            .Distinct()
            .ToList();
        if (named.Count != 1 || named[0].Length != 1)
            return $"it fails one of {type}'s checks";
        var check = named[0][0];
        var rejection = RejectionForms.Spelling(check, type);
        return $"it fails `{AstShape.Format(check.Condition)}`"
            + (rejection is null ? "" : $" ({rejection})");
    }

    /// <summary>The input of the row at <paramref name="row"/> that the run could not land as <paramref name="alias"/>:
    /// a function row's argument, or an argument of a transition row's call. Null when no such input is the one that
    /// failed, so a constant input stays with the analyzer and a row with two such inputs names none.</summary>
    private static (BoundExpr Value, string Parameter, bool Hidden, string Subject)? RowInputAt(
        BoundModule hir, string target, SourceLocation row, string alias)
    {
        bool At(BoundVerifyRow candidate) => candidate.Location.Line == row.Line && candidate.Location.Column == row.Column;
        var passed = new List<(BoundExpr Value, BoundParameter Parameter)>();
        var subject = "function";
        if (hir.DeclarationsOf<BoundFunctionDecl>().FirstOrDefault(f => string.Equals($"{hir.Name}.{f.Name}", target, StringComparison.Ordinal))
            is { } function)
        {
            if (function.Verify.SelectMany(block => block.Rows).FirstOrDefault(At) is not { } bound)
                return null;
            foreach (var input in bound.Inputs)
                if (input.Slot is { Kind: BoundRowSlotKind.Parameter } slot
                    && function.Parameters.FirstOrDefault(parameter => parameter.Name == slot.Name) is { } parameter)
                    passed.Add((input.Value, parameter));
        }
        else if (hir.Declarations.Select(declaration => declaration switch
                 {
                     BoundRecordDecl { Transitions: { } t } record when $"{hir.Name}.{record.Name}" == target => t,
                     BoundUnionDecl { Transitions: { } t } union when $"{hir.Name}.{union.Name}" == target => t,
                     _ => null,
                 }).FirstOrDefault(t => t is not null) is { } transitions)
        {
            if (transitions.Verify.SelectMany(block => block.Rows).FirstOrDefault(At) is not { } bound
                || bound.Inputs.Length == 0
                || HirBinder.Unwrap(bound.Inputs[0].Value) is not BoundCall call)
                return null;
            subject = "transition";
            for (var i = 0; i < call.Arguments.Length; i++)
                if (transitions.ParameterPassedBy(bound, i) is { } parameter)
                    passed.Add((call.Arguments[i], parameter));
        }
        var judge = Trulic.Compiler.CoreIr.Evaluation.CoreJudge.For(hir.Analysis);
        var failing = passed
            .Where(p => string.Equals(
                (p.Parameter.Type.Type?.Name.Head ?? p.Parameter.Type.WrittenType.Head).Split('.')[^1], alias, StringComparison.Ordinal))
            .Select(p => (Value: HirBinder.Unwrap(p.Value) is BoundFieldInit { IsMapEntry: false } named ? named.Value : p.Value, p.Parameter))
            .Where(p => !judge.TryConstant(p.Value, hir, out _))
            .ToList();
        if (failing.Count != 1)
            return null;
        var (value, found) = failing[0];
        var redacting = hir.Analysis.RedactingTags;
        var hidden = found.Tags.Any(tag => redacting.Contains(tag.Site))
            || TaintAnalyzer.ProtectedResults.FlowInto(hir)(value);
        return (value, found.Name, hidden, subject);
    }

    internal static Dictionary<string, VerificationResult> BuildVerifiedProofIndex(
        IReadOnlyList<VerificationResult> propertyResults)
    {
        var map = new Dictionary<string, VerificationResult>(StringComparer.Ordinal);
        foreach (var r in propertyResults)
        {
            if (!VerificationStatePolicy.IsProven(r)) continue;
            map[VerifyRun.ClaimKey(r.TargetFunction, r.EntryName)] = r;
        }
        return map;
    }

    internal static IReadOnlyDictionary<string, IReadOnlySet<Coverage.OutcomeKey>> OutcomesTakenByRows(
        IReadOnlyList<VerificationResult> results,
        IReadOnlyDictionary<string, IReadOnlyList<Trulic.Compiler.Lowering.EmittedBranchSite>> branchTables)
    {
        var taken = new Dictionary<string, HashSet<Coverage.OutcomeKey>>(StringComparer.Ordinal);
        foreach (var row in Coverage.RowOutcomes.Of(results, branchTables))
        {
            foreach (var (target, keys) in row.Taken)
            {
                if (!taken.TryGetValue(target, out var set))
                    taken[target] = set = new HashSet<Coverage.OutcomeKey>();
                set.UnionWith(keys);
            }
        }
        return taken.ToDictionary(kv => kv.Key, kv => (IReadOnlySet<Coverage.OutcomeKey>)kv.Value, StringComparer.Ordinal);
    }

    internal static IReadOnlyDictionary<string, IReadOnlySet<Coverage.OutcomeKey>> UntakenByTarget(
        IEnumerable<OutcomeObligationRule.Finding> findings) =>
        findings
            .Where(f => f.Key is not null)
            .GroupBy(f => f.Target, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlySet<Coverage.OutcomeKey>)g.Select(f => f.Key!.Value).ToHashSet(),
                StringComparer.Ordinal);

    private static HashSet<string> FunctionsWithFailedRows(IReadOnlyList<VerificationResult> rows)
    {
        var failed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.State == VerificationState.Failed
                && row.TargetFunction is { } target
                && VerificationStatePolicy.ClaimKindOf(row) == VerificationPolicy.ClaimKind.Verify)
            {
                failed.Add(target);
            }
        }
        return failed;
    }

    public static bool StoppedBeforeRunning(bool executionAsked, bool carriesVerifications, bool executed) =>
        executionAsked && carriesVerifications && !executed;

    private static bool HasErrors(
        IEnumerable<CompilerDiagnostic> diagnostics, Trulic.Compiler.Config.TrulicProjectConfig? config) =>
        VerificationPipeline.StopTheRun(diagnostics, config);

    private sealed class ObserverScope(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }
}

/// <summary>A source file of a run: its module when it parses, its lossless tree, and the diagnostics of the parse.</summary>
internal sealed record ParsedSource(
    string Path,
    SourceModule? Source,
    IReadOnlyList<CompilerDiagnostic> Diagnostics)
{
    public Trulic.Compiler.Syntax.Tree.SyntaxTree? Tree { get; init; }

    public ParsedModule? Module => Source?.Module;

    public static ParsedSource Parse(string path, string text)
    {
        var (source, diagnostics, tree) = SourceModule.TryParseWithTree(text, path);
        return new ParsedSource(path, source, diagnostics) { Tree = tree };
    }
}
