using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.CodeGen;

public enum EmitMode
{
    Verification = 0,
    Production = 1,
}

public static class CodeGenPipeline
{
    public static List<(string HintName, string SourceText)> EmitProject(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        out IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables) =>
        EmitProject(modules, modulePaths, config, computeLogicHashes: true, out branchTables);

    internal static List<(string HintName, string SourceText)> EmitProject(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        bool computeLogicHashes,
        out IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables)
    {
        if (modules is null) throw new System.ArgumentNullException(nameof(modules));
        if (modulePaths is null) throw new System.ArgumentNullException(nameof(modulePaths));
        if (modules.Count != modulePaths.Count)
        {
            throw new System.ArgumentException(
                $"modules ({modules.Count}) and modulePaths ({modulePaths.Count}) must have the same length.",
                nameof(modulePaths));
        }

        var branches = new BranchTableSession(collectTables: true, branchIdSessionActive: true);
        var sources = EmitProjectFiles(
            modules, modulePaths, config, computeLogicHashes,
            EmitMode.Verification, branches, isProductionEmit: false, keepAllCheckParameters: false);
        branchTables = branches.Tables;
        return sources;
    }

    public static IEnumerable<(string HintName, string SourceText)> EmitProject(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config = null) =>
        EmitProject(modules, modulePaths, config, computeLogicHashes: true, EmitMode.Verification);

    public static IEnumerable<(string HintName, string SourceText)> EmitProject(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        EmitMode mode) =>
        EmitProject(modules, modulePaths, config, computeLogicHashes: mode == EmitMode.Verification, mode);

    /// <summary>Emits only the modules <paramref name="emitOnly"/> names. The other modules are the context they
    /// emit against: the modules of referenced projects, which their own build emits (ADR-0050).</summary>
    public static IEnumerable<(string HintName, string SourceText)> EmitProject(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        EmitMode mode,
        ISet<string>? emitOnly)
    {
        if (modules is null) throw new System.ArgumentNullException(nameof(modules));
        if (modulePaths is null) throw new System.ArgumentNullException(nameof(modulePaths));
        if (modules.Count != modulePaths.Count)
        {
            throw new System.ArgumentException(
                $"modules ({modules.Count}) and modulePaths ({modulePaths.Count}) must have the same length.",
                nameof(modulePaths));
        }

        var production = mode == EmitMode.Production;
        var branches = production ? null : new BranchTableSession(collectTables: false, branchIdSessionActive: true);
        return EmitProjectFiles(modules, modulePaths, config,
            computeLogicHashes: mode == EmitMode.Verification, mode, branches,
            isProductionEmit: production, keepAllCheckParameters: false, emitOnly);
    }

    internal static IEnumerable<(string HintName, string SourceText)> EmitProject(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        bool computeLogicHashes,
        EmitMode mode = EmitMode.Verification)
    {
        if (modules is null) throw new System.ArgumentNullException(nameof(modules));
        if (modulePaths is null) throw new System.ArgumentNullException(nameof(modulePaths));
        if (modules.Count != modulePaths.Count)
        {
            throw new System.ArgumentException(
                $"modules ({modules.Count}) and modulePaths ({modulePaths.Count}) must have the same length.",
                nameof(modulePaths));
        }

        return EmitProjectCore(modules, modulePaths, config, computeLogicHashes, mode);
    }

    internal static BaselineEmitState CreateBaselineEmitState(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        bool computeLogicHashes = false,
        bool omitInstrumentation = false) =>
        new(modules, modulePaths, config, computeLogicHashes, omitInstrumentation);

    private static List<(string HintName, string SourceText)> EmitProjectCore(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        bool computeLogicHashes,
        EmitMode mode = EmitMode.Verification)
    {
        var production = mode == EmitMode.Production;
        var branches = production ? null : new BranchTableSession(collectTables: false, branchIdSessionActive: true);
        return EmitProjectFiles(modules, modulePaths, config, computeLogicHashes, mode, branches,
            isProductionEmit: production, keepAllCheckParameters: false);
    }

    private static (List<ModuleDecl> Modules, List<string> Paths) CanonicalOrder(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths)
    {
        var order = new int[modules.Count];
        for (int i = 0; i < order.Length; i++) order[i] = i;
        System.Array.Sort(order, (a, b) =>
        {
            var byName = string.CompareOrdinal(modules[a].Name, modules[b].Name);
            return byName != 0 ? byName : string.CompareOrdinal(modulePaths[a], modulePaths[b]);
        });
        var orderedModules = new List<ModuleDecl>(modules.Count);
        var orderedPaths = new List<string>(modules.Count);
        foreach (var i in order)
        {
            orderedModules.Add(modules[i]);
            orderedPaths.Add(modulePaths[i]);
        }
        return (orderedModules, orderedPaths);
    }

