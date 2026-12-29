using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Analysis;

internal sealed class ModuleAnalysisSet
{
    private readonly Dictionary<ParsedModule, Lazy<ModuleAnalysis>> _byModule;
    private readonly ConcurrentDictionary<ParsedModule, BoundModule> _boundByModule;
    private readonly ConcurrentDictionary<ParsedModule, ModuleAnalysis> _propertyClaimAnalyses;
    private readonly ConcurrentDictionary<ParsedModule, BoundModule> _propertyClaimBound;
    private IReadOnlyDictionary<string, ulong>? _cachedTargetHashes;
    private LogicHasher.DeclarationGraph? _cachedDeclarationGraph;
    private IReadOnlyDictionary<string, ulong>? _cachedRowHashes;

    private ModuleAnalysisSet(
        IReadOnlyList<ParsedModule> modules,
        Dictionary<ParsedModule, Lazy<ModuleAnalysis>> byModule,
        ConcurrentDictionary<ParsedModule, BoundModule>? boundByModule = null,
        ConcurrentDictionary<ParsedModule, ModuleAnalysis>? propertyClaimAnalyses = null,
        ConcurrentDictionary<ParsedModule, BoundModule>? propertyClaimBound = null)
    {
        Modules = modules;
        _byModule = byModule;
        _boundByModule = boundByModule ?? new(ModuleIdentityComparer.Instance);
        _propertyClaimAnalyses = propertyClaimAnalyses ?? new(ModuleIdentityComparer.Instance);
        _propertyClaimBound = propertyClaimBound ?? new(ModuleIdentityComparer.Instance);
    }

    internal IReadOnlyList<ParsedModule> Modules { get; }

    internal TransitionFold TransitionFold { get; private init; } = TransitionFold.Empty;

    internal ModuleAnalysis.SharedSetContext? SharedContext { get; private init; }

    internal bool CoversExactModuleSet(IReadOnlyList<ParsedModule> modules)
    {
        if (modules.Count != Modules.Count) return false;
        for (var i = 0; i < modules.Count; i++)
            if (!_byModule.ContainsKey(modules[i]))
                return false;
        return true;
    }

    internal IReadOnlyDictionary<string, ulong>? CachedTargetHashes =>
        System.Threading.Volatile.Read(ref _cachedTargetHashes);

    internal void CacheTargetHashes(IReadOnlyDictionary<string, ulong> hashes) =>
        System.Threading.Interlocked.CompareExchange(ref _cachedTargetHashes, hashes, null);

    internal LogicHasher.DeclarationGraph? CachedDeclarationGraph =>
        System.Threading.Volatile.Read(ref _cachedDeclarationGraph);

    internal void CacheDeclarationGraph(LogicHasher.DeclarationGraph graph) =>
        System.Threading.Interlocked.CompareExchange(ref _cachedDeclarationGraph, graph, null);

    internal IReadOnlyDictionary<string, ulong>? CachedRowHashes =>
        System.Threading.Volatile.Read(ref _cachedRowHashes);

    internal void CacheRowHashes(IReadOnlyDictionary<string, ulong> hashes) =>
        System.Threading.Interlocked.CompareExchange(ref _cachedRowHashes, hashes, null);

    internal void RegisterBound(ParsedModule module, BoundModule bound) =>
        _boundByModule.TryAdd(module, bound);

    internal BoundModule? TryGetBound(ParsedModule module) =>
        _boundByModule.TryGetValue(module, out var bound) ? bound : null;

    internal BoundModule GetOrAddBound(ParsedModule module, Func<ParsedModule, BoundModule> factory) =>
        _boundByModule.GetOrAdd(module, factory);

    internal ModuleAnalysis GetOrAddPropertyClaimAnalysis(ParsedModule module) =>
        _propertyClaimAnalyses.GetOrAdd(module, m =>
        {
            var analysis = SharedContext is { } shared
                ? ModuleAnalysis.BuildShared(m, shared)
                : ModuleAnalysis.Build(m, Modules);
            analysis.OwnerSet = this;
            return analysis.ReadingShadowedSubjectsByName();
        });

    internal BoundModule GetOrAddPropertyClaimBound(ParsedModule module, Func<ParsedModule, BoundModule> factory) =>
        _propertyClaimBound.GetOrAdd(module, factory);

