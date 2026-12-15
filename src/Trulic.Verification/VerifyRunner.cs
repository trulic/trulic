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
        Action<VerifiedProofQuery> verifiedProofQuerySink,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filePaths);
        ArgumentNullException.ThrowIfNull(verifiedProofQuerySink);

        return RunFilesCore(
            filePaths, cacheRoot: null, config, configDirectory, verifiedProofQuerySink, cancellationToken);
    }

    public static VerifyRun RunFiles(
        IReadOnlyList<string> filePaths,
        string? cacheRoot = null,
        Trulic.Compiler.Config.TrulicProjectConfig? config = null,
        string? configDirectory = null,
        CancellationToken cancellationToken = default)
        => RunFilesCore(filePaths, cacheRoot, config, configDirectory, verifiedProofQuerySink: null, cancellationToken);

    private static VerifyRun RunFilesCore(
        IReadOnlyList<string> filePaths,
        string? cacheRoot,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        string? configDirectory,
        Action<VerifiedProofQuery>? verifiedProofQuerySink,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filePaths);

        var sources = new List<ParsedSource>(filePaths.Count);
        foreach (var path in filePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sources.Add(ParsedSource.Parse(path, File.ReadAllText(path)));
        }
        return RunParsedCore(sources, cacheRoot, config, configDirectory, verifiedProofQuerySink, cancellationToken);
    }

    internal static VerifyRun RunParsed(
        IReadOnlyList<ParsedSource> sources,
        string? cacheRoot,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        string? configDirectory,
        Action<VerifiedProofQuery>? verifiedProofQuerySink,
        CancellationToken cancellationToken,
        bool execute = true,
        ProjectBoundaries? projects = null,
        IReadOnlyList<string>? claimedSubdirectories = null)
    {
        ArgumentNullException.ThrowIfNull(sources);
        return RunParsedCore(
            sources, cacheRoot,
            config, configDirectory, verifiedProofQuerySink, cancellationToken, execute, projects, claimedSubdirectories);
    }

    private static VerifyRun RunParsedCore(
        IReadOnlyList<ParsedSource> sources,
        string? cacheRoot,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        string? configDirectory,
        Action<VerifiedProofQuery>? verifiedProofQuerySink,
        CancellationToken cancellationToken,
        bool execute = true,
        ProjectBoundaries? projects = null,
        IReadOnlyList<string>? claimedSubdirectories = null)
    {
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
        IReadOnlyDictionary<string, IReadOnlySet<Coverage.OutcomeKey>> untakenOutcomes =
            new Dictionary<string, IReadOnlySet<Coverage.OutcomeKey>>();
        IReadOnlyList<RowSuggestion.Suggested> suggestedRows = [];

        var executed = false;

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
                BranchTables = branchTables,
                SkippedClaims = referenceModules.Count == 0 ? skippedClaims : [.. skippedClaims.Where(c => IsOwnResult(c.SourceFile))],
                Analysis = analysisResult,
                ClaimOutcomes = claimOutcomes,
                DeadOutcomes = deadOutcomes,
                UntakenOutcomes = untakenOutcomes,
                SuggestedRows = suggestedRows,
            };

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
            var analysis = SemanticAnalyzer.Analyze(parsedModules, config, absolutePaths, configDirectory, projects);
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
        if (HasErrors(diagnostics, config) || !execute) return MakeRun(Array.Empty<VerificationResult>());

        // Only the project's own rows, claims and landings run; its references are verified by their own compile.
        var referencePaths = new HashSet<string>(
            modulePaths.Where((path, i) => referenceModules.Contains(parsedModules[i].Name)), StringComparer.Ordinal);
        IReadOnlySet<string>? ownModules = projects is null
            ? null
            : parsedModules.Select(m => m.Name).Where(name => !referenceModules.Contains(name)).ToHashSet(StringComparer.Ordinal);

        var references = VerificationPipeline.BuildReferences();
        var fragment = ExecutionStage.Run(
            parsedModules, modulePaths, config, references,
            entryFilter: referencePaths.Count == 0 ? null : entry => !referencePaths.Contains(entry.SourceFile),
            cancellationToken,
            loadContextObserver: alc => LoadContextObserver.Value?.Invoke(alc));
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
            return MakeRun(Array.Empty<VerificationResult>());
        executed = true;

        IReadOnlyList<VerificationResult> results = fragment.Results;

        var maxParallelSmt = SmtParallelism.Resolve(config?.Verify?.MaxParallelSmt);
        var deadOutput = DeadOutcomeRule.Run(
            parsedModules, OutcomesTakenByRows(results, branchTables), maxParallelSmt,
            cancellationToken: cancellationToken, limitToModules: ownModules);
        results = results.Concat(DeadOutcomeRule.ResourceResults(deadOutput, parsedModules, modulePaths)).ToArray();
        deadOutcomes = deadOutput.Dead;
        AddAttributedDiagnostics(deadOutput.Findings.Select(f =>
            new ModuleDiagnostic(parsedModules[f.ModuleIndex].Name, f.Diagnostic)));

        var targetHashes = LogicHasher.ComputeTargetHashes(parsedModules);
        var cache = cacheRoot is not null && verifiedProofQuerySink is null ? ProofCache.ForRoot(cacheRoot) : null;
        var rowsFailed = FunctionsWithFailedRows(results);
        var propertyOutput = verifiedProofQuerySink is null
            ? ProofConjectureDispatcher.Run(
                parsedModules, modulePaths, cache, targetHashes,
                limitToModules: ownModules,
                collectProofEvidence: config?.Verify?.CollectProofEvidence ?? false,
                maxParallelSmt: maxParallelSmt,
                cancellationToken: cancellationToken,
                skipTargets: rowsFailed)
            : ProofConjectureDispatcher.RunWithProofQueries(
                parsedModules, modulePaths, cache, targetHashes,
                collectProofEvidence: config?.Verify?.CollectProofEvidence ?? false,
                verifiedProofQuerySink,
                maxParallelSmt,
                skipTargets: rowsFailed,
                limitToModules: ownModules,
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

        var outcomeCoverage = Coverage.TrulicCoverage.Compute(MakeRun(results));
        var callerContext = cacheRoot is null ? null : CallerContext.ForRoot(cacheRoot);
        callerContext?.Update(parsedModules, outcomeCoverage);
        var obligation = OutcomeObligationRule.Check(
            parsedModules, outcomeCoverage, suggest: true, cancellationToken: cancellationToken, config: config, callerContext: callerContext);
        AddAttributedDiagnostics(obligation.Select(f =>
            new ModuleDiagnostic(parsedModules[f.ModuleIndex].Name, f.Diagnostic)));
        untakenOutcomes = UntakenByTarget(obligation);
        suggestedRows = [.. obligation.Where(f => f.Row is not null && !referenceModules.Contains(parsedModules[f.Row.ModuleIndex].Name)).Select(f => f.Row!)];

        var verifiedProofs = BuildVerifiedProofIndex(propertyOutput.Results);
        var witnessedVariants = RejectionWitnessIndex.Build(parsedModules, results);
        var landingCache = cache is not null ? new LandingProofCache(cache, targetHashes) : null;
        var moduleVcOutput = ModuleVcGenerator.Run(
            parsedModules, modulePaths, verifiedProofs,
            limitToModules: ownModules,
            witnessedVariants: witnessedVariants,
            maxParallelSmt: maxParallelSmt,
            cancellationToken: cancellationToken,
            landingCache: landingCache);
        cache?.Flush();
        AddAttributedDiagnostics(AttributeLandingDiagnostics(
            moduleVcOutput, parsedModules, modulePaths));
        AddAttributedDiagnostics(LandingRunFailures(
            results, moduleVcOutput, parsedModules, modulePaths));
        if (moduleVcOutput.Results.Count > 0)
        {
            var merged = new List<VerificationResult>(results.Count + moduleVcOutput.Results.Count);
            merged.AddRange(results);
            merged.AddRange(moduleVcOutput.Results);
            results = merged;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (cacheRoot is not null) callerContext?.Save(cacheRoot);
        return MakeRun(results);
    }

    private static void ValidateProjectCSharpBoundary(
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

        var enforceLibrary = config is { Layout: ProjectLayout.Library } && configDirectory is not null;
        var seenDiagKeys = new HashSet<(string Code, string? File, int Line, int Col, string Message)>();
        void EmitUnique(IEnumerable<CompilerDiagnostic> diags)
        {
            var fresh = new List<CompilerDiagnostic>();
            foreach (var d in diags)
            {
                if (seenDiagKeys.Add((d.Code, d.SourceFile, d.Location.Line, d.Location.Column, d.Message)))
                    fresh.Add(d);
            }
            if (fresh.Count > 0)
                addDiagnostics(null, fresh);
        }

        var defineSets = new List<IReadOnlyList<string>>();

        if (enforceLibrary && MsBuildLibraryInputs.TryEvaluateDirectory(configDirectory!, out var evaluations))
        {
            foreach (var eval in evaluations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                defineSets.Add(eval.DefineConstants);

                EmitUnique(LibraryBoundary.ValidateLibraryAnalyzers(eval.Analyzers, eval.NetCoreRoot, configDirectory));

                foreach (var attr in eval.DisallowedAssemblyAttributes)
                {
                    var display = TrulicSources.RelativeToRoot(configDirectory!, eval.CsprojPath) ?? eval.CsprojPath;
                    EmitUnique([LibraryBoundary.DisallowedSdkAttributeDiagnostic(eval.CsprojPath, display, attr)]);
                }

                var parseOptions = new CSharpParseOptions(LanguageVersion.CSharp15, preprocessorSymbols: eval.DefineConstants);
                var summaries = System.Collections.Immutable.ImmutableArray.CreateBuilder<CSharpFileSummary>();
                var canonicalSdkSet = new HashSet<string>(
                    eval.SdkFiles.Select(ProjectFolders.CanonicalOrParent), ProjectFolders.Comparer);

                foreach (var csPath in eval.CompileFiles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var canonical = ProjectFolders.CanonicalOrParent(csPath);
                    if (File.Exists(csPath))
                    {
                        var text = TryReadText(csPath) ?? string.Empty;
                        var tree = CSharpSyntaxTree.ParseText(text, parseOptions, csPath, cancellationToken: cancellationToken);
                        summaries.Add(LibraryBoundary.Summarize(tree, cancellationToken));
                    }
                    else if (!canonicalSdkSet.Contains(canonical)
                        && !declaredImpls.ContainsKey(canonical)
                        && (unparsedHeaderImpls is null || !unparsedHeaderImpls.Contains(canonical)))
                    {
                        var display = TrulicSources.RelativeToRoot(configDirectory!, csPath) ?? csPath;
                        EmitUnique([LibraryBoundary.UndeclaredHostSourceDiagnostic(csPath, display)]);
                    }
                }

                foreach (var sdkPath in eval.SdkFiles)
                {
                    if (!File.Exists(sdkPath))
                        continue;
                    var canonicalSdk = ProjectFolders.CanonicalOrParent(sdkPath);
                    if (eval.CompileFiles.Any(c => ProjectFolders.SamePath(ProjectFolders.CanonicalOrParent(c), canonicalSdk)))
                        continue;
                    var text = TryReadText(sdkPath) ?? string.Empty;
                    var tree = CSharpSyntaxTree.ParseText(text, parseOptions, sdkPath, cancellationToken: cancellationToken);
                    summaries.Add(LibraryBoundary.Summarize(tree, cancellationToken));
                }

                EmitUnique(LibraryBoundary.ValidateInputs(
                    new CSharpInputSnapshot(summaries.ToImmutable()),
                    enforceLibraryBoundary: true,
                    eval.SdkFiles,
                    eval.IntermediateOutputDir,
                    declaredImpls,
                    unparsedHeaderImpls,
                    analyzers: null,
                    eval.NetCoreRoot,
                    configDirectory));
            }
        }
        else if (enforceLibrary)
        {
            foreach (var csPath in TrulicSources.ScanCSharpFiles(configDirectory!, config!.Exclude, claimedSubdirectories))
            {
                var canonical = ProjectFolders.CanonicalOrParent(csPath);
                if (declaredImpls.ContainsKey(canonical))
                    continue;
                if (unparsedHeaderImpls is not null && unparsedHeaderImpls.Contains(canonical))
                    continue;
                var display = TrulicSources.RelativeToRoot(configDirectory!, csPath) ?? csPath;
                EmitUnique([LibraryBoundary.UndeclaredHostSourceDiagnostic(csPath, display)]);
            }
        }

        // Validate declared extern impl files even when execute == false, in-host layout, or under extra DefineConstants.
        if (declaredImpls.Count > 0)
        {
            if (defineSets.Count == 0)
                defineSets.Add(Array.Empty<string>());

            foreach (var (canonicalImpl, targets) in declaredImpls)
            {
                if (!File.Exists(canonicalImpl))
                    continue;
                var text = TryReadText(canonicalImpl);
                if (text is null)
                    continue;
                foreach (var symbols in defineSets)
                {
                    var parseOptions = new CSharpParseOptions(LanguageVersion.CSharp15, preprocessorSymbols: symbols);
                    var tree = CSharpSyntaxTree.ParseText(text, parseOptions, canonicalImpl, cancellationToken: cancellationToken);
                    EmitUnique(LibraryBoundary.ValidateExternImplTree(tree, targets, cancellationToken));
                }
            }
        }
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
        ReferenceAnalysis.Failures(
            projects,
            sources.Select(s => (s.Path, s.Module, s.Diagnostics)),
            (modules, paths) =>
            {
                VerificationPipeline.CollectExternImplSources(modules, paths, out var implDiagnostics, out _);
                return implDiagnostics.Select(d => (d.SourceFile, (CompilerDiagnostic)d));
            },
            cancellationToken);

    internal static IEnumerable<ModuleDiagnostic> AttributeLandingDiagnostics(
        ModuleVcGenerator.Output output,
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths)
    {
        var rows = output.Results
            .Where(r => r.Claim == ModuleVcClaim.AliasLanding && r.State != VerificationState.Verified)
            .ToList();
        var arrows = output.Results
            .Where(r => r.Claim == ModuleVcClaim.InvariantPreservation && r.State != VerificationState.Verified)
            .ToList();
        foreach (var diagnostic in output.Diagnostics)
        {
            string? module = null;
            if (diagnostic.Code is DiagnosticCodes.UnprovenLanding or DiagnosticCodes.SureLandingFailure)
            {
                var at = rows.FindIndex(r =>
                    r.Line == diagnostic.Location.Line && r.Column == diagnostic.Location.Column);
                if (at >= 0)
                {
                    var file = modulePaths.ToList().IndexOf(rows[at].SourceFile);
                    module = file >= 0 ? modules[file].Name : null;
                    rows.RemoveAt(at);
                }
                else if (diagnostic.Code == DiagnosticCodes.UnprovenLanding)
                {
                    var arrow = arrows.FindIndex(r =>
                        string.Equals(r.Message, diagnostic.Message, StringComparison.Ordinal)
                        && string.Equals(r.Help, diagnostic.Help, StringComparison.Ordinal));
                    if (arrow >= 0)
                    {
                        var file = modulePaths.ToList().IndexOf(arrows[arrow].SourceFile);
                        module = file >= 0 ? modules[file].Name : null;
                        arrows.RemoveAt(arrow);
                    }
                }
            }
            yield return new ModuleDiagnostic(module, diagnostic);
        }
    }

    internal static IEnumerable<ModuleDiagnostic> LandingRunFailures(
        IReadOnlyList<VerificationResult> results,
        ModuleVcGenerator.Output output,
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths) =>
        LandingRunFailures(results, output.Results, modules, modulePaths);

    internal static IEnumerable<ModuleDiagnostic> LandingRunFailures(
        IReadOnlyList<VerificationResult> results,
        IReadOnlyList<VerificationResult> landings,
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths)
    {
        var paths = modulePaths.ToList();
        foreach (var result in results)
        {
            if (result.Claim == ModuleVcClaim.None
                && VerifyEntryNaming.IsValueJudgement(result.EntryName))
            {
                if (ValueJudgementFailure(result, modules, paths) is { } judged)
                    yield return judged;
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
                yield return new ModuleDiagnostic(module.Name, new CompilerDiagnostic(
                    DiagnosticCodes.SureLandingFailure,
                    $"`{result.EntryName}` lands a value that is not a valid {alias}: {result.Message}. "
                    + "The value fails on every path, so a declared rejection does not make it valid.",
                    DiagnosticSeverity.Error, row));
                continue;
            }
            if (RowInputAt(hir, target, row, alias) is { } input)
            {
                yield return new ModuleDiagnostic(module.Name, new CompilerDiagnostic(
                    DiagnosticCodes.SureLandingFailure,
                    $"`{result.EntryName}` passes `{AstShape.Format(input.Value)}` as `{input.Parameter}`, "
                    + $"which is not a valid {alias}: {result.Message}. The row's own input fails on every run, "
                    + "before the function does anything.",
                    DiagnosticSeverity.Error, input.Value.Location)
                {
                    Help = $"give the row an input the checks of {alias} accept.",
                });
                continue;
            }
            var proved = landings
                .Where(r => r.Claim == ModuleVcClaim.AliasLanding
                    && string.Equals(r.TargetFunction, target, StringComparison.Ordinal)
                    && r.EntryName.Contains($".{alias}.", StringComparison.Ordinal))
                .ToList();
            if (proved.Count == 0 || proved.Any(r => r.State != VerificationState.Verified))
                continue;
            yield return new ModuleDiagnostic(module.Name, new CompilerDiagnostic(
                DiagnosticCodes.LandingSoundnessAlarm,
                $"`{result.EntryName}` threw at a landing the gate proved valid: {result.Message}. "
                + "The proof and the run disagree; report it as a soundness defect of the landing gate.",
                DiagnosticSeverity.Error, row));
        }
    }

    private static ModuleDiagnostic? ValueJudgementFailure(
        VerificationResult result, IReadOnlyList<ParsedModule> modules, List<string> paths)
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
        var what = result.EntryName.StartsWith(VerifyEntryNaming.SeedEntryPrefix, StringComparison.Ordinal)
            ? "the `init { … }` seed"
            : $"example `{result.EntryName[(VerifyEntryNaming.ExampleEntryPrefix.Length + owner.Length + 1)..]}`";
        var at = new SourceLocation(result.Line, result.Column);
        var message = result.Message ?? "";
        if (result.ThrownValidation is { OwnerName: { Length: > 0 } type })
        {
            return new ModuleDiagnostic(module.Name, new CompilerDiagnostic(
                DiagnosticCodes.SureLandingFailure,
                $"{what} is not a valid {type}: {WhyNotValid(message, type, module, modules)}. The build read it, "
                + "and it fails on every read, so a declared rejection does not make it valid.",
                DiagnosticSeverity.Error, at)
            {
                Help = $"build a {type} its checks accept.",
            });
        }
        return new ModuleDiagnostic(module.Name, new CompilerDiagnostic(
            DiagnosticCodes.UnprovenLanding,
            $"{what} could not be evaluated when the build ran: {message}",
            DiagnosticSeverity.Error, at)
        {
            Help = $"build the {owner} from values the build can read, such as constants and calls that do not throw.",
        });
    }

    private static string WhyNotValid(string thrown, string type, ParsedModule module, IReadOnlyList<ParsedModule> modules)
    {
        var prefix = $"Not a valid {type}";
        if (!thrown.StartsWith(prefix, StringComparison.Ordinal))
            return thrown;
        var said = thrown[prefix.Length..].TrimEnd('.');
        if (said.StartsWith(": ", StringComparison.Ordinal) && said.Length > 2)
            return said[2..];
        var bound = HirBinder.Bind([module, .. modules.Where(other => !ReferenceEquals(other, module))]);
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

    private static (BoundExpr Value, string Parameter)? RowInputAt(
        BoundModule hir, string target, SourceLocation row, string alias)
    {
        var function = hir.DeclarationsOf<BoundFunctionDecl>()
            .FirstOrDefault(f => string.Equals($"{hir.Name}.{f.Name}", target, StringComparison.Ordinal));
        var bound = function?.Verify
            .SelectMany(block => block.Rows)
            .FirstOrDefault(a => a.Location.Line == row.Line && a.Location.Column == row.Column);
        if (bound is null)
            return null;
        var judge = Trulic.Compiler.CoreIr.Evaluation.CoreJudge.For(hir.Analysis);
        foreach (var input in bound.Inputs.OrderBy(input => input.Slot is null ? int.MaxValue : bound.Slots.IndexOf(input.Slot)))
        {
            if (input.Slot is not { Kind: BoundRowSlotKind.Parameter } slot)
                continue;
            var slotName = slot.Type?.Name.Head.Split('.')[^1] ?? slot.Declared?.Head.Split('.')[^1];
            if (!string.Equals(slotName, alias, StringComparison.Ordinal))
                continue;
            var value = HirBinder.Unwrap(input.Value) is BoundFieldInit { IsMapEntry: false } named
                ? named.Value
                : input.Value;
            if (judge.TryConstant(value, hir, out _))
                continue;
            return (value, slot.Name);
        }
        return null;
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