    private static List<(string HintName, string SourceText)> EmitProjectFiles(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        bool computeLogicHashes,
        EmitMode mode,
        BranchTableSession? branches,
        bool isProductionEmit,
        bool keepAllCheckParameters,
        ISet<string>? emitOnly = null)
    {
        var (orderedModules, orderedPaths) = CanonicalOrder(modules, modulePaths);
        bool Emits(int k) => emitOnly is null || emitOnly.Contains(orderedModules[k].Name);

        var moduleLookup = CSharpEmitter.BuildModuleLookup(orderedModules);
        var expanded = Analysis.TransitionDecoration.Expand(orderedModules, shareWrittenClauses: true);
        var analyses = Analysis.ModuleAnalysisSet.Build(expanded).AnsweringFor(orderedModules);
        var eventUnionNames = Analysis.IntentInferrer.InferEventUnionNames(orderedModules, analyses.For, out _);
        var calleeEmits = Analysis.ModuleVisibility.BuildCalleeEmits(orderedModules);
        var emitManifests = mode != EmitMode.Production;
        var targetHashes = emitManifests && computeLogicHashes && orderedModules.Any(ManifestSurface.HasVerifyRows)
            ? Analysis.LogicHasher.ComputeTargetHashes(orderedModules)
            : EmptyTargetHashes;

        var emitted = new List<(string ModuleName, bool IsDomain, string HintName, string SourceText)>();
        var domainHintCounts = new Dictionary<string, int>(System.StringComparer.Ordinal);

        if (orderedModules.Count >= 4)
        {
            var prepared = new CSharpEmitter.PreparedModule[orderedModules.Count];
            var manifests = emitManifests ? new List<(string HintName, string SourceText)>[orderedModules.Count] : null;
            System.Threading.Tasks.Parallel.For(0, orderedModules.Count, k =>
            {
                if (!Emits(k))
                    return;
                var module = orderedModules[k];
                var sourceFile = orderedPaths[k];
                prepared[k] = CSharpEmitter.Prepare(
                    module, orderedModules, moduleLookup, eventUnionNames, config, sourceFile, calleeEmits,
                    precomputedAnalysis: analyses.For(module), foldDecorations: true);
                if (manifests is not null)
                    manifests[k] = new List<(string HintName, string SourceText)>(
                        ManifestEmitter.Emit(module, orderedModules, sourceFile, config, targetHashes, prepared[k]));
            });

            for (int k = 0; k < orderedModules.Count; k++)
            {
                if (!Emits(k))
                    continue;
                var module = orderedModules[k];
                foreach (var (hintName, sourceText) in CSharpEmitter.EmitPrepared(prepared[k], branches, isProductionEmit, keepAllCheckParameters))
                {
                    emitted.Add((module.Name, true, hintName, sourceText));
                    domainHintCounts[hintName] = domainHintCounts.TryGetValue(hintName, out var c) ? c + 1 : 1;
                }

                if (manifests is not null)
                    foreach (var (hintName, sourceText) in manifests[k])
                        emitted.Add((module.Name, false, hintName, sourceText));
            }
        }
        else
        {
            for (int k = 0; k < orderedModules.Count; k++)
            {
                if (!Emits(k))
                    continue;
                var module = orderedModules[k];
                var sourceFile = orderedPaths[k];
                var prep = CSharpEmitter.Prepare(
                    module, orderedModules, moduleLookup, eventUnionNames, config, sourceFile, calleeEmits,
                    precomputedAnalysis: analyses.For(module), foldDecorations: true);

                foreach (var (hintName, sourceText) in CSharpEmitter.EmitPrepared(prep, branches, isProductionEmit, keepAllCheckParameters))
                {
                    emitted.Add((module.Name, true, hintName, sourceText));
                    domainHintCounts[hintName] = domainHintCounts.TryGetValue(hintName, out var c) ? c + 1 : 1;
                }

                if (emitManifests)
                    foreach (var (hintName, sourceText) in ManifestEmitter.Emit(module, orderedModules, sourceFile, config, targetHashes, prep))
                        emitted.Add((module.Name, false, hintName, sourceText));
            }
        }

        return QualifyCollidingHints(emitted, domainHintCounts);
    }

    private static readonly IReadOnlyDictionary<string, ulong> EmptyTargetHashes =
        new Dictionary<string, ulong>(0);

    private static List<(string HintName, string SourceText)> QualifyCollidingHints(
        List<(string ModuleName, bool IsDomain, string HintName, string SourceText)> emitted,
        Dictionary<string, int> domainHintCounts)
    {
        var result = new List<(string HintName, string SourceText)>(emitted.Count);
        foreach (var (moduleName, isDomain, hintName, sourceText) in emitted)
        {
            var qualified = isDomain && domainHintCounts[hintName] > 1
                ? moduleName + "." + hintName
                : hintName;
            result.Add((qualified, sourceText));
        }

        return result;
    }