    public static ModuleAnalysisSet Build(IReadOnlyList<ParsedModule> modules)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));

        var snapshot = Array.AsReadOnly(modules.ToArray());
        var fold = TransitionDecoration.Fold(snapshot);
        var shared = ModuleAnalysis.SharedSetContext.Create(snapshot, fold);
        var byModule = new Dictionary<ParsedModule, Lazy<ModuleAnalysis>>(snapshot.Count, ModuleIdentityComparer.Instance);
        ModuleAnalysisSet? set = null;
        foreach (var module in snapshot)
        {
            var captured = module;
            byModule.Add(captured, new Lazy<ModuleAnalysis>(() =>
            {
                var analysis = ModuleAnalysis.BuildShared(captured, shared);
                analysis.OwnerSet = set;
                return analysis;
            }));
        }
        set = new ModuleAnalysisSet(snapshot, byModule) { TransitionFold = fold, SharedContext = shared };
        return set;
    }

    internal static ModuleAnalysisSet BuildSingle(
        IReadOnlyList<ParsedModule> modules, ParsedModule single, ModuleAnalysis analysis, ParsedModule? alias = null)
    {
        var eager = new Lazy<ModuleAnalysis>(() => analysis);
        var byModule = new Dictionary<ParsedModule, Lazy<ModuleAnalysis>>(alias is null ? 1 : 2, ModuleIdentityComparer.Instance)
        {
            [single] = eager,
        };
        if (alias is not null && !ReferenceEquals(alias, single))
            byModule[alias] = eager;
        return new ModuleAnalysisSet(modules, byModule);
    }

    /// <summary>A set over <paramref name="modules"/> that holds the analyses <paramref name="analyses"/> pairs with
    /// their modules, such as ones another set built.</summary>
    internal static ModuleAnalysisSet Compose(
        IReadOnlyList<ParsedModule> modules, IEnumerable<(ParsedModule Module, ModuleAnalysis Analysis)> analyses)
    {
        var byModule = new Dictionary<ParsedModule, Lazy<ModuleAnalysis>>(ModuleIdentityComparer.Instance);
        foreach (var (module, analysis) in analyses)
        {
            var captured = analysis;
            byModule[module] = new Lazy<ModuleAnalysis>(() => captured);
        }
        return new ModuleAnalysisSet(modules, byModule);
    }

    /// <summary>This set, also answering for each of <paramref name="written"/> with the analysis of the module at its
    /// index: the modules a caller passed, before the expansion this set analysed.</summary>
    internal ModuleAnalysisSet AnsweringFor(IReadOnlyList<ParsedModule> written)
    {
        var byModule = new Dictionary<ParsedModule, Lazy<ModuleAnalysis>>(_byModule, ModuleIdentityComparer.Instance);
        for (var i = 0; i < written.Count && i < Modules.Count; i++)
            if (_byModule.TryGetValue(Modules[i], out var analysis) && !byModule.ContainsKey(written[i]))
                byModule[written[i]] = analysis;
        return new ModuleAnalysisSet(Modules, byModule, _boundByModule, _propertyClaimAnalyses, _propertyClaimBound)
        {
            TransitionFold = TransitionFold,
            SharedContext = SharedContext,
        };
    }

    public ModuleAnalysis For(ParsedModule module)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (_byModule.TryGetValue(module, out var analysis)) return analysis.Value;
        throw new ArgumentException("The module does not belong to this analysis run.", nameof(module));
    }

    /// <summary>The analysis of <paramref name="module"/>, the same instance, if this run analyzed it.</summary>
    internal ModuleAnalysis? TryFor(ParsedModule module) => _byModule.TryGetValue(module, out var analysis) ? analysis.Value : null;

    internal ModuleAnalysis? TryForName(string moduleName)
    {
        foreach (var kv in _byModule)
            if (string.Equals(kv.Key.Name, moduleName, StringComparison.Ordinal))
                return kv.Value.Value;
        return null;
    }

    private sealed class ModuleIdentityComparer : IEqualityComparer<ParsedModule>
    {
        public static ModuleIdentityComparer Instance { get; } = new();

        public bool Equals(ParsedModule? x, ParsedModule? y) => ReferenceEquals(x, y);

        public int GetHashCode(ParsedModule obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
