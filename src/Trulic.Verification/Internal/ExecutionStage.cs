using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Runtime.Verification;
using CompilerDiagnostic = Trulic.Compiler.Diagnostics.Diagnostic;

namespace Trulic.Verification.Internal;

internal sealed class ExecutionStage : IDisposable
{
    private Assembly? _assembly;
    private AssemblyLoadContext? _loadContext;
    private int _refCount = 1;
    private int _ownerDisposed;

    private ExecutionStage(Assembly assembly, AssemblyLoadContext loadContext)
    {
        _assembly = assembly;
        _loadContext = loadContext;
    }

    internal sealed record LoadResult(
        ExecutionStage? Stage,
        IReadOnlyList<CompilerDiagnostic> Diagnostics,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> BranchTables,
        IReadOnlySet<string> ImplFiles,
        IReadOnlyDictionary<string, string>? ImplStamps = null);

    internal sealed record RunFragment(
        IReadOnlyList<CompilerDiagnostic> Diagnostics,
        IReadOnlyList<VerificationResult> Results,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> BranchTables,
        bool Executed);

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Ownership of the stage transfers to the caller via the returned LoadResult; the caller unloads the ALC by disposing it.")]
    public static LoadResult Load(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        MetadataReference[] references,
        CancellationToken cancellationToken)
    {
        var sources = VerificationPipeline.EmitAll(modules, modulePaths, config, out var branchTables);
        return LoadEmitted(sources, branchTables, modules, modulePaths, references, cancellationToken);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Ownership of the stage transfers to the caller via the returned LoadResult; the caller unloads the ALC by disposing it.")]
    public static LoadResult LoadEmitted(
        List<(string HintName, string SourceText)> sources,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables,
        IReadOnlyList<ModuleDecl> modules,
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

        var (assembly, loadContext, compileDiagnostics) = VerificationPipeline.CompileInMemory(
            sources, references, cancellationToken, implHintNames, concurrentBuild);
        diagnostics.AddRange(compileDiagnostics);
        if (assembly is null || loadContext is null || VerificationPipeline.HasErrors(diagnostics))
        {
            loadContext?.Unload();
            return new LoadResult(null, diagnostics, branchTables, implHintNames, implStamps);
        }

        return new LoadResult(
            new ExecutionStage(assembly, loadContext), diagnostics, branchTables, implHintNames, implStamps);
    }

    public static RunFragment Run(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        MetadataReference[] references,
        Func<VerifyEntry, bool>? entryFilter,
        CancellationToken cancellationToken,
        Action<AssemblyLoadContext>? loadContextObserver = null,
        bool recordCalls = true)
    {
        var load = Load(modules, modulePaths, config, references, cancellationToken);
        if (load.Stage is null)
        {
            return new RunFragment(
                load.Diagnostics, Array.Empty<VerificationResult>(), load.BranchTables, Executed: false);
        }

        IReadOnlyList<VerificationResult> results;
        try
        {
            loadContextObserver?.Invoke(load.Stage.LoadContext);
            results = load.Stage.ExecuteSelected(entryFilter, cancellationToken, recordCalls);
        }
        finally
        {
            load.Stage.Dispose();
        }

        return new RunFragment(load.Diagnostics, results, load.BranchTables, Executed: true);
    }

    public AssemblyLoadContext LoadContext =>
        _loadContext ?? throw new ObjectDisposedException(nameof(ExecutionStage));

    public IReadOnlyList<VerifyEntry> DiscoverManifestEntries() =>
        ManifestLoader.DiscoverEntries(LoadedAssembly);

    public IReadOnlyList<VerificationResult> Execute(
        IReadOnlyList<VerifyEntry> entries, CancellationToken cancellationToken, bool recordCalls = true)
    {
        _ = LoadedAssembly;
        return VerificationExecutor.Run(entries, recordCalls, cancellationToken);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public IReadOnlyList<VerificationResult> ExecuteSelected(
        Func<VerifyEntry, bool>? entryFilter, CancellationToken cancellationToken, bool recordCalls = true)
    {
        IReadOnlyList<VerifyEntry> entries = ManifestLoader.DiscoverEntries(LoadedAssembly);
        if (entryFilter is not null)
            entries = entries.Where(entryFilter).ToList();
        return VerificationExecutor.Run(entries, recordCalls, cancellationToken);
    }

    private Assembly LoadedAssembly =>
        _assembly ?? throw new ObjectDisposedException(nameof(ExecutionStage));

    internal bool TryRetain()
    {
        int current;
        do
        {
            current = Volatile.Read(ref _refCount);
            if (current <= 0) return false;
        }
        while (Interlocked.CompareExchange(ref _refCount, current + 1, current) != current);
        return true;
    }

    internal void Release()
    {
        if (Interlocked.Decrement(ref _refCount) == 0)
        {
            _loadContext?.Unload();
            _loadContext = null;
            _assembly = null;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _ownerDisposed, 1) == 0)
            Release();
    }

    internal sealed class IncrementalVariantRunner
    {
        private readonly CodeGenPipeline.BaselineEmitState _emitState;
        private readonly Dictionary<string, (string SourceText, SyntaxTree Tree)> _baselineByHint;
        private readonly IReadOnlyList<SyntaxTree> _implTrees;
        private readonly IReadOnlyList<CompilerDiagnostic> _implDiagnostics;
        private readonly IReadOnlySet<string> _implHintNames;
        private readonly CSharpCompilation _baseCompilation;

        public IncrementalVariantRunner(
            IReadOnlyList<ModuleDecl> baselineModules,
            IReadOnlyList<string> baselinePaths,
            Trulic.Compiler.Config.TrulicProjectConfig? config,
            MetadataReference[] references,
            CancellationToken cancellationToken)
        {
            _emitState = CodeGenPipeline.CreateBaselineEmitState(
                baselineModules, baselinePaths, config, computeLogicHashes: false);
            var implSources = VerificationPipeline.CollectExternImplSources(
                baselineModules, baselinePaths, out _implDiagnostics, out _implHintNames);

            _baselineByHint = new Dictionary<string, (string, SyntaxTree)>(
                _emitState.BaselineSources.Count, StringComparer.Ordinal);
            var allTrees = new List<SyntaxTree>(_emitState.BaselineSources.Count + implSources.Count);
            foreach (var (hint, text) in _emitState.BaselineSources)
            {
                var tree = CSharpSyntaxTree.ParseText(text, path: hint, cancellationToken: cancellationToken);
                _baselineByHint[hint] = (text, tree);
                allTrees.Add(tree);
            }
            var implTrees = new List<SyntaxTree>(implSources.Count);
            foreach (var (hint, text) in implSources)
            {
                var tree = CSharpSyntaxTree.ParseText(text, path: hint, cancellationToken: cancellationToken);
                implTrees.Add(tree);
                allTrees.Add(tree);
            }
            _implTrees = implTrees;

            var baseCompilation = VerificationPipeline.CreateCompilation(allTrees, references);
            _baseCompilation = baseCompilation.WithOptions(baseCompilation.Options.WithConcurrentBuild(false));
        }

        public RunFragment Run(
            IReadOnlyList<ModuleDecl> modules,
            IReadOnlyList<string> modulePaths,
            Func<VerifyEntry, bool>? entryFilter,
            CancellationToken cancellationToken)
        {
            if (VerificationPipeline.HasErrors(_implDiagnostics))
            {
                return new RunFragment(
                    _implDiagnostics, Array.Empty<VerificationResult>(), _emitState.BaselineBranchTables, Executed: false);
            }

            var sources = _emitState.EmitVariant(modules, modulePaths);
            var compilation = _baseCompilation;
            var seenHints = new HashSet<string>(sources.Count, StringComparer.Ordinal);
            var toAdd = new List<SyntaxTree>();
            foreach (var (hint, text) in sources)
            {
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

            var (assembly, loadContext, compileDiagnostics) = VerificationPipeline.EmitAndLoad(
                compilation, _implTrees, cancellationToken, _implHintNames);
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
            var results = stage.ExecuteSelected(entryFilter, cancellationToken, recordCalls: false);
            return new RunFragment(diagnostics, results, _emitState.BaselineBranchTables, Executed: true);
        }
    }
}