    internal sealed class BaselineEmitState
    {
        private readonly TrulicProjectConfig? _config;
        private readonly bool _computeLogicHashes;
        private readonly bool _omitInstrumentation;
        private readonly bool _canIncremental;
        private readonly ModuleDecl[] _orderedModules;
        private readonly string[] _orderedPaths;
        private readonly IReadOnlyDictionary<string, ModuleDecl>? _baselineLookup;
        private readonly HashSet<string>? _baselineEventUnionNames;
        private readonly IReadOnlyDictionary<(string Module, string Function), bool>? _baselineCalleeEmits;
        private readonly int[]? _branchIdStart;
        private readonly int[]? _branchIdEnd;
        private readonly (string HintName, string SourceText)[][]? _domainFiles;
        private readonly (string HintName, string SourceText)[][]? _manifestFiles;
        private readonly int[][]? _reverseImporters;
        private readonly Dictionary<string, int>? _indexByName;
        private readonly string[]? _functionHintNames;
        private readonly bool[]? _moduleReachesEmit;
        private readonly EmitContext? _sharedEmitContext;
        private readonly Dictionary<string, string>? _rejectingFunctions;
        private readonly Dictionary<string, int[]>? _moduleDomainIndices;
        private readonly Dictionary<string, int[]>? _moduleManifestIndices;

        public List<(string HintName, string SourceText)> BaselineSources { get; }
        public IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> BaselineBranchTables { get; }

        private static readonly IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> EmptyBranchTables =
            new Dictionary<string, IReadOnlyList<EmittedBranchSite>>();

