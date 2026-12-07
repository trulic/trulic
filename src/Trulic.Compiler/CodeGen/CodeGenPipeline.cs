using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;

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
        BranchTableCollector.Begin();
        try
        {
            var sources = new List<(string HintName, string SourceText)>(
                EmitProject(modules, modulePaths, config, computeLogicHashes));
            branchTables = BranchTableCollector.Finish();
            return sources;
        }
        catch
        {
            BranchTableCollector.Finish();
            throw;
        }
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

        return EmitProjectCore(Analysis.TransitionDecoration.Expand(modules), modulePaths, config, computeLogicHashes, mode);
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
        ExpressionEmitter.SetProductionEmit(production);
        if (!production)
            ExpressionEmitter.BeginBranchIdSession();
        try
        {
            return EmitProjectFiles(modules, modulePaths, config, computeLogicHashes, mode);
        }
        finally
        {
            ExpressionEmitter.SetProductionEmit(false);
            if (!production)
                ExpressionEmitter.EndBranchIdSession();
            ExpressionEmitter.ClearRegistries();
            CommonEmitter.ClearEmissionContext();
        }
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
        EmitMode mode)
    {
        var (orderedModules, orderedPaths) = CanonicalOrder(modules, modulePaths);

        var moduleLookup = CSharpEmitter.BuildModuleLookup(orderedModules);
        var eventUnionNames = CSharpEmitter.BuildEventUnionNames(orderedModules);
        var calleeEmits = Analysis.UfcsRewriter.BuildCalleeEmits(orderedModules);
        var emitManifests = mode != EmitMode.Production;
        var targetHashes = emitManifests && computeLogicHashes && orderedModules.Any(ManifestEmitter.HasVerifyRows)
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
                var module = orderedModules[k];
                var sourceFile = orderedPaths[k];
                prepared[k] = CSharpEmitter.Prepare(
                    module, orderedModules, moduleLookup, eventUnionNames, config, sourceFile, calleeEmits);
                if (manifests is not null)
                    manifests[k] = new List<(string HintName, string SourceText)>(
                        ManifestEmitter.Emit(module, orderedModules, sourceFile, config, targetHashes, calleeEmits, prepared[k]));
            });

            for (int k = 0; k < orderedModules.Count; k++)
            {
                var module = orderedModules[k];
                foreach (var (hintName, sourceText) in CSharpEmitter.EmitPrepared(prepared[k]))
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
                var module = orderedModules[k];
                var sourceFile = orderedPaths[k];
                var prep = CSharpEmitter.Prepare(
                    module, orderedModules, moduleLookup, eventUnionNames, config, sourceFile, calleeEmits);

                foreach (var (hintName, sourceText) in CSharpEmitter.EmitPrepared(prep))
                {
                    emitted.Add((module.Name, true, hintName, sourceText));
                    domainHintCounts[hintName] = domainHintCounts.TryGetValue(hintName, out var c) ? c + 1 : 1;
                }

                if (emitManifests)
                    foreach (var (hintName, sourceText) in ManifestEmitter.Emit(module, orderedModules, sourceFile, config, targetHashes, calleeEmits, prep))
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

            var expanded = Analysis.TransitionDecoration.Expand(modules);
            var (orderedModules, orderedPaths) = CanonicalOrder(expanded, modulePaths);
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
            _baselineEventUnionNames = CSharpEmitter.BuildEventUnionNames(_orderedModules);
            _baselineCalleeEmits = Analysis.UfcsRewriter.BuildCalleeEmits(_orderedModules);

            var n = _orderedModules.Length;
            _branchIdStart = new int[n];
            _branchIdEnd = new int[n];
            _domainFiles = new (string HintName, string SourceText)[n][];
            _manifestFiles = new (string HintName, string SourceText)[n][];

            var emitted = new List<(string ModuleName, bool IsDomain, string HintName, string SourceText)>();
            var domainHintCounts = new Dictionary<string, int>(System.StringComparer.Ordinal);

            if (omitInstrumentation)
            {
                ExpressionEmitter.SetProductionEmit(true);
            }
            else
            {
                BranchTableCollector.Begin();
                ExpressionEmitter.BeginBranchIdSession();
            }
            try
            {
                for (var k = 0; k < n; k++)
                {
                    var module = _orderedModules[k];
                    var sourceFile = _orderedPaths[k];
                    _branchIdStart[k] = omitInstrumentation ? 0 : ExpressionEmitter.GetBranchIdCounter();

                    var domains = CSharpEmitter.Emit(
                        module, _orderedModules, _baselineLookup, _baselineEventUnionNames, config, sourceFile, _baselineCalleeEmits).ToArray();
                    _domainFiles[k] = domains;
                    foreach (var (hintName, sourceText) in domains)
                    {
                        emitted.Add((module.Name, true, hintName, sourceText));
                        domainHintCounts[hintName] = domainHintCounts.TryGetValue(hintName, out var c) ? c + 1 : 1;
                    }

                    var manifests = ManifestEmitter.Emit(
                        module, _orderedModules, sourceFile, config, EmptyTargetHashes, _baselineCalleeEmits).ToArray();
                    _manifestFiles[k] = manifests;
                    foreach (var (hintName, sourceText) in manifests)
                        emitted.Add((module.Name, false, hintName, sourceText));

                    _branchIdEnd[k] = omitInstrumentation ? 0 : ExpressionEmitter.GetBranchIdCounter();
                }

                BaselineBranchTables = omitInstrumentation ? EmptyBranchTables : BranchTableCollector.Finish();
            }
            catch
            {
                if (!omitInstrumentation) BranchTableCollector.Finish();
                throw;
            }
            finally
            {
                if (omitInstrumentation)
                    ExpressionEmitter.SetProductionEmit(false);
                else
                    ExpressionEmitter.EndBranchIdSession();
                ExpressionEmitter.ClearRegistries();
                CommonEmitter.ClearEmissionContext();
            }

            BaselineSources = QualifyCollidingHints(emitted, domainHintCounts);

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
        }

        private static List<(string HintName, string SourceText)> EmitProjectWithManifestsNoInstrumentation(
            IReadOnlyList<ModuleDecl> modules,
            IReadOnlyList<string> modulePaths,
            TrulicProjectConfig? config,
            bool computeLogicHashes)
        {
            ExpressionEmitter.SetProductionEmit(true);
            try
            {
                return EmitProjectFiles(modules, modulePaths, config, computeLogicHashes, EmitMode.Verification);
            }
            finally
            {
                ExpressionEmitter.SetProductionEmit(false);
                ExpressionEmitter.ClearRegistries();
                CommonEmitter.ClearEmissionContext();
            }
        }

        private List<(string HintName, string SourceText)> EmitFallback(
            IReadOnlyList<ModuleDecl> modules, IReadOnlyList<string> paths) =>
            _omitInstrumentation
                ? EmitProjectWithManifestsNoInstrumentation(modules, paths, _config, _computeLogicHashes)
                : EmitProjectCore(modules, paths, _config, _computeLogicHashes);

        internal List<(string HintName, string SourceText)> EmitVariant(
            IReadOnlyList<ModuleDecl> variantModules,
            IReadOnlyList<string> variantPaths)
        {
            if (variantModules is null) throw new System.ArgumentNullException(nameof(variantModules));
            if (variantPaths is null) throw new System.ArgumentNullException(nameof(variantPaths));
            if (!_canIncremental || variantModules.Count != _orderedModules.Length)
                return EmitFallback(Analysis.TransitionDecoration.Expand(variantModules), variantPaths);

            var expanded = Analysis.TransitionDecoration.Expand(variantModules);
            var (ordered, paths) = CanonicalOrder(expanded, variantPaths);
            var n = _orderedModules.Length;

            var changed = new List<int>();
            for (var k = 0; k < n; k++)
            {
                if (!string.Equals(ordered[k].Name, _orderedModules[k].Name, System.StringComparison.Ordinal)
                    || !string.Equals(paths[k], _orderedPaths[k], System.StringComparison.Ordinal))
                {
                    return EmitFallback(expanded, variantPaths);
                }

                if (!ReferenceEquals(ordered[k], _orderedModules[k]))
                {
                    if (!SameDeclarationHeaders(_orderedModules[k], ordered[k]))
                        return EmitFallback(expanded, variantPaths);
                    changed.Add(k);
                }
            }

            if (changed.Count == 0)
                return new List<(string HintName, string SourceText)>(BaselineSources);

            var eventUnionNames = CSharpEmitter.BuildEventUnionNames(ordered);
            if (!eventUnionNames.SetEquals(_baselineEventUnionNames!))
                return EmitFallback(expanded, variantPaths);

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

            var calleeEmits = new Dictionary<(string Module, string Function), bool>(_baselineCalleeEmits!.Count);
            foreach (var kv in _baselineCalleeEmits) calleeEmits[kv.Key] = kv.Value;
            foreach (var idx in reEmit)
            {
                var updated = ordered[idx];
                var emitting = Analysis.IntentInferrer.InferEmits(updated, ordered, lookup);
                foreach (var declared in updated.Declarations.OfType<FunctionDecl>())
                    calleeEmits[(updated.Name, declared.Name)] = emitting.ContainsKey(declared.Name);
            }

            var emitted = new List<(string ModuleName, bool IsDomain, string HintName, string SourceText)>(BaselineSources.Count);
            var domainHintCounts = new Dictionary<string, int>(System.StringComparer.Ordinal);

            if (_omitInstrumentation)
                ExpressionEmitter.SetProductionEmit(true);
            else
                ExpressionEmitter.BeginBranchIdSession();
            try
            {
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
                        if (!_omitInstrumentation)
                        {
                            currentBranchId = _branchIdEnd![k];
                            ExpressionEmitter.SetBranchIdCounter(currentBranchId);
                        }
                    }
                    else
                    {
                        if (!_omitInstrumentation)
                            ExpressionEmitter.SetBranchIdCounter(currentBranchId);
                        var sourceFile = paths[k];
                        foreach (var (hintName, sourceText) in CSharpEmitter.Emit(
                            module, ordered, lookup, eventUnionNames, _config, sourceFile, calleeEmits))
                        {
                            emitted.Add((module.Name, true, hintName, sourceText));
                            domainHintCounts[hintName] = domainHintCounts.TryGetValue(hintName, out var c) ? c + 1 : 1;
                        }
                        foreach (var (hintName, sourceText) in ManifestEmitter.Emit(
                            module, ordered, sourceFile, _config, EmptyTargetHashes, calleeEmits))
                        {
                            emitted.Add((module.Name, false, hintName, sourceText));
                        }
                        if (!_omitInstrumentation)
                            currentBranchId = ExpressionEmitter.GetBranchIdCounter();
                    }
                }
            }
            finally
            {
                if (_omitInstrumentation)
                    ExpressionEmitter.SetProductionEmit(false);
                else
                    ExpressionEmitter.EndBranchIdSession();
                ExpressionEmitter.ClearRegistries();
                CommonEmitter.ClearEmissionContext();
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
                            || !fa.Params.SequenceEqual(fb.Params)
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
    }
}
