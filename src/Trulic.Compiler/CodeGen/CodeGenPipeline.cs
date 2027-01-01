using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Config;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Tree;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.CodeGen;

public enum EmitMode
{
    Verification = 0,
    Production = 1,
}

public static class CodeGenPipeline
{
    public static List<(string HintName, string SourceText)> EmitProject(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        out IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables) =>
        EmitProject(modules, modulePaths, config, computeLogicHashes: true, out branchTables);

    internal static List<(string HintName, string SourceText)> EmitProject(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        bool computeLogicHashes,
        out IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables,
        Analysis.ModuleAnalysisSet? precomputedAnalyses = null)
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
            EmitMode.Verification, branches, isProductionEmit: false, keepAllCheckParameters: false,
            emitOnly: null, precomputedAnalyses: precomputedAnalyses);
        branchTables = branches.Tables;
        return sources;
    }

    public static IEnumerable<(string HintName, string SourceText)> EmitProject(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config = null) =>
        EmitProject(modules, modulePaths, config, computeLogicHashes: true, EmitMode.Verification);

    public static IEnumerable<(string HintName, string SourceText)> EmitProject(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        EmitMode mode) =>
        EmitProject(modules, modulePaths, config, computeLogicHashes: mode == EmitMode.Verification, mode);

    /// <summary>Emits only the modules <paramref name="emitOnly"/> names. The other modules are the context they
    /// emit against: the modules of referenced projects, which their own build emits (ADR-0050).</summary>
    public static IEnumerable<(string HintName, string SourceText)> EmitProject(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        EmitMode mode,
        ISet<string>? emitOnly) =>
        EmitProject(modules, modulePaths, config, mode, emitOnly, precomputedAnalyses: null);

    internal static IEnumerable<(string HintName, string SourceText)> EmitProject(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        EmitMode mode,
        ISet<string>? emitOnly,
        Analysis.ModuleAnalysisSet? precomputedAnalyses)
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
            isProductionEmit: production, keepAllCheckParameters: false, emitOnly, precomputedAnalyses);
    }

    internal static IEnumerable<(string HintName, string SourceText)> EmitProject(
        IReadOnlyList<ParsedModule> modules,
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
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        bool computeLogicHashes = false,
        bool omitInstrumentation = false) =>
        new(modules, modulePaths, config, computeLogicHashes, omitInstrumentation);

    private static List<(string HintName, string SourceText)> EmitProjectCore(
        IReadOnlyList<ParsedModule> modules,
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

    private static (List<ParsedModule> Modules, List<string> Paths) CanonicalOrder(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths)
    {
        var order = new int[modules.Count];
        for (int i = 0; i < order.Length; i++) order[i] = i;
        System.Array.Sort(order, (a, b) =>
        {
            var byName = string.CompareOrdinal(modules[a].Name, modules[b].Name);
            return byName != 0 ? byName : string.CompareOrdinal(modulePaths[a], modulePaths[b]);
        });
        var orderedModules = new List<ParsedModule>(modules.Count);
        var orderedPaths = new List<string>(modules.Count);
        foreach (var i in order)
        {
            orderedModules.Add(modules[i]);
            orderedPaths.Add(modulePaths[i]);
        }
        return (orderedModules, orderedPaths);
    }

    internal static IEnumerable<(string HintName, string SourceText)> EmitProject(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        EmitMode mode,
        Analysis.ModuleAnalysisSet? precomputedAnalyses)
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
            isProductionEmit: production, keepAllCheckParameters: false, emitOnly: null, precomputedAnalyses: precomputedAnalyses);
    }

    private static List<(string HintName, string SourceText)> EmitProjectFiles(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        bool computeLogicHashes,
        EmitMode mode,
        BranchTableSession? branches,
        bool isProductionEmit,
        bool keepAllCheckParameters,
        ISet<string>? emitOnly = null,
        Analysis.ModuleAnalysisSet? precomputedAnalyses = null)
    {
        var (orderedModules, orderedPaths) = CanonicalOrder(modules, modulePaths);
        bool Emits(int k) => emitOnly is null || emitOnly.Contains(orderedModules[k].Name);

        var moduleLookup = CSharpEmitter.BuildModuleLookup(orderedModules);
        var analyses = CanReuseAnalyses(precomputedAnalyses, orderedModules)
            ? precomputedAnalyses!
            : Analysis.ModuleAnalysisSet.Build(orderedModules);
        var eventUnionNames = Analysis.IntentInferrer.EventContracts(orderedModules, analyses.For, config);
        var calleeEmits = Analysis.ModuleVisibility.BuildCalleeEmits(orderedModules);
        var emitManifests = mode != EmitMode.Production;
        var targetHashes = emitManifests && computeLogicHashes && orderedModules.Any(ManifestSurface.HasVerifyRows)
            ? Analysis.LogicHasher.ComputeTargetHashes(orderedModules, analyses)
            : EmptyTargetHashes;

        var emitted = new List<(string ModuleName, bool IsDomain, string HintName, string SourceText)>();
        var sharedNamespaces = new Dictionary<string, string>(orderedModules.Count, System.StringComparer.Ordinal);
        foreach (var m in orderedModules)
            if (!sharedNamespaces.ContainsKey(m.Name))
                sharedNamespaces[m.Name] = Naming.EmitNamespaceResolver.Resolve(m, config);
        var supportNamespace = orderedModules.FirstOrDefault(m => emitOnly is null || emitOnly.Contains(m.Name)) is { } owner
            ? sharedNamespaces[owner.Name] : "";
        var sharedEmitContext = Naming.EmitContext.Build(orderedModules);
        var sharedRedactingTags = CSharpEmitter.CollectRedactingTags(orderedModules);
        var sharedGovernors = Analysis.TransitionOwnership.Governors(orderedModules);
        var sharedRejectingFunctions = Analysis.ExternContracts.RejectingFunctions(orderedModules);

        if (orderedModules.Count >= 4)
        {
            var prepared = new CSharpEmitter.PreparedModule[orderedModules.Count];
            var manifests = emitManifests ? new List<(string HintName, string SourceText)>[orderedModules.Count] : null;
            var domainOutputs = branches is null ? new List<(string HintName, string SourceText)>[orderedModules.Count] : null;
            System.Threading.Tasks.Parallel.For(0, orderedModules.Count, k =>
            {
                if (!Emits(k))
                    return;
                var module = orderedModules[k];
                var sourceFile = orderedPaths[k];
                prepared[k] = CSharpEmitter.Prepare(
                    module, orderedModules, moduleLookup, eventUnionNames, config, sourceFile, calleeEmits,
                    precomputedAnalysis: analyses.For(module), foldDecorations: true,
                    precomputedNamespaces: sharedNamespaces,
                    precomputedEmitContext: sharedEmitContext,
                    precomputedRedactingTags: sharedRedactingTags,
                    precomputedGovernors: sharedGovernors,
                    precomputedRejectingFunctions: sharedRejectingFunctions);
                if (domainOutputs is not null)
                    domainOutputs[k] = new List<(string HintName, string SourceText)>(
                        CSharpEmitter.EmitPrepared(prepared[k], supportNamespace, branches: null, isProductionEmit, keepAllCheckParameters, emitVerificationBridge: emitManifests));
                if (manifests is not null)
                    manifests[k] = new List<(string HintName, string SourceText)>(
                        ManifestEmitter.Emit(module, orderedModules, sourceFile, config, targetHashes, prepared[k]));
            });

            for (int k = 0; k < orderedModules.Count; k++)
            {
                if (!Emits(k))
                    continue;
                var module = orderedModules[k];
                var domainList = domainOutputs is not null
                    ? (IEnumerable<(string HintName, string SourceText)>)domainOutputs[k]
                    : CSharpEmitter.EmitPrepared(prepared[k], supportNamespace, branches, isProductionEmit, keepAllCheckParameters, emitVerificationBridge: emitManifests);
                foreach (var (hintName, sourceText) in domainList)
                {
                    emitted.Add((module.Name, true, hintName, sourceText));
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
                    precomputedAnalysis: analyses.For(module), foldDecorations: true,
                    precomputedNamespaces: sharedNamespaces,
                    precomputedEmitContext: sharedEmitContext,
                    precomputedRedactingTags: sharedRedactingTags);

                foreach (var (hintName, sourceText) in CSharpEmitter.EmitPrepared(prep, supportNamespace, branches, isProductionEmit, keepAllCheckParameters, emitVerificationBridge: emitManifests))
                {
                    emitted.Add((module.Name, true, hintName, sourceText));
                }

                if (emitManifests)
                    foreach (var (hintName, sourceText) in ManifestEmitter.Emit(module, orderedModules, sourceFile, config, targetHashes, prep))
                        emitted.Add((module.Name, false, hintName, sourceText));
            }
        }

        return QualifyCollidingHints(emitted);
    }

    private static readonly IReadOnlyDictionary<string, ulong> EmptyTargetHashes =
        new Dictionary<string, ulong>(0);

    private static bool CanReuseAnalyses(Analysis.ModuleAnalysisSet? analyses, List<ParsedModule> orderedModules)
    {
        if (analyses is null || analyses.Modules.Count != orderedModules.Count)
            return false;
        for (var i = 0; i < orderedModules.Count; i++)
            if (analyses.TryFor(orderedModules[i]) is null)
                return false;
        return true;
    }

    /// <summary>Gives each file its own name. A generator refuses two names that differ only in case, and a file system can
    /// keep only one of them.</summary>
    internal static List<(string HintName, string SourceText)> QualifyCollidingHints(
        List<(string ModuleName, bool IsDomain, string HintName, string SourceText)> emitted)
    {
        var uses = new Dictionary<string, int>(System.StringComparer.OrdinalIgnoreCase);
        string? supportNamespace = null;
        var civilTime = false;
        foreach (var (_, isDomain, hintName, source) in emitted)
        {
            if (!isDomain) continue;
            if (hintName is ParserEmitter.SupportHint or ParserEmitter.CivilTimeHint)
            {
                supportNamespace = source;
                civilTime |= hintName == ParserEmitter.CivilTimeHint;
            }
            else
                uses[hintName] = uses.TryGetValue(hintName, out var count) ? count + 1 : 1;
        }
        var taken = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
        var result = new List<(string HintName, string SourceText)>(emitted.Count);
        foreach (var (moduleName, isDomain, hintName, sourceText) in emitted)
        {
            if (isDomain && hintName is ParserEmitter.SupportHint or ParserEmitter.CivilTimeHint)
                continue;
            var qualified = isDomain && uses[hintName] > 1 ? $"{moduleName}.{hintName}" : hintName;
            var name = qualified;
            for (var number = 2; !taken.Add(name); number++)
                name = qualified.Substring(0, qualified.Length - ".g.cs".Length) + $"-{number}.g.cs";
            result.Add((name, sourceText));
        }

        if (supportNamespace is not null)
            result.Add((ParserEmitter.SupportHint, CommonEmitter.WrapInNamespace(supportNamespace, ParserEmitter.EmitSupportClass(civilTime))));
        return result;
    }

    internal sealed class BaselineEmitState
    {
        private readonly TrulicProjectConfig? _config;
        private readonly bool _computeLogicHashes;
        private readonly bool _omitInstrumentation;
        private readonly bool _canIncremental;
        private readonly ParsedModule[] _orderedModules;
        private readonly string _supportNamespace;
        private readonly string[] _orderedPaths;
        private readonly IReadOnlyDictionary<string, ParsedModule>? _baselineLookup;
        private readonly HashSet<string>? _baselineEventUnionNames;
        private readonly IReadOnlyDictionary<(string Module, string Function), bool>? _baselineCalleeEmits;
        private readonly int[]? _branchIdStart;
        private readonly int[]? _branchIdEnd;
        private readonly (string HintName, string SourceText)[][]? _domainFiles;
        private readonly (string HintName, string SourceText)[][]? _manifestFiles;
        private readonly int[][]? _reverseImporters;
        private readonly bool[]? _moduleReachesEmit;

        public List<(string HintName, string SourceText)> BaselineSources { get; }
        public IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> BaselineBranchTables { get; }

        private static readonly IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> EmptyBranchTables =
            new Dictionary<string, IReadOnlyList<EmittedBranchSite>>();

        internal BaselineEmitState(
            IReadOnlyList<ParsedModule> modules,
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
            _supportNamespace = orderedModules.Count == 0 ? "" : Naming.EmitNamespaceResolver.Resolve(orderedModules[0], config);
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
            var baselineAnalyses = Analysis.ModuleAnalysisSet.Build(_orderedModules);
            _baselineEventUnionNames = Analysis.IntentInferrer.EventContracts(_orderedModules, baselineAnalyses.For, config);
            _baselineCalleeEmits = Analysis.ModuleVisibility.BuildCalleeEmits(_orderedModules);

            var n = _orderedModules.Length;
            _branchIdStart = new int[n];
            _branchIdEnd = new int[n];
            _domainFiles = new (string HintName, string SourceText)[n][];
            _manifestFiles = new (string HintName, string SourceText)[n][];

            var emitted = new List<(string ModuleName, bool IsDomain, string HintName, string SourceText)>();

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
                    _domainFiles[k] = CSharpEmitter.EmitPrepared(prep, _supportNamespace, branches: null, isProductionEmit: true, keepAllCheckParameters: true, emitVerificationBridge: true).ToArray();
                    _manifestFiles[k] = ManifestEmitter.Emit(
                        module, _orderedModules, sourceFile, config, EmptyTargetHashes, prep).ToArray();
                });
                for (var k = 0; k < n; k++)
                {
                    var module = _orderedModules[k];
                    foreach (var (hintName, sourceText) in _domainFiles[k])
                    {
                        emitted.Add((module.Name, true, hintName, sourceText));
                    }
                    foreach (var (hintName, sourceText) in _manifestFiles[k])
                    {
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
                    var domains = CSharpEmitter.EmitPrepared(prep, _supportNamespace, branches, isProductionEmit: omitInstrumentation, keepAllCheckParameters: omitInstrumentation, emitVerificationBridge: true).ToArray();
                    _domainFiles[k] = domains;
                    foreach (var (hintName, sourceText) in domains)
                    {
                        emitted.Add((module.Name, true, hintName, sourceText));
                    }

                    var manifests = ManifestEmitter.Emit(
                        module, _orderedModules, sourceFile, config, EmptyTargetHashes, prep).ToArray();
                    _manifestFiles[k] = manifests;
                    foreach (var (hintName, sourceText) in manifests)
                    {
                        emitted.Add((module.Name, false, hintName, sourceText));
                    }

                    _branchIdEnd[k] = branches?.BranchIdCounter ?? 0;
                }

                BaselineBranchTables = branches?.Tables ?? EmptyBranchTables;
            }

            BaselineSources = QualifyCollidingHints(emitted);

            var importers = new List<int>[n];
            for (var i = 0; i < n; i++) importers[i] = new List<int>();
            for (var i = 0; i < n; i++)
            {
                if (_orderedModules[i].SyntaxTree is not { } importTree
                    || ModuleSyntax.Of(importTree) is not { } importSyntax)
                    continue;
                foreach (var import in importSyntax.Imports)
                {
                    if (import.ModulePath is { } importPath
                        && indexByName.TryGetValue(importPath, out var targetIdx) && targetIdx != i)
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
            IReadOnlyList<ParsedModule> modules,
            IReadOnlyList<string> modulePaths,
            TrulicProjectConfig? config,
            bool computeLogicHashes) =>
            EmitProjectFiles(modules, modulePaths, config, computeLogicHashes, EmitMode.Verification,
                branches: null, isProductionEmit: true, keepAllCheckParameters: true);

        private List<(string HintName, string SourceText)> EmitFallback(
            IReadOnlyList<ParsedModule> modules, IReadOnlyList<string> paths) =>
            _omitInstrumentation
                ? EmitProjectWithManifestsNoInstrumentation(modules, paths, _config, _computeLogicHashes)
                : EmitProjectCore(modules, paths, _config, _computeLogicHashes);

        private static bool ContainsEmitStatement(ParsedModule module) =>
            module.SyntaxTree is not { } tree || !ReferenceEquals(tree.Module, module)
            || tree.Root.DescendantNodesAndSelf().Any(static n => n.Kind == SyntaxKind.EmitStatement);

        internal List<(string HintName, string SourceText)> EmitVariant(
            IReadOnlyList<ParsedModule> variantModules,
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
                eventUnionNames = Analysis.IntentInferrer.EventContracts(ordered, m => Analysis.ModuleAnalysis.Build(m, ordered), _config);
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

            var lookup = new Dictionary<string, ParsedModule>(n, System.StringComparer.Ordinal);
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
                        prep, _supportNamespace, branches, isProductionEmit: _omitInstrumentation, keepAllCheckParameters: _omitInstrumentation, emitVerificationBridge: true))
                    {
                        emitted.Add((module.Name, true, hintName, sourceText));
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

            return QualifyCollidingHints(emitted);
        }

        private static bool SameDeclarationHeaders(ParsedModule a, ParsedModule b)
        {
            if (a.SyntaxTree is not { } treeA || !ReferenceEquals(treeA.Module, a)
                || b.SyntaxTree is not { } treeB || !ReferenceEquals(treeB.Module, b)
                || ModuleSyntax.Of(treeA) is not { } ma
                || ModuleSyntax.Of(treeB) is not { } mb)
                return false;

            if (ma.IsExtern != mb.IsExtern
                || ma.Imports.Count != mb.Imports.Count
                || ma.ImplPaths.Count != mb.ImplPaths.Count
                || ma.Declarations.Count != mb.Declarations.Count)
                return false;

            for (var i = 0; i < ma.Imports.Count; i++)
            {
                var ia = ma.Imports[i];
                var ib = mb.Imports[i];
                if (!string.Equals(ia.ModulePath, ib.ModulePath, System.StringComparison.Ordinal)
                    || !string.Equals(ia.Alias, ib.Alias, System.StringComparison.Ordinal)
                    || !ia.TypeList.SequenceEqual(ib.TypeList, System.StringComparer.Ordinal))
                    return false;
            }

            for (var i = 0; i < ma.ImplPaths.Count; i++)
                if (!string.Equals(ma.ImplPaths[i], mb.ImplPaths[i], System.StringComparison.Ordinal))
                    return false;

            for (var i = 0; i < ma.Declarations.Count; i++)
            {
                var da = ma.Declarations[i];
                var db = mb.Declarations[i];
                if (da.Node.Kind != db.Node.Kind)
                    return false;
                switch (da)
                {
                    case FunctionDeclarationSyntax fa when db is FunctionDeclarationSyntax fb:
                        if (!string.Equals(fa.Name, fb.Name, System.StringComparison.Ordinal)
                            || fa.FunctionKind != fb.FunctionKind
                            || fa.Visibility != fb.Visibility
                            || !SameTokens(fa.ReturnType?.Node, fb.ReturnType?.Node)
                            || !SameTokens(fa.Rejects?.Node, fb.Rejects?.Node)
                            || !SameViews(fa.MoreRejects, fb.MoreRejects)
                            || !ParamsAreSameTypePermutation(fa.Params, fb.Params)
                            || !fa.Capabilities.SequenceEqual(fb.Capabilities, System.StringComparer.Ordinal))
                            return false;
                        break;
                    case TypeAliasDeclarationSyntax ta when db is TypeAliasDeclarationSyntax tb:
                        if (!string.Equals(ta.Name, tb.Name, System.StringComparison.Ordinal)
                            || ta.Visibility != tb.Visibility
                            || !SameTokens(ta.BaseType?.Node, tb.BaseType?.Node))
                            return false;
                        break;
                    case ShapeDeclarationSyntax sa when db is ShapeDeclarationSyntax sb:
                        if (!string.Equals(sa.Name, sb.Name, System.StringComparison.Ordinal)
                            || sa.Visibility != sb.Visibility
                            || !sa.TypeParams.SequenceEqual(sb.TypeParams, System.StringComparer.Ordinal)
                            || !SameViews(sa.Fields, sb.Fields)
                            || !SameViews(sa.TraitImpls, sb.TraitImpls)
                            || !SameViews(sa.Tags, sb.Tags)
                            || !string.Equals(sa.Transitions?.TargetField, sb.Transitions?.TargetField, System.StringComparison.Ordinal)
                            || (sa.Transitions is null) != (sb.Transitions is null))
                            return false;
                        break;
                    case EntityDeclarationSyntax ea when db is EntityDeclarationSyntax eb:
                        if (!string.Equals(ea.Name, eb.Name, System.StringComparison.Ordinal)
                            || ea.Visibility != eb.Visibility
                            || !ea.TypeParams.SequenceEqual(eb.TypeParams, System.StringComparer.Ordinal)
                            || !SameViews(ea.Fields, eb.Fields)
                            || !SameViews(ea.TraitImpls, eb.TraitImpls)
                            || !SameViews(ea.Tags, eb.Tags)
                            || (ea.ExplicitIdentityFields is null) != (eb.ExplicitIdentityFields is null)
                            || (ea.ExplicitIdentityFields is not null && !ea.ExplicitIdentityFields.SequenceEqual(eb.ExplicitIdentityFields!, System.StringComparer.Ordinal))
                            || !string.Equals(ea.Transitions?.TargetField, eb.Transitions?.TargetField, System.StringComparison.Ordinal)
                            || (ea.Transitions is null) != (eb.Transitions is null))
                            return false;
                        break;
                    case UnionDeclarationSyntax ua when db is UnionDeclarationSyntax ub:
                        if (!string.Equals(ua.Name, ub.Name, System.StringComparison.Ordinal)
                            || ua.Visibility != ub.Visibility
                            || !ua.TypeParams.SequenceEqual(ub.TypeParams, System.StringComparer.Ordinal)
                            || !SameViews(ua.Variants, ub.Variants)
                            || !SameViews(ua.TypeCases, ub.TypeCases)
                            || (ua.Transitions is null) != (ub.Transitions is null))
                            return false;
                        break;
                    default:
                        if (!SameTokens(da.Node, db.Node))
                            return false;
                        break;
                }
            }
            return true;
        }

        private static bool ParamsAreSameTypePermutation(IReadOnlyList<ParameterSyntax> a, IReadOnlyList<ParameterSyntax> b)
        {
            if (a.Count != b.Count)
                return false;
            var exact = true;
            for (var i = 0; i < a.Count; i++)
            {
                if (!SameTokens(a[i].Node, b[i].Node))
                {
                    exact = false;
                    break;
                }
            }
            if (exact)
                return true;

            var byName = new Dictionary<string, ParameterSyntax>(a.Count, System.StringComparer.Ordinal);
            for (var i = 0; i < a.Count; i++)
            {
                if (a[i].Name is not { } nameA
                    || !SameTokens(a[i].Type?.Node, b[i].Type?.Node)
                    || !SameViews(a[i].Tags, b[i].Tags))
                    return false;
                byName[nameA] = a[i];
            }
            for (var i = 0; i < b.Count; i++)
            {
                if (b[i].Name is not { } nameB
                    || !byName.TryGetValue(nameB, out var orig)
                    || !SameTokens(orig.Type?.Node, b[i].Type?.Node)
                    || !SameViews(orig.Tags, b[i].Tags))
                    return false;
            }
            return true;
        }

        private static bool SameViews<T>(IReadOnlyList<T> a, IReadOnlyList<T> b) where T : SyntaxView
        {
            if (a.Count != b.Count)
                return false;
            for (var i = 0; i < a.Count; i++)
                if (!SameTokens(a[i].Node, b[i].Node))
                    return false;
            return true;
        }

        private static bool SameTokens(SyntaxNode? a, SyntaxNode? b)
        {
            if (a is null || b is null)
                return a is null && b is null;
            using var ea = SignificantTokens(a).GetEnumerator();
            using var eb = SignificantTokens(b).GetEnumerator();
            while (true)
            {
                var hasA = ea.MoveNext();
                var hasB = eb.MoveNext();
                if (!hasA || !hasB)
                    return hasA == hasB;
                if (ea.Current.Kind != eb.Current.Kind
                    || !string.Equals(ea.Current.Value, eb.Current.Value, System.StringComparison.Ordinal))
                    return false;
            }
        }

        private static IEnumerable<SyntaxToken> SignificantTokens(SyntaxNode node) =>
            node.DescendantTokens().Where(static t => t.Kind != TokenKind.Newline);
    }
}
