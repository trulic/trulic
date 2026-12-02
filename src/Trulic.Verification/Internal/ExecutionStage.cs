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

/// <summary>
/// The execute stage of the verification pipeline (ADR-0019 §Layout),
/// promoted from <see cref="VerificationPipeline"/>'s loose helpers into one
/// reusable unit: analyzed module set in → emit → Roslyn compile →
/// collectible-ALC load → execute selected manifest entries → run fragment
/// out (results carrying per-entry trace data, plus the emission-time branch
/// tables). <see cref="VerifyRunner"/> (cold one-shot, phases 3–6) and
/// <see cref="IncrementalDriver"/> (warm LSP session, phase B + execute) are
/// its two callers; a future mutation runner becomes the third instead of a
/// third hand-rolled emit/compile/load/execute orchestration.
/// <para>
/// Everything the stage consumes arrives as a parameter — modules, config,
/// metadata references, the entry-selection filter. Deliberately absent is a
/// proof-cache root: forall discharge, and with it every
/// proof-cache read and write, lives outside this stage with its callers
/// (VerifyRunner phase 8 / driver phase D), so a stage run is cache-free by
/// construction — the <c>cacheRoot: null</c> contract ADR-0019 requires for
/// per-variant runs. <c>ExecutionStageTests</c> pins that a run neither
/// produces SMT-tier results nor touches a cache directory.
/// </para>
/// <para>
/// ALC lifecycle: a loaded stage owns its collectible
/// <see cref="AssemblyLoadContext"/>; <see cref="Dispose"/> initiates
/// <c>Unload</c> AND nulls the stage's assembly/ALC fields, so a disposed
/// stage still rooted on a caller's frame holds no reference that could keep
/// the collectible ALC alive past unload. One-shot callers get the same
/// guarantee via <see cref="Run"/>, whose NoInlining
/// <see cref="ExecuteSelected"/> keeps discovery + execution (the only code
/// holding manifest-delegate references into the loaded assembly) off the
/// caller's stack frame — the dance <see cref="VerifyRunner"/> has always
/// performed, now owned here.
/// </para>
/// </summary>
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

    /// <summary>
    /// Outcome of <see cref="Load"/>. <see cref="Stage"/> is null when
    /// extern-impl collection or compilation failed (or emission produced no
    /// sources); <see cref="Diagnostics"/> then carries why, in the same
    /// order the pre-stage phases reported them (extern-impl first, then
    /// compile). <see cref="BranchTables"/> is populated whenever emission
    /// itself ran — including on a failed load — because
    /// <see cref="VerifyRun.BranchTables"/> surfaces it even on early
    /// returns. <see cref="ImplFiles"/> lists the extern impl <c>.cs</c>
    /// files bound into the compile, for the driver's mtime staleness watch.
    /// </summary>
    internal sealed record LoadResult(
        ExecutionStage? Stage,
        IReadOnlyList<CompilerDiagnostic> Diagnostics,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> BranchTables,
        IReadOnlySet<string> ImplFiles,
        IReadOnlyDictionary<string, string>? ImplStamps = null);

    /// <summary>
    /// Outcome of one one-shot <see cref="Run"/>. <see cref="Executed"/> is
    /// false when the stage stopped before execution (load failure or no
    /// sources) — callers skip their post-execution phases exactly as they
    /// did when compile returned no assembly.
    /// </summary>
    internal sealed record RunFragment(
        IReadOnlyList<CompilerDiagnostic> Diagnostics,
        IReadOnlyList<VerificationResult> Results,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> BranchTables,
        bool Executed);

    /// <summary>
    /// Emit C# for <paramref name="modules"/> (domain + manifests, plus the
    /// host C# implementations bound to any extern module, ADR-0005), compile
    /// in-memory (running the TRULIC3011 purity gate over the impl trees), and
    /// load the assembly into a fresh collectible ALC. Stops before compiling
    /// when extern-impl collection errors, mirroring the phase-3/4 gate the
    /// callers historically enforced.
    /// </summary>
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

    /// <summary>
    /// <see cref="Load"/> from already emitted <paramref name="sources"/>: bind
    /// the extern impls of <paramref name="modules"/>, compile, and load. The
    /// mutation batch (<see cref="Trulic.Verification.Mutation.MutationSchemaStage"/>)
    /// rewrites the emitted sources before it compiles them.
    /// </summary>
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
            // CompileInMemory only returns an assembly on an error-free
            // compile, so a non-null assembly here alongside errors is
            // unreachable today — but if it ever happens, don't leak the ALC.
            loadContext?.Unload();
            return new LoadResult(null, diagnostics, branchTables, implHintNames, implStamps);
        }

        return new LoadResult(
            new ExecutionStage(assembly, loadContext), diagnostics, branchTables, implHintNames, implStamps);
    }

    /// <summary>
    /// One-shot stage run for cold callers: <see cref="Load"/>, execute the
    /// manifest entries selected by <paramref name="entryFilter"/> (null
    /// selects every entry), then unload the ALC — successful or not.
    /// <paramref name="loadContextObserver"/> fires with the collectible ALC
    /// after a successful load, before execution (the test hook seam).
    /// </summary>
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
            // Inside the try: a throwing observer must not skip disposal, or
            // a faulting test hook pins the collectible ALC forever.
            loadContextObserver?.Invoke(load.Stage.LoadContext);
            results = load.Stage.ExecuteSelected(entryFilter, cancellationToken, recordCalls);
        }
        finally
        {
            load.Stage.Dispose();
        }

        return new RunFragment(load.Diagnostics, results, load.BranchTables, Executed: true);
    }

    /// <summary>
    /// The collectible ALC the loaded assembly lives in. Exposed for the
    /// test-only load-context hook; lifecycle stays owned by the stage.
    /// </summary>
    public AssemblyLoadContext LoadContext =>
        _loadContext ?? throw new ObjectDisposedException(nameof(ExecutionStage));

    /// <summary>
    /// Discover the loaded assembly's manifest entries. Warm callers filter
    /// this list themselves and pass subsets to <see cref="Execute"/> —
    /// possibly several times against one load (the driver's requested batch
    /// now, witness rows later).
    /// </summary>
    public IReadOnlyList<VerifyEntry> DiscoverManifestEntries() =>
        ManifestLoader.DiscoverEntries(LoadedAssembly);

    /// <summary>
    /// Execute <paramref name="entries"/>, one result per entry, in order.
    /// The entries must come from this stage's <see cref="DiscoverManifestEntries"/>
    /// — their delegates point into the loaded assembly, so running them after
    /// <see cref="Dispose"/> would race the ALC unload; the liveness check
    /// makes that caller error loud instead.
    /// </summary>
    public IReadOnlyList<VerificationResult> Execute(
        IReadOnlyList<VerifyEntry> entries, CancellationToken cancellationToken, bool recordCalls = true)
    {
        _ = LoadedAssembly;
        return VerificationExecutor.Run(entries, recordCalls, cancellationToken);
    }

    /// <summary>
    /// Discover + filter + execute in one call. Kept in a NoInlining method
    /// so the JIT doesn't keep loaded-ALC references (the assembly, the
    /// manifest entries' delegates) alive on a one-shot caller's stack frame
    /// past <see cref="Dispose"/> — otherwise the collectible ALC can't
    /// actually be reclaimed by GC.
    /// </summary>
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

    /// <summary>
    /// Pin this loaded stage's collectible ALC for an off-lock reader (such as
    /// warm mutation baseline row execution). Pair every <c>true</c> return
    /// with <see cref="Release"/>.
    /// </summary>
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

    /// <summary>
    /// Initiate unload of the collectible ALC and drop every reference the
    /// stage holds into it once all retained leases release. Idempotent.
    /// </summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _ownerDisposed, 1) == 0)
            Release();
    }

    /// <summary>
    /// Precomputed baseline emission and Roslyn compilation over the baseline
    /// module set so unspliced full-system mutation variants re-emit only
    /// changed modules and reuse unchanged syntax trees via
    /// <see cref="CSharpCompilation.ReplaceSyntaxTree"/>.
    /// </summary>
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

            // Variant runs execute in parallel across cores; disabling Roslyn's
            // internal build concurrency avoids N×N thread-pool oversubscription.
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
