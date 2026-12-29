using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Runtime.Internal.Verification;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Verification.Internal;

internal sealed class ExecutionStage : IDisposable
{
    private Assembly? _assembly;
    private AssemblyLoadContext? _loadContext;
    private int _disposed;

    internal ExecutionStage(Assembly assembly, AssemblyLoadContext loadContext)
    {
        _assembly = assembly;
        _loadContext = loadContext;
    }

    internal sealed record LoadResult(
        ExecutionStage? Stage,
        IReadOnlyList<CompilerDiagnostic> Diagnostics,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> BranchTables,
        IReadOnlySet<string> ImplFiles,
        IReadOnlyDictionary<string, string>? ImplStamps = null,
        IReadOnlyList<(string Path, string Text)>? ImplTexts = null);

    internal sealed record RunFragment(
        IReadOnlyList<CompilerDiagnostic> Diagnostics,
        IReadOnlyList<VerificationResult> Results,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> BranchTables,
        bool Executed,
        IReadOnlyList<(string Path, string Text)>? ImplTexts = null,
        IReadOnlyDictionary<string, string>? ImplStamps = null);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Ownership of the stage transfers to the caller via the returned LoadResult; the caller unloads the ALC by disposing it.")]
    public static LoadResult Load(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        MetadataReference[] references,
        CancellationToken cancellationToken,
        Trulic.Compiler.Analysis.ModuleAnalysisSet? precomputedAnalyses = null)
    {
        var sources = VerificationPipeline.EmitAll(modules, modulePaths, config, out var branchTables, precomputedAnalyses);
        return LoadEmitted(sources, branchTables, modules, modulePaths, references, cancellationToken);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Ownership of the stage transfers to the caller via the returned LoadResult; the caller unloads the ALC by disposing it.")]
    public static LoadResult LoadEmitted(
        List<(string HintName, string SourceText)> sources,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables,
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        MetadataReference[] references,
        CancellationToken cancellationToken,
        bool concurrentBuild = true)
    {
        var diagnostics = new List<CompilerDiagnostic>();
        var implSources = VerificationPipeline.CollectExternImplSources(
            modules, modulePaths, out var implDiagnostics, out var implHintNames, out var implStamps);
        sources.AddRange(implSources);
        diagnostics.AddRange(implDiagnostics);
        if (VerificationPipeline.HasErrors(diagnostics))
            return new LoadResult(null, diagnostics, branchTables, implHintNames, implStamps);

        var implTargets = implHintNames.Count > 0
            ? ExternImplPaths.CollectDeclaredTargets(modules, modulePaths)
            : null;
        var (assembly, loadContext, compileDiagnostics) = VerificationPipeline.CompileInMemory(
            sources, references, cancellationToken, implHintNames, concurrentBuild, implTargets);
        diagnostics.AddRange(compileDiagnostics);
        if (assembly is null || loadContext is null || VerificationPipeline.HasErrors(diagnostics))
        {
            loadContext?.Unload();
            return new LoadResult(null, diagnostics, branchTables, implHintNames, implStamps);
        }

        return new LoadResult(
            new ExecutionStage(assembly, loadContext), diagnostics, branchTables, implHintNames, implStamps, implSources);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Ownership of the stage transfers to the caller via the returned LoadResult; the caller unloads the ALC by disposing it.")]
    public static LoadResult LoadEmittedTrees(
        SyntaxTree[] syntaxTrees,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables,
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        MetadataReference[] references,
        CancellationToken cancellationToken,
        bool concurrentBuild = true)
    {
        var diagnostics = new List<CompilerDiagnostic>();
        var implSources = VerificationPipeline.CollectExternImplSources(
            modules, modulePaths, out var implDiagnostics, out var implHintNames, out var implStamps);
        diagnostics.AddRange(implDiagnostics);
        if (VerificationPipeline.HasErrors(diagnostics))
            return new LoadResult(null, diagnostics, branchTables, implHintNames, implStamps);

        SyntaxTree[] allTrees;
        if (implSources.Count == 0)
        {
            allTrees = syntaxTrees;
        }
        else
        {
            allTrees = new SyntaxTree[syntaxTrees.Length + implSources.Count];
            Array.Copy(syntaxTrees, allTrees, syntaxTrees.Length);
            for (var i = 0; i < implSources.Count; i++)
                allTrees[syntaxTrees.Length + i] = CSharpSyntaxTree.ParseText(
                    implSources[i].SourceText, path: implSources[i].HintName, cancellationToken: cancellationToken);
        }

        var implTargets = implHintNames.Count > 0
            ? ExternImplPaths.CollectDeclaredTargets(modules, modulePaths)
            : null;
        var (assembly, loadContext, compileDiagnostics) = VerificationPipeline.CompileTreesInMemory(
            allTrees, references, cancellationToken, implHintNames, concurrentBuild, implTargets);
        diagnostics.AddRange(compileDiagnostics);
        if (assembly is null || loadContext is null || VerificationPipeline.HasErrors(diagnostics))
        {
            loadContext?.Unload();
            return new LoadResult(null, diagnostics, branchTables, implHintNames, implStamps);
        }

        return new LoadResult(
            new ExecutionStage(assembly, loadContext), diagnostics, branchTables, implHintNames, implStamps, implSources);
    }

    internal static (byte[]? PeBytes, IReadOnlyList<CompilerDiagnostic> Diagnostics) CompileEmittedTreesToPe(
        SyntaxTree[] syntaxTrees,
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        MetadataReference[] references,
        CancellationToken cancellationToken,
        bool concurrentBuild = false)
    {
        var diagnostics = new List<CompilerDiagnostic>();
        var implSources = VerificationPipeline.CollectExternImplSources(
            modules, modulePaths, out var implDiagnostics, out var implHintNames, out _);
        diagnostics.AddRange(implDiagnostics);
        if (VerificationPipeline.HasErrors(diagnostics))
            return (null, diagnostics);

        SyntaxTree[] allTrees;
        SyntaxTree[] implTrees;
        if (implSources.Count == 0)
        {
            allTrees = syntaxTrees;
            implTrees = Array.Empty<SyntaxTree>();
        }
        else
        {
            allTrees = new SyntaxTree[syntaxTrees.Length + implSources.Count];
            implTrees = new SyntaxTree[implSources.Count];
            Array.Copy(syntaxTrees, allTrees, syntaxTrees.Length);
            for (var i = 0; i < implSources.Count; i++)
            {
                var tree = CSharpSyntaxTree.ParseText(
                    implSources[i].SourceText, path: implSources[i].HintName, cancellationToken: cancellationToken);
                implTrees[i] = tree;
                allTrees[syntaxTrees.Length + i] = tree;
            }
        }

        var compilation = VerificationPipeline.CreateCompilation(allTrees, references);
        if (!concurrentBuild)
            compilation = compilation.WithOptions(compilation.Options.WithConcurrentBuild(false));
        if (implHintNames.Count > 0)
        {
            diagnostics.AddRange(VerificationPipeline.ValidateExternImplTrees(implTrees, modules, modulePaths, cancellationToken));
            diagnostics.AddRange(Purity.PurityGate.Analyze(compilation, implTrees, cancellationToken));
            if (VerificationPipeline.HasErrors(diagnostics))
                return (null, diagnostics);
        }

        using var ms = new System.IO.MemoryStream();
        VerificationWork.Current.Value?.Count("emit");
        var emitResult = compilation.Emit(ms, cancellationToken: cancellationToken);
        if (!emitResult.Success)
        {
            foreach (var d in emitResult.Diagnostics)
            {
                if (d.Severity != Microsoft.CodeAnalysis.DiagnosticSeverity.Error) continue;
                var span = d.Location.GetLineSpan();
                var path = string.IsNullOrEmpty(span.Path) ? "<unknown>" : span.Path;
                var line = span.StartLinePosition.Line + 1;
                var col = span.StartLinePosition.Character + 1;
                diagnostics.Add(new CompilerDiagnostic(
                    Code: Trulic.Compiler.Diagnostics.DiagnosticCodes.GeneratedCodeCompileFailure,
                    Message: $"Generated C# compilation failed in {path}({line},{col}): {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}",
                    Severity: Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error,
                    Location: new Trulic.Compiler.Syntax.SourceLocation(line, col))
                {
                    SourceFile = string.IsNullOrEmpty(span.Path) ? null : span.Path,
                });
            }
            return (null, diagnostics);
        }

        return (ms.ToArray(), diagnostics);
    }

    public static RunFragment Run(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        MetadataReference[] references,
        Func<VerifyEntry, bool>? entryFilter,
        CancellationToken cancellationToken,
        Action<AssemblyLoadContext>? loadContextObserver = null,
        bool recordCalls = true, Action<VerificationResult, CapturingRunContext>? observe = null,
        Trulic.Compiler.Analysis.ModuleAnalysisSet? precomputedAnalyses = null)
    {
        var load = Load(modules, modulePaths, config, references, cancellationToken, precomputedAnalyses);
        if (load.Stage is null)
        {
            return new RunFragment(
                load.Diagnostics, Array.Empty<VerificationResult>(), load.BranchTables, Executed: false);
        }

        IReadOnlyList<VerificationResult> results;
        try
        {
            loadContextObserver?.Invoke(load.Stage.LoadContext);
            results = load.Stage.ExecuteSelected(entryFilter, cancellationToken, recordCalls, observe: observe);
        }
        finally
        {
            load.Stage.Dispose();
        }

        return new RunFragment(load.Diagnostics, results, load.BranchTables, Executed: true, load.ImplTexts, load.ImplStamps);
    }

    public AssemblyLoadContext LoadContext =>
        _loadContext ?? throw new ObjectDisposedException(nameof(ExecutionStage));

    public IReadOnlyList<VerifyEntry> DiscoverManifestEntries() =>
        ManifestLoader.DiscoverEntries(LoadedAssembly);

    public IReadOnlyList<VerificationResult> Execute(
        IReadOnlyList<VerifyEntry> entries, CancellationToken cancellationToken,
        bool recordCalls = true, bool captureTraceOnFailure = true)
    {
        _ = LoadedAssembly;
        return VerificationExecutor.Run(entries, recordCalls, captureTraceOnFailure, cancellationToken);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public IReadOnlyList<VerificationResult> ExecuteSelected(
        Func<VerifyEntry, bool>? entryFilter, CancellationToken cancellationToken,
        bool recordCalls = true, bool captureTraceOnFailure = true,
        Action<VerificationResult, CapturingRunContext>? observe = null)
    {
        IReadOnlyList<VerifyEntry> entries = ManifestLoader.DiscoverEntries(LoadedAssembly);
        if (entryFilter is not null)
            entries = entries.Where(entryFilter).ToList();
        return VerificationExecutor.Run(entries, recordCalls, captureTraceOnFailure, cancellationToken, observe);
    }

    internal MethodInfo? Function(string typeName, string name) =>
        LoadedAssembly.GetType(typeName)?.GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

    internal Type? EmittedType(string typeName) => LoadedAssembly.GetType(typeName);

    private Assembly LoadedAssembly =>
        _assembly ?? throw new ObjectDisposedException(nameof(ExecutionStage));

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _loadContext?.Unload();
        _loadContext = null;
        _assembly = null;
    }

    internal sealed class IncrementalVariantRunner
    {
        private readonly IReadOnlyList<ParsedModule> _baselineModules;
        private readonly int[] _mutableIndices;
        private readonly IReadOnlySet<string>? _manifestModuleNames;
        private readonly CodeGenPipeline.BaselineEmitState _emitState;
        private readonly Dictionary<string, (string SourceText, SyntaxTree Tree)> _baselineByHint;
        private readonly IReadOnlyList<SyntaxTree> _implTrees;
        private readonly List<CompilerDiagnostic> _implDiagnostics;
        private readonly IReadOnlySet<string> _implHintNames;
        private readonly CSharpCompilation _baseCompilation;
        private readonly byte[]? _precompiledOtherPe;

        private static bool KeepSource(string hintName, IReadOnlySet<string>? manifestModuleNames)
        {
            if (manifestModuleNames is null) return true;
            var suffix = $".{EmittedTypeNames.ManifestClass}.g.cs";
            if (!hintName.EndsWith(suffix, StringComparison.Ordinal)) return true;
            var moduleName = hintName[..^suffix.Length];
            return manifestModuleNames.Contains(moduleName);
        }

        // A row reads an example of another module from the manifest of the module that declares it.
        private static HashSet<string> WithExampleOwners(
            IReadOnlyList<ParsedModule> modules, IReadOnlySet<string> manifestModuleNames)
        {
            var syntaxes = new Dictionary<string, ModuleSyntax>(modules.Count, StringComparer.Ordinal);
            foreach (var module in modules)
                if (module.SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax)
                    syntaxes[module.Name] = syntax;
            var kept = new HashSet<string>(manifestModuleNames, StringComparer.Ordinal);
            var reached = new HashSet<string>(manifestModuleNames, StringComparer.Ordinal);
            var queue = new Queue<string>(manifestModuleNames);
            while (queue.Count > 0)
            {
                if (!syntaxes.TryGetValue(queue.Dequeue(), out var syntax))
                    continue;
                foreach (var import in syntax.Imports)
                {
                    if (import.ModulePath is not { } path || !syntaxes.TryGetValue(path, out var imported) || !reached.Add(path))
                        continue;
                    queue.Enqueue(path);
                    if (imported.Declarations.Any(d => d is RecordDeclarationSyntax { Examples.Count: > 0 }))
                        kept.Add(path);
                }
            }
            return kept;
        }

        public IncrementalVariantRunner(
            IReadOnlyList<ParsedModule> baselineModules,
            IReadOnlyList<string> baselinePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            CancellationToken cancellationToken,
            IReadOnlySet<string>? mutableModuleNames = null,
            IReadOnlySet<string>? manifestModuleNames = null)
        {
            _baselineModules = baselineModules;
            if (manifestModuleNames is not null)
                manifestModuleNames = WithExampleOwners(baselineModules, manifestModuleNames);
            _manifestModuleNames = manifestModuleNames;
            var effectiveReferences = references;
            var activeIndices = Enumerable.Range(0, baselineModules.Count).ToArray();

            if (mutableModuleNames is { Count: > 0 } && mutableModuleNames.Count < baselineModules.Count)
            {
                var indexByName = new Dictionary<string, int>(baselineModules.Count, StringComparer.Ordinal);
                for (var i = 0; i < baselineModules.Count; i++)
                    indexByName[baselineModules[i].Name] = i;

                // First try the minimal forward-import closure of mutableModuleNames standalone.
                var forwardSet = new HashSet<int>();
                var queue = new Queue<int>();
                foreach (var name in mutableModuleNames)
                {
                    if (indexByName.TryGetValue(name, out var idx) && forwardSet.Add(idx))
                        queue.Enqueue(idx);
                }
                while (queue.Count > 0)
                {
                    var cur = queue.Dequeue();
                    if (baselineModules[cur].SyntaxTree is not { } curTree
                        || ModuleSyntax.Of(curTree) is not { } curSyntax)
                        continue;
                    foreach (var imp in curSyntax.Imports)
                    {
                        if (imp.ModulePath is { } importPath
                            && indexByName.TryGetValue(importPath, out var depIdx) && forwardSet.Add(depIdx))
                            queue.Enqueue(depIdx);
                    }
                }

                if (forwardSet.Count > 0 && forwardSet.Count < baselineModules.Count)
                {
                    var activeCandidate = forwardSet.OrderBy(i => i).ToArray();
                    var activeMods = activeCandidate.Select(i => baselineModules[i]).ToList();
                    var activePths = activeCandidate.Select(i => baselinePaths[i]).ToList();
                    var candidateEmit = CodeGenPipeline.CreateBaselineEmitState(
                        activeMods, activePths, config, computeLogicHashes: false, omitInstrumentation: true);
                    var candidateImpl = VerificationPipeline.CollectExternImplSources(
                        activeMods, activePths, out var candidateImplDiags, out var candidateImplHints);
                    var keptCandidateSources = candidateEmit.BaselineSources
                        .Where(s => KeepSource(s.HintName, manifestModuleNames))
                        .ToList();

                    var candidateTrees = new SyntaxTree[keptCandidateSources.Count + candidateImpl.Count];
                    System.Threading.Tasks.Parallel.For(0, keptCandidateSources.Count, i =>
                    {
                        var (hint, text) = keptCandidateSources[i];
                        candidateTrees[i] = CSharpSyntaxTree.ParseText(text, path: hint, cancellationToken: cancellationToken);
                    });
                    for (var i = 0; i < candidateImpl.Count; i++)
                    {
                        var (hint, text) = candidateImpl[i];
                        candidateTrees[keptCandidateSources.Count + i] =
                            CSharpSyntaxTree.ParseText(text, path: hint, cancellationToken: cancellationToken);
                    }

                    // Skip emitting and compiling unrelated modules when the forward closure compiles self-contained.
                    var standaloneComp = VerificationPipeline.CreateCompilation(candidateTrees, references);
                    var standaloneOk = !VerificationPipeline.HasErrors(candidateImplDiags)
                        && !standaloneComp.GetDiagnostics(cancellationToken)
                            .Any(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
                    if (standaloneOk)
                    {
                        _mutableIndices = activeCandidate;
                        _emitState = candidateEmit;
                        _implHintNames = candidateImplHints;
                        _baselineByHint = new Dictionary<string, (string, SyntaxTree)>(
                            keptCandidateSources.Count, StringComparer.Ordinal);
                        for (var i = 0; i < keptCandidateSources.Count; i++)
                        {
                            var (hint, text) = keptCandidateSources[i];
                            _baselineByHint[hint] = (text, candidateTrees[i]);
                        }
                        var implList = new List<SyntaxTree>(candidateImpl.Count);
                        for (var i = 0; i < candidateImpl.Count; i++)
                            implList.Add(candidateTrees[keptCandidateSources.Count + i]);
                        _implTrees = implList;
                        _baseCompilation = standaloneComp.WithOptions(standaloneComp.Options.WithConcurrentBuild(false));
                        var standaloneDiags = new List<CompilerDiagnostic>(candidateImplDiags);
                        if (_implHintNames.Count > 0)
                        {
                            standaloneDiags.AddRange(VerificationPipeline.ValidateExternImplTrees(_implTrees, activeMods, activePths, cancellationToken));
                            standaloneDiags.AddRange(Purity.PurityGate.Analyze(_baseCompilation, _implTrees, cancellationToken));
                        }
                        _implDiagnostics = standaloneDiags;
                        return;
                    }

                    // Fallback: split into mutable (forward-closed + reverse importers) + precompiled frozen PE.
                    var mutable = new List<int>();
                    var frozen = new List<int>();
                    for (var i = 0; i < baselineModules.Count; i++)
                    {
                        if (forwardSet.Contains(i) || baselineModules[i].ImplPaths.Count > 0)
                            mutable.Add(i);
                        else
                            frozen.Add(i);
                    }

                    if (mutable.Count > 0 && frozen.Count > 0)
                    {
                        var mutableSet = mutable.Select(i => baselineModules[i].Name).ToHashSet(StringComparer.Ordinal);
                        bool expanded;
                        do
                        {
                            expanded = false;
                            for (var f = frozen.Count - 1; f >= 0; f--)
                            {
                                var idx = frozen[f];
                                if (baselineModules[idx].SyntaxTree is { } frozenTree
                                    && ModuleSyntax.Of(frozenTree) is { } frozenSyntax
                                    && frozenSyntax.Imports.Any(imp => imp.ModulePath is { } path && mutableSet.Contains(path)))
                                {
                                    mutableSet.Add(baselineModules[idx].Name);
                                    mutable.Add(idx);
                                    frozen.RemoveAt(f);
                                    expanded = true;
                                }
                            }
                        }
                        while (expanded);

                        if (frozen.Count > 0)
                        {
                            mutable.Sort();
                            frozen.Sort();
                            var fallbackActive = mutable.ToArray();
                            var frozenMods = frozen.Select(i => baselineModules[i]).ToList();
                            var frozenPaths = frozen.Select(i => baselinePaths[i]).ToList();
                            var frozenEmit = CodeGenPipeline.CreateBaselineEmitState(
                                frozenMods, frozenPaths, config, computeLogicHashes: false, omitInstrumentation: true);
                            var manifestSuffix = $".{EmittedTypeNames.ManifestClass}.g.cs";
                            var frozenDomainSources = frozenEmit.BaselineSources
                                .Where(s => !s.HintName.EndsWith(manifestSuffix, StringComparison.Ordinal))
                                .ToList();
                            var frozenTrees = new SyntaxTree[frozenDomainSources.Count];
                            System.Threading.Tasks.Parallel.For(0, frozenTrees.Length, i =>
                            {
                                var (hint, text) = frozenDomainSources[i];
                                frozenTrees[i] = CSharpSyntaxTree.ParseText(text, path: hint, cancellationToken: cancellationToken);
                            });
                            var frozenComp = VerificationPipeline.CreateCompilation(frozenTrees, references);
                            using var frozenMs = new System.IO.MemoryStream();
                            VerificationWork.Current.Value?.Count("emit");
                            if (frozenComp.Emit(frozenMs, cancellationToken: cancellationToken).Success)
                            {
                                _precompiledOtherPe = frozenMs.ToArray();
                                effectiveReferences = [.. references, MetadataReference.CreateFromImage(_precompiledOtherPe)];
                                activeIndices = fallbackActive;
                            }
                        }
                    }
                }
            }

            _mutableIndices = activeIndices;
            var activeModules = activeIndices.Select(i => baselineModules[i]).ToList();
            var activePaths = activeIndices.Select(i => baselinePaths[i]).ToList();

            _emitState = CodeGenPipeline.CreateBaselineEmitState(
                activeModules, activePaths, config, computeLogicHashes: false, omitInstrumentation: true);
            var implSources = VerificationPipeline.CollectExternImplSources(
                activeModules, activePaths, out var implDiagnostics, out _implHintNames);

            var keptBaselineSources = _emitState.BaselineSources
                .Where(s => KeepSource(s.HintName, manifestModuleNames))
                .ToList();
            _baselineByHint = new Dictionary<string, (string, SyntaxTree)>(
                keptBaselineSources.Count, StringComparer.Ordinal);
            var parsedBaseline = new SyntaxTree[keptBaselineSources.Count];
            System.Threading.Tasks.Parallel.For(0, parsedBaseline.Length, i =>
            {
                var (hint, text) = keptBaselineSources[i];
                parsedBaseline[i] = CSharpSyntaxTree.ParseText(text, path: hint, cancellationToken: cancellationToken);
            });
            var allTrees = new List<SyntaxTree>(keptBaselineSources.Count + implSources.Count);
            for (var i = 0; i < parsedBaseline.Length; i++)
            {
                var (hint, text) = keptBaselineSources[i];
                _baselineByHint[hint] = (text, parsedBaseline[i]);
                allTrees.Add(parsedBaseline[i]);
            }
            var implTrees = new List<SyntaxTree>(implSources.Count);
            foreach (var (hint, text) in implSources)
            {
                var tree = CSharpSyntaxTree.ParseText(text, path: hint, cancellationToken: cancellationToken);
                implTrees.Add(tree);
                allTrees.Add(tree);
            }
            _implTrees = implTrees;

            var baseCompilation = VerificationPipeline.CreateCompilation(allTrees, effectiveReferences);
            _baseCompilation = baseCompilation.WithOptions(baseCompilation.Options.WithConcurrentBuild(false));

            var combinedImplDiagnostics = new List<CompilerDiagnostic>(implDiagnostics);
            if (!VerificationPipeline.HasErrors(combinedImplDiagnostics) && _implHintNames.Count > 0)
            {
                combinedImplDiagnostics.AddRange(
                    VerificationPipeline.ValidateExternImplTrees(_implTrees, activeModules, activePaths, cancellationToken));
                combinedImplDiagnostics.AddRange(
                    Purity.PurityGate.Analyze(_baseCompilation, _implTrees, cancellationToken));
            }
            _implDiagnostics = combinedImplDiagnostics;
        }

        public RunFragment Run(
            IReadOnlyList<ParsedModule> modules,
            IReadOnlyList<string> modulePaths,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken,
            string? mutatedModuleName = null)
        {
            if (VerificationPipeline.HasErrors(_implDiagnostics))
            {
                return new RunFragment(
                    _implDiagnostics, Array.Empty<VerificationResult>(), _emitState.BaselineBranchTables, Executed: false);
            }

            var activeModules = new ParsedModule[_mutableIndices.Length];
            var activePaths = new string[_mutableIndices.Length];
            for (var k = 0; k < _mutableIndices.Length; k++)
            {
                var idx = _mutableIndices[k];
                var candidate = modules[idx];
                activeModules[k] = mutatedModuleName is not null
                    && !string.Equals(candidate.Name, mutatedModuleName, StringComparison.Ordinal)
                    && string.Equals(_baselineModules[idx].Name, candidate.Name, StringComparison.Ordinal)
                    ? _baselineModules[idx]
                    : candidate;
                activePaths[k] = modulePaths[idx];
            }

            var sources = _emitState.EmitVariant(activeModules, activePaths);
            var compilation = _baseCompilation;
            var seenHints = new HashSet<string>(sources.Count, StringComparer.Ordinal);
            var toAdd = new List<SyntaxTree>();
            foreach (var (hint, text) in sources)
            {
                if (!KeepSource(hint, _manifestModuleNames)) continue;
                seenHints.Add(hint);
                if (_baselineByHint.TryGetValue(hint, out var prior))
                {
                    if (!string.Equals(prior.SourceText, text, StringComparison.Ordinal))
                    {
                        var updated = CSharpSyntaxTree.ParseText(text, path: hint, cancellationToken: cancellationToken);
                        compilation = compilation.ReplaceSyntaxTree(prior.Tree, updated);
                    }
                }
                else
                {
                    toAdd.Add(CSharpSyntaxTree.ParseText(text, path: hint, cancellationToken: cancellationToken));
                }
            }
            if (seenHints.Count < _baselineByHint.Count)
            {
                var toRemove = new List<SyntaxTree>();
                foreach (var kv in _baselineByHint)
                    if (!seenHints.Contains(kv.Key))
                        toRemove.Add(kv.Value.Tree);
                if (toRemove.Count > 0)
                    compilation = compilation.RemoveSyntaxTrees(toRemove);
            }
            if (toAdd.Count > 0)
                compilation = compilation.AddSyntaxTrees(toAdd);

            // PurityGate was already verified on the invariant .impl.cs files in the constructor.
            var (assembly, loadContext, compileDiagnostics) = EmitAndLoadWithBase(
                compilation, _precompiledOtherPe, cancellationToken);
            var diagnostics = new List<CompilerDiagnostic>(_implDiagnostics.Count + compileDiagnostics.Count);
            diagnostics.AddRange(_implDiagnostics);
            diagnostics.AddRange(compileDiagnostics);
            if (assembly is null || loadContext is null || VerificationPipeline.HasErrors(diagnostics))
            {
                loadContext?.Unload();
                return new RunFragment(
                    diagnostics, Array.Empty<VerificationResult>(), _emitState.BaselineBranchTables, Executed: false);
            }

            using var stage = new ExecutionStage(assembly, loadContext);
            var results = stage.ExecuteSelected(entryFilter, cancellationToken, recordCalls: false, captureTraceOnFailure: false);
            return new RunFragment(diagnostics, results, _emitState.BaselineBranchTables, Executed: true);
        }

        private static (Assembly? Assembly, AssemblyLoadContext? LoadContext, IReadOnlyList<CompilerDiagnostic> Diagnostics)
            EmitAndLoadWithBase(CSharpCompilation compilation, byte[]? precompiledBasePe, CancellationToken cancellationToken)
        {
            if (precompiledBasePe is null)
                return VerificationPipeline.EmitAndLoad(compilation, Array.Empty<SyntaxTree>(), cancellationToken, purityScopeHintNames: null);

            using var ms = new System.IO.MemoryStream();
            VerificationWork.Current.Value?.Count("emit");
            var emitResult = compilation.Emit(ms, cancellationToken: cancellationToken);
            if (!emitResult.Success)
            {
                var diagnostics = emitResult.Diagnostics
                    .Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                    .Select(d =>
                    {
                        var span = d.Location.GetLineSpan();
                        var path = string.IsNullOrEmpty(span.Path) ? "<unknown>" : span.Path;
                        var line = span.StartLinePosition.Line + 1;
                        var col = span.StartLinePosition.Character + 1;
                        return new CompilerDiagnostic(
                            Code: Trulic.Compiler.Diagnostics.DiagnosticCodes.GeneratedCodeCompileFailure,
                            Message: $"Generated C# compilation failed in {path}({line},{col}): {d.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}",
                            Severity: Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error,
                            Location: new SourceLocation(line, col))
                        {
                            SourceFile = string.IsNullOrEmpty(span.Path) ? null : span.Path,
                        };
                    }).ToList();
                return (null, null, diagnostics);
            }

            ms.Seek(0, System.IO.SeekOrigin.Begin);
            var alc = new AssemblyLoadContext(
                name: "Trulic.Verification.InProcess_" + Guid.NewGuid().ToString("N"),
                isCollectible: true);
            using (var baseMs = new System.IO.MemoryStream(precompiledBasePe, writable: false))
                alc.LoadFromStream(baseMs);
            var assembly = alc.LoadFromStream(ms);
            return (assembly, alc, Array.Empty<CompilerDiagnostic>());
        }
    }
}