        internal BaselineEmitState(
            IReadOnlyList<ModuleDecl> modules,
            IReadOnlyList<string> modulePaths,
            TrulicProjectConfig? config,
            bool computeLogicHashes,
            bool omitInstrumentation = false)
        {
            if (modules is null) throw new System.ArgumentNullException(nameof(modules));
            if (modulePaths is null) throw new System.ArgumentNullException(nameof(modulePaths));
            if (modules.Count != modulePaths.Count)
                throw new System.ArgumentException("modules and modulePaths must have the same length.", nameof(modulePaths));

            _config = config;
            _computeLogicHashes = computeLogicHashes;
            _omitInstrumentation = omitInstrumentation;

            var (orderedModules, orderedPaths) = CanonicalOrder(modules, modulePaths);
            _orderedModules = orderedModules.ToArray();
            _orderedPaths = orderedPaths.ToArray();

            var indexByName = new Dictionary<string, int>(_orderedModules.Length, System.StringComparer.Ordinal);
            var uniqueNames = true;
            for (var i = 0; i < _orderedModules.Length; i++)
            {
                if (indexByName.ContainsKey(_orderedModules[i].Name))
                {
                    uniqueNames = false;
                    break;
                }
                indexByName[_orderedModules[i].Name] = i;
            }

            if (!uniqueNames || computeLogicHashes)
            {
                _canIncremental = false;
                if (omitInstrumentation)
                {
                    BaselineSources = EmitProjectWithManifestsNoInstrumentation(modules, modulePaths, config, computeLogicHashes);
                    BaselineBranchTables = EmptyBranchTables;
                }
                else
                {
                    BaselineSources = EmitProject(modules, modulePaths, config, computeLogicHashes, out var tables);
                    BaselineBranchTables = tables;
                }
                return;
            }

            _canIncremental = true;
            _baselineLookup = CSharpEmitter.BuildModuleLookup(_orderedModules);
            var baselineExpanded = Analysis.TransitionDecoration.Expand(_orderedModules, shareWrittenClauses: true);
            var baselineAnalyses = Analysis.ModuleAnalysisSet.Build(baselineExpanded).AnsweringFor(_orderedModules);
            _baselineEventUnionNames = Analysis.IntentInferrer.InferEventUnionNames(_orderedModules, baselineAnalyses.For, out _);
            _baselineCalleeEmits = Analysis.ModuleVisibility.BuildCalleeEmits(_orderedModules);

            var n = _orderedModules.Length;
            _branchIdStart = new int[n];
            _branchIdEnd = new int[n];
            _domainFiles = new (string HintName, string SourceText)[n][];
            _manifestFiles = new (string HintName, string SourceText)[n][];

            var emitted = new List<(string ModuleName, bool IsDomain, string HintName, string SourceText)>();
            var domainHintCounts = new Dictionary<string, int>(System.StringComparer.Ordinal);
            var moduleDomainBuilder = new List<int>[n];
            var moduleManifestBuilder = new List<int>[n];
            for (var k = 0; k < n; k++)
            {
                moduleDomainBuilder[k] = new List<int>();
                moduleManifestBuilder[k] = new List<int>();
            }

            if (omitInstrumentation && n >= 4)
            {
                // Materialize analyses on the main thread before Parallel.For so Prepare reads them lock-free.
                var precomputed = new Analysis.ModuleAnalysis[n];
                for (var k = 0; k < n; k++)
                    precomputed[k] = baselineAnalyses.For(_orderedModules[k]);
                System.Threading.Tasks.Parallel.For(0, n, k =>
                {
                    var module = _orderedModules[k];
                    var sourceFile = _orderedPaths[k];
                    var prep = CSharpEmitter.Prepare(
                        module, _orderedModules, _baselineLookup, _baselineEventUnionNames, config, sourceFile, _baselineCalleeEmits, precomputedAnalysis: precomputed[k]);
                    _domainFiles[k] = CSharpEmitter.EmitPrepared(prep, branches: null, isProductionEmit: true, keepAllCheckParameters: true).ToArray();
                    _manifestFiles[k] = ManifestEmitter.Emit(
                        module, _orderedModules, sourceFile, config, EmptyTargetHashes, prep).ToArray();
                });
                for (var k = 0; k < n; k++)
                {
                    var module = _orderedModules[k];
                    foreach (var (hintName, sourceText) in _domainFiles[k])
                    {
                        moduleDomainBuilder[k].Add(emitted.Count);
                        emitted.Add((module.Name, true, hintName, sourceText));
                        domainHintCounts[hintName] = domainHintCounts.TryGetValue(hintName, out var c) ? c + 1 : 1;
                    }
                    foreach (var (hintName, sourceText) in _manifestFiles[k])
                    {
                        moduleManifestBuilder[k].Add(emitted.Count);
                        emitted.Add((module.Name, false, hintName, sourceText));
                    }
                }
                BaselineBranchTables = EmptyBranchTables;
            }
            else
            {
                var branches = omitInstrumentation
                    ? null
                    : new BranchTableSession(collectTables: true, branchIdSessionActive: true);
                for (var k = 0; k < n; k++)
                {
                    var module = _orderedModules[k];
                    var sourceFile = _orderedPaths[k];
                    _branchIdStart[k] = branches?.BranchIdCounter ?? 0;

                    var prep = CSharpEmitter.Prepare(
                        module, _orderedModules, _baselineLookup, _baselineEventUnionNames, config, sourceFile, _baselineCalleeEmits, precomputedAnalysis: baselineAnalyses.For(module));
                    var domains = CSharpEmitter.EmitPrepared(prep, branches, isProductionEmit: omitInstrumentation, keepAllCheckParameters: omitInstrumentation).ToArray();
                    _domainFiles[k] = domains;
                    foreach (var (hintName, sourceText) in domains)
                    {
                        moduleDomainBuilder[k].Add(emitted.Count);
                        emitted.Add((module.Name, true, hintName, sourceText));
                        domainHintCounts[hintName] = domainHintCounts.TryGetValue(hintName, out var c) ? c + 1 : 1;
                    }

                    var manifests = ManifestEmitter.Emit(
                        module, _orderedModules, sourceFile, config, EmptyTargetHashes, prep).ToArray();
                    _manifestFiles[k] = manifests;
                    foreach (var (hintName, sourceText) in manifests)
                    {
                        moduleManifestBuilder[k].Add(emitted.Count);
                        emitted.Add((module.Name, false, hintName, sourceText));
                    }

                    _branchIdEnd[k] = branches?.BranchIdCounter ?? 0;
                }

                BaselineBranchTables = branches?.Tables ?? EmptyBranchTables;
            }

            BaselineSources = QualifyCollidingHints(emitted, domainHintCounts);
            _indexByName = indexByName;
            _moduleDomainIndices = new Dictionary<string, int[]>(n, System.StringComparer.Ordinal);
            _moduleManifestIndices = new Dictionary<string, int[]>(n, System.StringComparer.Ordinal);
            for (var k = 0; k < n; k++)
            {
                _moduleDomainIndices[_orderedModules[k].Name] = moduleDomainBuilder[k].ToArray();
                _moduleManifestIndices[_orderedModules[k].Name] = moduleManifestBuilder[k].ToArray();
            }
            _sharedEmitContext = EmitContext.Build(_orderedModules);
            _rejectingFunctions = Analysis.ExternContracts.RejectingFunctions(_orderedModules);
            _functionHintNames = new string[n];
            for (var k = 0; k < n; k++)
            {
                var rawHint = $"{EmittedTypeNames.FunctionsClass(_orderedModules[k].Name)}.g.cs";
                _functionHintNames[k] = domainHintCounts.TryGetValue(rawHint, out var count) && count > 1
                    ? _orderedModules[k].Name + "." + rawHint
                    : rawHint;
            }

            var importers = new List<int>[n];
            for (var i = 0; i < n; i++) importers[i] = new List<int>();
            for (var i = 0; i < n; i++)
            {
                foreach (var import in _orderedModules[i].Imports)
                {
                    if (indexByName.TryGetValue(import.ModulePath, out var targetIdx) && targetIdx != i)
                    {
                        if (!importers[targetIdx].Contains(i))
                            importers[targetIdx].Add(i);
                    }
                }
            }
            _reverseImporters = new int[n][];
            for (var i = 0; i < n; i++) _reverseImporters[i] = importers[i].ToArray();

            _moduleReachesEmit = new bool[n];
            var emitQueue = new Queue<int>();
            foreach (var kv in _baselineCalleeEmits)
            {
                if (kv.Value && indexByName.TryGetValue(kv.Key.Module, out var idx) && !_moduleReachesEmit[idx])
                {
                    _moduleReachesEmit[idx] = true;
                    emitQueue.Enqueue(idx);
                }
            }
            while (emitQueue.Count > 0)
            {
                var cur = emitQueue.Dequeue();
                foreach (var importer in _reverseImporters[cur])
                {
                    if (!_moduleReachesEmit[importer])
                    {
                        _moduleReachesEmit[importer] = true;
                        emitQueue.Enqueue(importer);
                    }
                }
            }
        }

        private static List<(string HintName, string SourceText)> EmitProjectWithManifestsNoInstrumentation(
            IReadOnlyList<ModuleDecl> modules,
            IReadOnlyList<string> modulePaths,
            TrulicProjectConfig? config,
            bool computeLogicHashes) =>
            EmitProjectFiles(modules, modulePaths, config, computeLogicHashes, EmitMode.Verification,
                branches: null, isProductionEmit: true, keepAllCheckParameters: true);

        private List<(string HintName, string SourceText)> EmitFallback(
            IReadOnlyList<ModuleDecl> modules, IReadOnlyList<string> paths) =>
            _omitInstrumentation
                ? EmitProjectWithManifestsNoInstrumentation(modules, paths, _config, _computeLogicHashes)
                : EmitProjectCore(modules, paths, _config, _computeLogicHashes);

        internal bool TryGetModuleDomainIndices(string moduleName, out int[] indices)
        {
            if (_moduleDomainIndices is not null && _moduleDomainIndices.TryGetValue(moduleName, out indices!))
                return true;
            indices = System.Array.Empty<int>();
            return false;
        }

        internal bool TryGetModuleManifestIndices(string moduleName, out int[] indices)
        {
            if (_moduleManifestIndices is not null && _moduleManifestIndices.TryGetValue(moduleName, out indices!))
                return true;
            indices = System.Array.Empty<int>();
            return false;
        }

        internal List<(string HintName, string SourceText)> EmitSingleModuleVariant(ModuleDecl variantMod)
        {
            if (!_canIncremental || _indexByName is null || !_indexByName.TryGetValue(variantMod.Name, out var changedK))
                return new List<(string HintName, string SourceText)>(BaselineSources);
            var variantModules = (ModuleDecl[])_orderedModules.Clone();
            variantModules[changedK] = variantMod;
            return EmitVariant(variantModules, _orderedPaths);
        }

        internal (string Namespace, string ClassName, string HintName, string MethodSource)? TryEmitSingleFunctionVariant(
            IReadOnlyList<ModuleDecl> variantModules,
            IReadOnlyList<string> variantPaths)
        {
            if (!_canIncremental || !_omitInstrumentation
                || variantModules.Count != _orderedModules.Length || _indexByName is null)
                return null;

            var changedK = -1;
            ModuleDecl? variantMod = null;
            for (var i = 0; i < variantModules.Count; i++)
            {
                var candidate = variantModules[i];
                if (!_indexByName.TryGetValue(candidate.Name, out var k))
                    return null;
                if (!string.Equals(variantPaths[i], _orderedPaths[k], System.StringComparison.Ordinal))
                    return null;
                if (!ReferenceEquals(candidate, _orderedModules[k]))
                {
                    if (changedK >= 0) return null;
                    changedK = k;
                    variantMod = candidate;
                }
            }
            if (changedK < 0 || variantMod is null) return null;
            return TryEmitSingleFunctionForModule(variantMod);
        }

        internal (string Namespace, string ClassName, string HintName, string MethodSource)? TryEmitSingleFunctionForModule(
            ModuleDecl variantMod)
        {
            if (!_canIncremental || !_omitInstrumentation || _indexByName is null
                || !_indexByName.TryGetValue(variantMod.Name, out var changedK)
                || _moduleReachesEmit![changedK])
                return null;

            var baseMod = _orderedModules[changedK];
            if (baseMod.IsExtern != variantMod.IsExtern
                || baseMod.Imports.Count != variantMod.Imports.Count
                || baseMod.ImplPaths.Count != variantMod.ImplPaths.Count
                || baseMod.Declarations.Count != variantMod.Declarations.Count)
                return null;
            for (var i = 0; i < baseMod.Imports.Count; i++)
                if (!Equals(baseMod.Imports[i], variantMod.Imports[i])) return null;

            var changedDeclIdx = -1;
            for (var d = 0; d < baseMod.Declarations.Count; d++)
            {
                if (!ReferenceEquals(baseMod.Declarations[d], variantMod.Declarations[d]))
                {
                    if (changedDeclIdx >= 0) return null;
                    changedDeclIdx = d;
                }
            }
            if (changedDeclIdx < 0) return null;

            if (baseMod.Declarations[changedDeclIdx] is not FunctionDecl baseFn
                || variantMod.Declarations[changedDeclIdx] is not FunctionDecl varFn
                || varFn.Kind == FunctionKind.Extern)
                return null;

            if (!string.Equals(baseFn.Name, varFn.Name, System.StringComparison.Ordinal)
                || baseFn.Kind != varFn.Kind
                || baseFn.Visibility != varFn.Visibility
                || !Equals(baseFn.ReturnType, varFn.ReturnType)
                || !Equals(baseFn.Rejects, varFn.Rejects)
                || !baseFn.MoreRejects.SequenceEqual(varFn.MoreRejects)
                || !baseFn.Params.SequenceEqual(varFn.Params)
                || !baseFn.Capabilities.SequenceEqual(varFn.Capabilities, System.StringComparer.Ordinal))
                return null;

            if (varFn.Body is not null && ContainsEmitStatement(varFn.Body))
                return null;

            // Build a lightweight skeleton module keeping only the mutated function's body/checks
            // and stripping all other function bodies and verify/forall blocks.
            var skelDecls = new AstNode[variantMod.Declarations.Count];
            for (var d = 0; d < variantMod.Declarations.Count; d++)
            {
                if (d == changedDeclIdx)
                {
                    skelDecls[d] = varFn with
                    {
                        VerifyBlocks = System.Array.Empty<VerifyBlock>(),
                        ForallBlocks = System.Array.Empty<ForallBlock>(),
                    };
                }
                else
                {
                    skelDecls[d] = StripDeclarationBodies(variantMod.Declarations[d]);
                }
            }
            var skelMod = variantMod with { Declarations = skelDecls };
            var skelOrdered = (ModuleDecl[])_orderedModules.Clone();
            skelOrdered[changedK] = skelMod;
            var skelLookup = new Dictionary<string, ModuleDecl>(_baselineLookup!.Count, System.StringComparer.Ordinal);
            foreach (var kv in _baselineLookup) skelLookup[kv.Key] = kv.Value;
            skelLookup[skelMod.Name] = skelMod;

            var emitted = CSharpEmitter.EmitSingleFunction(
                skelMod, varFn.Name, skelOrdered, skelLookup, _baselineEventUnionNames,
                _config, _orderedPaths[changedK], _baselineCalleeEmits!,
                _rejectingFunctions, _sharedEmitContext, keepAllCheckParameters: _omitInstrumentation);
            if (emitted is null) return null;

            return (emitted.Value.Namespace, emitted.Value.ClassName, _functionHintNames![changedK], emitted.Value.MethodSource);
        }

        private static bool ContainsEmitStatement(AstNode node)
        {
            if (node is EmitStatement) return true;
            foreach (var child in Analysis.AstWalk.Children(node))
                if (ContainsEmitStatement(child)) return true;
            return false;
        }

        private static AstNode StripDeclarationBodies(AstNode decl) => decl switch
        {
            FunctionDecl fn => fn with
            {
                Body = null,
                Checks = System.Array.Empty<CheckClause>(),
                VerifyBlocks = System.Array.Empty<VerifyBlock>(),
                ForallBlocks = System.Array.Empty<ForallBlock>(),
            },
            TypeAliasDecl alias => alias with
            {
                VerifyBlocks = System.Array.Empty<VerifyBlock>(),
            },
            ShapeDecl shape => shape with
            {
                Transitions = shape.Transitions is null ? null : shape.Transitions with
                {
                    VerifyBlocks = System.Array.Empty<VerifyBlock>(),
                    ForallBlocks = System.Array.Empty<ForallBlock>(),
                },
            },
            EntityDecl entity => entity with
            {
                Transitions = entity.Transitions is null ? null : entity.Transitions with
                {
                    VerifyBlocks = System.Array.Empty<VerifyBlock>(),
                    ForallBlocks = System.Array.Empty<ForallBlock>(),
                },
            },
            UnionDecl union => union with
            {
                Transitions = union.Transitions is null ? null : union.Transitions with
                {
                    VerifyBlocks = System.Array.Empty<VerifyBlock>(),
                    ForallBlocks = System.Array.Empty<ForallBlock>(),
                },
            },
            _ => decl,
        };

        internal List<(string HintName, string SourceText)> EmitVariant(
            IReadOnlyList<ModuleDecl> variantModules,
            IReadOnlyList<string> variantPaths)
        {
            if (variantModules is null) throw new System.ArgumentNullException(nameof(variantModules));
            if (variantPaths is null) throw new System.ArgumentNullException(nameof(variantPaths));
            if (!_canIncremental || variantModules.Count != _orderedModules.Length)
                return EmitFallback(variantModules, variantPaths);

            var (ordered, paths) = CanonicalOrder(variantModules, variantPaths);
            var n = _orderedModules.Length;

            var changed = new List<int>();
            for (var k = 0; k < n; k++)
            {
                if (!string.Equals(ordered[k].Name, _orderedModules[k].Name, System.StringComparison.Ordinal)
                    || !string.Equals(paths[k], _orderedPaths[k], System.StringComparison.Ordinal))
                {
                    return EmitFallback(variantModules, variantPaths);
                }

                if (!ReferenceEquals(ordered[k], _orderedModules[k]))
                {
                    if (!SameDeclarationHeaders(_orderedModules[k], ordered[k]))
                        return EmitFallback(variantModules, variantPaths);
                    changed.Add(k);
                }
            }

            if (changed.Count == 0)
                return new List<(string HintName, string SourceText)>(BaselineSources);

            var anyChangedReachesEmit = false;
            for (var i = 0; i < changed.Count; i++)
            {
                if (_moduleReachesEmit![changed[i]] || ContainsEmitStatement(ordered[changed[i]]))
                {
                    anyChangedReachesEmit = true;
                    break;
                }
            }

            HashSet<string> eventUnionNames;
            if (anyChangedReachesEmit)
            {
                eventUnionNames = CSharpEmitter.BuildEventUnionNames(ordered);
                if (!eventUnionNames.SetEquals(_baselineEventUnionNames!))
                    return EmitFallback(variantModules, variantPaths);
            }
            else
            {
                eventUnionNames = _baselineEventUnionNames!;
            }

            var isReEmit = new bool[n];
            var reEmit = new List<int>();
            foreach (var c in changed)
            {
                if (!isReEmit[c])
                {
                    isReEmit[c] = true;
                    reEmit.Add(c);
                }
            }
            for (var q = 0; q < reEmit.Count; q++)
            {
                foreach (var importer in _reverseImporters![reEmit[q]])
                {
                    if (!isReEmit[importer])
                    {
                        isReEmit[importer] = true;
                        reEmit.Add(importer);
                    }
                }
            }

            var lookup = new Dictionary<string, ModuleDecl>(n, System.StringComparer.Ordinal);
            foreach (var kv in _baselineLookup!) lookup[kv.Key] = kv.Value;
            foreach (var idx in changed) lookup[ordered[idx].Name] = ordered[idx];

            IReadOnlyDictionary<(string Module, string Function), bool> calleeEmits;
            if (anyChangedReachesEmit)
            {
                var updatedEmits = new Dictionary<(string Module, string Function), bool>(_baselineCalleeEmits!.Count);
                foreach (var kv in _baselineCalleeEmits) updatedEmits[kv.Key] = kv.Value;
                foreach (var idx in reEmit)
                {
                    var updated = ordered[idx];
                    var emitting = Analysis.IntentInferrer.InferEmits(updated, ordered, lookup);
                    foreach (var entry in Analysis.ModuleVisibility.DeclaredNamesIn(updated))
                        if (entry.Kind is null)
                            updatedEmits[(updated.Name, entry.Name)] = emitting.ContainsKey(entry.Name);
                }
                calleeEmits = updatedEmits;
            }
            else
            {
                calleeEmits = _baselineCalleeEmits!;
            }

            var emitted = new List<(string ModuleName, bool IsDomain, string HintName, string SourceText)>(BaselineSources.Count);
            var domainHintCounts = new Dictionary<string, int>(System.StringComparer.Ordinal);

            var branches = _omitInstrumentation
                ? null
                : new BranchTableSession(collectTables: false, branchIdSessionActive: true);
            var currentBranchId = 0;
            for (var k = 0; k < n; k++)
            {
                var module = ordered[k];
                if (!isReEmit[k] && (_omitInstrumentation || currentBranchId == _branchIdStart![k]))
                {
                    foreach (var (hintName, sourceText) in _domainFiles![k])
                    {
                        emitted.Add((module.Name, true, hintName, sourceText));
                        domainHintCounts[hintName] = domainHintCounts.TryGetValue(hintName, out var c) ? c + 1 : 1;
                    }
                    foreach (var (hintName, sourceText) in _manifestFiles![k])
                        emitted.Add((module.Name, false, hintName, sourceText));
                    if (branches is not null)
                    {
                        currentBranchId = _branchIdEnd![k];
                        branches.BranchIdCounter = currentBranchId;
                    }
                }
                else
                {
                    if (branches is not null)
                        branches.BranchIdCounter = currentBranchId;
                    var sourceFile = paths[k];
                    var prep = CSharpEmitter.Prepare(
                        module, ordered, lookup, eventUnionNames, _config, sourceFile, calleeEmits);
                    foreach (var (hintName, sourceText) in CSharpEmitter.EmitPrepared(
                        prep, branches, isProductionEmit: _omitInstrumentation, keepAllCheckParameters: _omitInstrumentation))
                    {
                        emitted.Add((module.Name, true, hintName, sourceText));
                        domainHintCounts[hintName] = domainHintCounts.TryGetValue(hintName, out var c) ? c + 1 : 1;
                    }
                    foreach (var (hintName, sourceText) in ManifestEmitter.Emit(
                        module, ordered, sourceFile, _config, EmptyTargetHashes, prep))
                    {
                        emitted.Add((module.Name, false, hintName, sourceText));
                    }
                    if (branches is not null)
                        currentBranchId = branches.BranchIdCounter;
                }
            }

            return QualifyCollidingHints(emitted, domainHintCounts);
        }

        private static bool SameDeclarationHeaders(ModuleDecl a, ModuleDecl b)
        {
            if (a.IsExtern != b.IsExtern
                || a.Imports.Count != b.Imports.Count
                || a.ImplPaths.Count != b.ImplPaths.Count
                || a.Declarations.Count != b.Declarations.Count)
                return false;

            for (var i = 0; i < a.Imports.Count; i++)
                if (!Equals(a.Imports[i], b.Imports[i])) return false;

            for (var i = 0; i < a.ImplPaths.Count; i++)
                if (!string.Equals(a.ImplPaths[i], b.ImplPaths[i], System.StringComparison.Ordinal)) return false;

            for (var i = 0; i < a.Declarations.Count; i++)
            {
                var da = a.Declarations[i];
                var db = b.Declarations[i];
                if (ReferenceEquals(da, db)) continue;
                if (da.GetType() != db.GetType()) return false;
                switch (da)
                {
                    case FunctionDecl fa when db is FunctionDecl fb:
                        if (!string.Equals(fa.Name, fb.Name, System.StringComparison.Ordinal)
                            || fa.Kind != fb.Kind
                            || fa.Visibility != fb.Visibility
                            || !Equals(fa.ReturnType, fb.ReturnType)
                            || !Equals(fa.Rejects, fb.Rejects)
                            || !fa.MoreRejects.SequenceEqual(fb.MoreRejects)
                            || !ParamsAreSameTypePermutation(fa.Params, fb.Params)
                            || !fa.Capabilities.SequenceEqual(fb.Capabilities, System.StringComparer.Ordinal))
                            return false;
                        break;
                    case TypeAliasDecl ta when db is TypeAliasDecl tb:
                        if (!string.Equals(ta.Name, tb.Name, System.StringComparison.Ordinal)
                            || ta.Visibility != tb.Visibility
                            || !Equals(ta.BaseType, tb.BaseType))
                            return false;
                        break;
                    case ShapeDecl sa when db is ShapeDecl sb:
                        if (!string.Equals(sa.Name, sb.Name, System.StringComparison.Ordinal)
                            || sa.Visibility != sb.Visibility
                            || !sa.TypeParams.SequenceEqual(sb.TypeParams, System.StringComparer.Ordinal)
                            || !sa.Fields.SequenceEqual(sb.Fields)
                            || !sa.TraitImpls.SequenceEqual(sb.TraitImpls)
                            || !sa.Tags.SequenceEqual(sb.Tags)
                            || !string.Equals(sa.Transitions?.TargetField, sb.Transitions?.TargetField, System.StringComparison.Ordinal)
                            || (sa.Transitions is null) != (sb.Transitions is null))
                            return false;
                        break;
                    case EntityDecl ea when db is EntityDecl eb:
                        if (!string.Equals(ea.Name, eb.Name, System.StringComparison.Ordinal)
                            || ea.Visibility != eb.Visibility
                            || !ea.TypeParams.SequenceEqual(eb.TypeParams, System.StringComparer.Ordinal)
                            || !ea.Fields.SequenceEqual(eb.Fields)
                            || !ea.TraitImpls.SequenceEqual(eb.TraitImpls)
                            || !ea.Tags.SequenceEqual(eb.Tags)
                            || (ea.ExplicitIdentityFields is null) != (eb.ExplicitIdentityFields is null)
                            || (ea.ExplicitIdentityFields is not null && !ea.ExplicitIdentityFields.SequenceEqual(eb.ExplicitIdentityFields!, System.StringComparer.Ordinal))
                            || !string.Equals(ea.Transitions?.TargetField, eb.Transitions?.TargetField, System.StringComparison.Ordinal)
                            || (ea.Transitions is null) != (eb.Transitions is null))
                            return false;
                        break;
                    case UnionDecl ua when db is UnionDecl ub:
                        if (!string.Equals(ua.Name, ub.Name, System.StringComparison.Ordinal)
                            || ua.Visibility != ub.Visibility
                            || !ua.TypeParams.SequenceEqual(ub.TypeParams, System.StringComparer.Ordinal)
                            || !ua.Variants.SequenceEqual(ub.Variants)
                            || (ua.Transitions is null) != (ub.Transitions is null))
                            return false;
                        break;
                    default:
                        if (!Equals(da, db)) return false;
                        break;
                }
            }
            return true;
        }

        private static bool ParamsAreSameTypePermutation(IReadOnlyList<ParamDecl> a, IReadOnlyList<ParamDecl> b)
        {
            if (a.Count != b.Count) return false;
            var exact = true;
            for (var i = 0; i < a.Count; i++)
            {
                if (!Equals(a[i], b[i]))
                {
                    exact = false;
                    break;
                }
            }
            if (exact) return true;

            var byName = new Dictionary<string, ParamDecl>(a.Count, System.StringComparer.Ordinal);
            for (var i = 0; i < a.Count; i++)
            {
                if (!Equals(a[i].Type, b[i].Type) || !a[i].Tags.SequenceEqual(b[i].Tags))
                    return false;
                byName[a[i].Name] = a[i];
            }
            for (var i = 0; i < b.Count; i++)
            {
                if (!byName.TryGetValue(b[i].Name, out var orig)
                    || !Equals(orig.Type, b[i].Type)
                    || !orig.Tags.SequenceEqual(b[i].Tags))
                    return false;
            }
            return true;
        }
    }
}
