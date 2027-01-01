using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;
using Trulic.Compiler.Syntax.Views;

namespace Trulic.Compiler.CodeGen;

/// <summary>
/// Incremental per-component analysis and emission for multi-file projects (such as the source generator).
/// Partitions modules into connected components by module name and imports, caching unchanged components
/// weakly by their immutable <see cref="ParsedModule"/> references, and applying single-function-body
/// incremental updates within a multi-module component when possible.
/// </summary>
internal static class IncrementalProjectPipeline
{
    private const int CacheEntriesPerHead = 4;
    private static readonly ConditionalWeakTable<ParsedModule, List<ComponentCache>> ExactCache = new();
    private static readonly ConditionalWeakTable<ParsedModule, List<ComponentCache>> BaselineByTailCache = new();

    internal sealed class Plan
    {
        internal required IReadOnlyList<ParsedModule> ModulesToEmit { get; init; }
        internal required IReadOnlyList<ModuleDiagnostic> ModuleDiagnostics { get; init; }
        internal required IReadOnlyList<string> ModulePaths { get; init; }
        internal required TrulicProjectConfig? Config { get; init; }
        internal required EmitMode Mode { get; init; }
        internal AnalysisResult? FallbackAnalysis { get; init; }
        internal ComponentCache[]? Components { get; init; }
    }

    internal readonly record struct BranchIdSlot(int Offset, int Length, int RelativeId);

    internal sealed record CachedDomainFile(string HintName, string SourceText, BranchIdSlot[]? BranchSlots);

    internal sealed record DomainEmitSnapshot(string SupportNamespace, CachedDomainFile[] Files, int BranchIdStart, int BranchIdCount, bool CanRebase);

    internal sealed class ModuleEmitCache
    {
        internal required CSharpEmitter.PreparedModule Prepared { get; init; }
        internal required ManifestEmitter.EmittedManifest[] ManifestFiles { get; init; }
        private DomainEmitSnapshot? _domainSnapshot;

        internal DomainEmitSnapshot? TryGetDomainSnapshot() =>
            System.Threading.Volatile.Read(ref _domainSnapshot);

        internal void PublishDomainSnapshot(DomainEmitSnapshot snapshot, DomainEmitSnapshot? expected = null) =>
            System.Threading.Interlocked.CompareExchange(ref _domainSnapshot, snapshot, expected);
    }

    internal sealed class ComponentEmitCache
    {
        internal required ModuleEmitCache[] Modules { get; init; }
        internal required IReadOnlyDictionary<string, ulong> TargetHashes { get; init; }
        internal required LogicHasher.DeclContribution[][]? PerModuleContributions { get; init; }
        internal required IReadOnlyDictionary<string, ParsedModule> Lookup { get; init; }
        internal required HashSet<string> EventUnionNames { get; init; }
        internal required IReadOnlyDictionary<(string Module, string Function), bool> CalleeEmits { get; init; }
    }

    internal sealed class ComponentCache
    {
        internal required ParsedModule[] Modules { get; init; }
        internal required string[] Paths { get; init; }
        internal required TrulicProjectConfig? Config { get; init; }
        internal required string? ConfigDirectory { get; init; }
        internal required EmitMode Mode { get; init; }
        internal required IReadOnlyList<ModuleDiagnostic> Diagnostics { get; init; }
        internal required bool HasErrors { get; init; }
        internal AnalysisResult? FullAnalysis { get; init; }
        internal IncrementalPending? Incremental { get; init; }

        private readonly object _emitGate = new();
        private ComponentEmitCache? _emit;
        private IncrementalAnalysis? _incrementalScope;

        internal ComponentEmitCache? TryGetEmit() => System.Threading.Volatile.Read(ref _emit);

        internal IncrementalAnalysis? GetOrCreateIncrementalScope()
        {
            if (HasErrors || FullAnalysis is null || Modules.Length < 2)
                return null;
            if (System.Threading.Volatile.Read(ref _incrementalScope) is { } existing)
                return existing;
            var built = IncrementalAnalysis.FromBaseline(Modules, Config, FullAnalysis);
            return System.Threading.Interlocked.CompareExchange(ref _incrementalScope, built, null) ?? built;
        }

        internal ComponentEmitCache EnsurePrepared(bool computeLogicHashes)
        {
            if (System.Threading.Volatile.Read(ref _emit) is { } existing)
                return existing;
            lock (_emitGate)
            {
                if (_emit is not null)
                    return _emit;
                var built = BuildEmitCache(computeLogicHashes);
                System.Threading.Volatile.Write(ref _emit, built);
                return built;
            }
        }

        private ComponentEmitCache BuildEmitCache(bool computeLogicHashes)
        {
            var emitManifests = Mode != EmitMode.Production;
            if (Incremental is { } inc && inc.Baseline.TryGetEmit() is { } baseEmit)
            {
                return BuildIncrementalEmitCache(inc, baseEmit, emitManifests, computeLogicHashes);
            }

            var lookup = CSharpEmitter.BuildModuleLookup(Modules);
            var analyses = FullAnalysis?.Analyses is { } existingAnalyses && CanReuse(existingAnalyses, Modules)
                ? existingAnalyses
                : ModuleAnalysisSet.Build(Modules);
            var eventUnionNames = IntentInferrer.EventContracts(Modules, analyses.For, Config);
            var calleeEmits = ModuleVisibility.BuildCalleeEmits(Modules);

            IReadOnlyDictionary<string, ulong> targetHashes;
            LogicHasher.DeclContribution[][]? perModule = null;
            if (emitManifests && computeLogicHashes && Modules.Any(ManifestSurface.HasVerifyRows))
            {
                (targetHashes, perModule) = LogicHasher.ComputeTargetHashesWithContributions(Modules, analyses);
            }
            else
            {
                targetHashes = EmptyHashes;
            }

            var sharedNamespaces = new Dictionary<string, string>(Modules.Length, StringComparer.Ordinal);
            foreach (var m in Modules)
                if (!sharedNamespaces.ContainsKey(m.Name))
                    sharedNamespaces[m.Name] = EmitNamespaceResolver.Resolve(m, Config);
            var sharedEmitContext = EmitContext.Build(Modules);
            var sharedRedactingTags = CSharpEmitter.CollectRedactingTags(Modules);
            var sharedGovernors = TransitionOwnership.Governors(Modules);
            var sharedRejectingFunctions = ExternContracts.RejectingFunctions(Modules);

            var moduleCaches = new ModuleEmitCache[Modules.Length];
            if (Modules.Length >= 4)
            {
                Parallel.For(0, Modules.Length, k =>
                {
                    moduleCaches[k] = PrepareOne(
                        k, lookup, analyses.For(Modules[k]), eventUnionNames, calleeEmits, targetHashes, emitManifests,
                        sharedNamespaces, sharedEmitContext, sharedRedactingTags, sharedGovernors, sharedRejectingFunctions);
                });
            }
            else
            {
                for (var k = 0; k < Modules.Length; k++)
                {
                    moduleCaches[k] = PrepareOne(
                        k, lookup, analyses.For(Modules[k]), eventUnionNames, calleeEmits, targetHashes, emitManifests,
                        sharedNamespaces, sharedEmitContext, sharedRedactingTags, sharedGovernors, sharedRejectingFunctions);
                }
            }

            return new ComponentEmitCache
            {
                Modules = moduleCaches,
                TargetHashes = targetHashes,
                PerModuleContributions = perModule,
                Lookup = lookup,
                EventUnionNames = eventUnionNames,
                CalleeEmits = calleeEmits,
            };
        }

        private ComponentEmitCache BuildIncrementalEmitCache(
            IncrementalPending inc,
            ComponentEmitCache baseEmit,
            bool emitManifests,
            bool computeLogicHashes)
        {
            var changedIdx = inc.ChangedIndex;
            var changedMod = Modules[changedIdx];
            var lookup = new Dictionary<string, ParsedModule>(baseEmit.Lookup.Count, StringComparer.Ordinal);
            foreach (var kv in baseEmit.Lookup) lookup[kv.Key] = kv.Value;
            lookup[changedMod.Name] = changedMod;

            var changedAnalysis = ModuleAnalysis.Build(changedMod, Modules);

            IReadOnlyDictionary<string, ulong> targetHashes;
            LogicHasher.DeclContribution[][]? perModule = null;
            if (emitManifests && computeLogicHashes && baseEmit.PerModuleContributions is not null)
            {
                (targetHashes, perModule) = LogicHasher.ComputeTargetHashesForSingleBodyEdit(
                    Modules, changedIdx, changedAnalysis, baseEmit.PerModuleContributions);
            }
            else if (emitManifests && computeLogicHashes && Modules.Any(ManifestSurface.HasVerifyRows))
            {
                var analyses = ModuleAnalysisSet.Build(Modules);
                (targetHashes, perModule) = LogicHasher.ComputeTargetHashesWithContributions(Modules, analyses);
            }
            else
            {
                targetHashes = EmptyHashes;
            }

            var moduleCaches = new ModuleEmitCache[Modules.Length];
            // The generated code of a decorating block states the lines of the union's transitions.
            var decorators = new HashSet<ParsedModule>(changedAnalysis.TransitionFold.Unions
                .SelectMany(union => union.Decorations)
                .Where(decoration => ReferenceEquals(decoration.Governor.UnionModule, changedMod))
                .Select(decoration => decoration.Governor.Module));

            for (var k = 0; k < Modules.Length; k++)
            {
                if (k == changedIdx || decorators.Contains(Modules[k]))
                {
                    var analysis = k == changedIdx
                        ? changedAnalysis
                        : ModuleAnalysis.Build(Modules[k], Modules, changedAnalysis.TransitionFold);
                    moduleCaches[k] = PrepareOne(
                        k, lookup, analysis, baseEmit.EventUnionNames, baseEmit.CalleeEmits, targetHashes, emitManifests);
                    continue;
                }
                var prevMod = baseEmit.Modules[k];
                var manifestFiles = prevMod.ManifestFiles;
                if (emitManifests && manifestFiles.Length > 0 && ModuleHashesChanged(Modules[k], baseEmit.TargetHashes, targetHashes))
                {
                    var patched = new ManifestEmitter.EmittedManifest[manifestFiles.Length];
                    for (var m = 0; m < manifestFiles.Length; m++)
                        patched[m] = ManifestEmitter.PatchHashes(manifestFiles[m], targetHashes);
                    manifestFiles = patched;
                }
                var reused = new ModuleEmitCache
                {
                    Prepared = prevMod.Prepared,
                    ManifestFiles = manifestFiles,
                };
                if (prevMod.TryGetDomainSnapshot() is { } prevSnapshot)
                    reused.PublishDomainSnapshot(prevSnapshot);
                moduleCaches[k] = reused;
            }

            return new ComponentEmitCache
            {
                Modules = moduleCaches,
                TargetHashes = targetHashes,
                PerModuleContributions = perModule,
                Lookup = lookup,
                EventUnionNames = baseEmit.EventUnionNames,
                CalleeEmits = baseEmit.CalleeEmits,
            };
        }

        private ModuleEmitCache PrepareOne(
            int k,
            IReadOnlyDictionary<string, ParsedModule> lookup,
            ModuleAnalysis analysis,
            HashSet<string> eventUnionNames,
            IReadOnlyDictionary<(string Module, string Function), bool> calleeEmits,
            IReadOnlyDictionary<string, ulong> targetHashes,
            bool emitManifests,
            Dictionary<string, string>? precomputedNamespaces = null,
            EmitContext? precomputedEmitContext = null,
            HashSet<string>? precomputedRedactingTags = null,
            IReadOnlyDictionary<string, IReadOnlyList<TransitionOwnership.Governor>>? precomputedGovernors = null,
            Dictionary<string, string>? precomputedRejectingFunctions = null)
        {
            var module = Modules[k];
            var sourceFile = Paths[k];
            var prep = CSharpEmitter.Prepare(
                module, Modules, lookup, eventUnionNames, Config, sourceFile, calleeEmits,
                precomputedAnalysis: analysis, foldDecorations: true,
                precomputedNamespaces: precomputedNamespaces,
                precomputedEmitContext: precomputedEmitContext,
                precomputedRedactingTags: precomputedRedactingTags,
                precomputedGovernors: precomputedGovernors,
                precomputedRejectingFunctions: precomputedRejectingFunctions);
            var manifests = emitManifests
                ? ManifestEmitter.EmitWithHashSlots(module, Modules, sourceFile, Config, targetHashes, prep)
                : Array.Empty<ManifestEmitter.EmittedManifest>();
            return new ModuleEmitCache
            {
                Prepared = prep,
                ManifestFiles = manifests,
            };
        }

        private static bool ModuleHashesChanged(
            ParsedModule module,
            IReadOnlyDictionary<string, ulong> previous,
            IReadOnlyDictionary<string, ulong> current)
        {
            var prefix = module.Name + ".";
            var checkPrefix = "check:" + module.Name + ".";
            foreach (var kv in current)
            {
                if (!kv.Key.StartsWith(prefix, StringComparison.Ordinal)
                    && !kv.Key.StartsWith(checkPrefix, StringComparison.Ordinal))
                    continue;
                if (!previous.TryGetValue(kv.Key, out var oldHash) || oldHash != kv.Value)
                    return true;
            }
            return false;
        }
    }

    internal sealed record IncrementalPending(ComponentCache Baseline, int ChangedIndex);

    private static readonly IReadOnlyDictionary<string, ulong> EmptyHashes =
        new Dictionary<string, ulong>(0, StringComparer.Ordinal);

    internal static Plan Analyze(
        IReadOnlyList<ParsedModule> parsedModules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        string? configDirectory,
        EmitMode mode)
    {
        if (parsedModules.Count == 0)
        {
            return new Plan
            {
                ModulesToEmit = parsedModules,
                ModuleDiagnostics = Array.Empty<ModuleDiagnostic>(),
                ModulePaths = modulePaths,
                Config = config,
                Mode = mode,
                Components = Array.Empty<ComponentCache>(),
            };
        }

        var (resolvedModules, identityDiagnostics) = SemanticAnalyzer.ResolveIdentities(
            parsedModules, modulePaths, config, configDirectory, projects: null);

        if (identityDiagnostics.Count > 0 || resolvedModules.Any(DecisionIndex.MayHaveDecisions) || !CanPartitionSafely(resolvedModules))
        {
            return FullPlan(parsedModules, modulePaths, config, configDirectory, mode);
        }

        var groups = PartitionIntoComponents(resolvedModules, modulePaths);
        var components = new ComponentCache[groups.Count];

        // Resolve cache hits first, collect misses for optional parallel analysis.
        List<int>? coldMisses = null;
        for (var c = 0; c < groups.Count; c++)
        {
            var (compModules, compPaths) = groups[c];
            if (TryGetExactCache(compModules, compPaths, config, configDirectory, mode) is { } hit)
            {
                components[c] = hit;
                continue;
            }

            if (compModules.Length >= 2
                && TryAnalyzeIncremental(compModules, compPaths, config, configDirectory, mode) is { } incCache)
            {
                components[c] = incCache;
                StoreExactCache(incCache);
                continue;
            }

            coldMisses ??= new List<int>();
            coldMisses.Add(c);
        }

        if (coldMisses is not null)
        {
            if (coldMisses.Count >= 4)
            {
                Parallel.ForEach(coldMisses, c =>
                {
                    var (compModules, compPaths) = groups[c];
                    components[c] = AnalyzeColdComponent(compModules, compPaths, config, configDirectory, mode);
                });
            }
            else
            {
                for (var i = 0; i < coldMisses.Count; i++)
                {
                    var c = coldMisses[i];
                    var (compModules, compPaths) = groups[c];
                    components[c] = AnalyzeColdComponent(compModules, compPaths, config, configDirectory, mode);
                }
            }

            for (var i = 0; i < coldMisses.Count; i++)
            {
                var cache = components[coldMisses[i]];
                StoreExactCache(cache);
                if (!cache.HasErrors && cache.Modules.Length >= 2)
                    StoreBaselineByTail(cache);
            }
        }

        // An error can name a declaration of a module that the component does not import.
        if (components.Length > 1 && components.Any(component => component.HasErrors))
        {
            return FullPlan(parsedModules, modulePaths, config, configDirectory, mode);
        }

        var allDiagnostics = new List<ModuleDiagnostic>();
        for (var c = 0; c < components.Length; c++)
        {
            var diags = components[c].Diagnostics;
            if (diags.Count > 0)
                allDiagnostics.AddRange(diags);
        }

        // Cross-component emit namespace collision check (only when two different components share an emit namespace).
        if (components.Length > 1 && HasCrossComponentNamespaceOverlap(components, config))
        {
            var existingCross = new HashSet<(string? Module, SourceLocation Loc, string Message)>();
            for (var i = 0; i < allDiagnostics.Count; i++)
                if (allDiagnostics[i].Diagnostic.Code == DiagnosticCodes.CrossModuleTypeCollision)
                    existingCross.Add((allDiagnostics[i].ModuleName, allDiagnostics[i].Diagnostic.Location, allDiagnostics[i].Diagnostic.Message));

            foreach (var diag in EmitNamespaceCollisionAnalyzer.Analyze(resolvedModules, config))
            {
                if (diag.Diagnostic.Code == DiagnosticCodes.CrossModuleTypeCollision
                    && existingCross.Add((diag.ModuleName, diag.Diagnostic.Location, diag.Diagnostic.Message)))
                {
                    allDiagnostics.Add(diag);
                }
            }
        }

        return new Plan
        {
            ModulesToEmit = resolvedModules,
            ModuleDiagnostics = allDiagnostics,
            ModulePaths = modulePaths,
            Config = config,
            Mode = mode,
            Components = components,
        };
    }

    private static Plan FullPlan(
        IReadOnlyList<ParsedModule> parsedModules,
        IReadOnlyList<string> modulePaths,
        TrulicProjectConfig? config,
        string? configDirectory,
        EmitMode mode)
    {
        var full = SemanticAnalyzer.Analyze(parsedModules, config, modulePaths, configDirectory);
        return new Plan
        {
            ModulesToEmit = full.Modules,
            ModuleDiagnostics = full.ModuleDiagnostics,
            ModulePaths = modulePaths,
            Config = config,
            Mode = mode,
            FallbackAnalysis = full,
        };
    }

    internal static IReadOnlyList<(string HintName, string SourceText)> Emit(Plan plan)
    {
        if (plan.FallbackAnalysis is { } fallback)
        {
            return CodeGenPipeline.EmitProject(
                plan.ModulesToEmit, plan.ModulePaths, plan.Config, plan.Mode, fallback.Analyses).ToList();
        }

        var components = plan.Components!;
        if (components.Length == 0)
            return Array.Empty<(string HintName, string SourceText)>();

        var isProduction = plan.Mode == EmitMode.Production;
        var computeLogicHashes = !isProduction;

        // Prepare any un-prepared components (in parallel when >= 4 need preparation).
        List<ComponentCache>? toPrepare = null;
        for (var c = 0; c < components.Length; c++)
        {
            if (components[c].TryGetEmit() is null)
            {
                toPrepare ??= new List<ComponentCache>();
                toPrepare.Add(components[c]);
            }
        }
        if (toPrepare is not null)
        {
            if (toPrepare.Count >= 4)
            {
                Parallel.ForEach(toPrepare, comp => comp.EnsurePrepared(computeLogicHashes));
            }
            else
            {
                for (var i = 0; i < toPrepare.Count; i++)
                    toPrepare[i].EnsurePrepared(computeLogicHashes);
            }
        }

        // Build global canonical order matching CodeGenPipeline.CanonicalOrder.
        var totalModules = plan.ModulesToEmit.Count;
        var globalOrder = new (ComponentCache Comp, int LocalIndex, ParsedModule Module, string Path)[totalModules];
        var pos = 0;
        for (var c = 0; c < components.Length; c++)
        {
            var comp = components[c];
            for (var k = 0; k < comp.Modules.Length; k++)
                globalOrder[pos++] = (comp, k, comp.Modules[k], comp.Paths[k]);
        }
        Array.Sort(globalOrder, static (a, b) =>
        {
            var byName = string.CompareOrdinal(a.Module.Name, b.Module.Name);
            return byName != 0 ? byName : string.CompareOrdinal(a.Path, b.Path);
        });

        var branches = isProduction ? null : new BranchTableSession(collectTables: false, branchIdSessionActive: true);
        var currentBranchId = 0;
        var emitted = new List<(string ModuleName, bool IsDomain, string HintName, string SourceText)>(totalModules * 4);

        var supportNamespace = EmitNamespaceResolver.Resolve(globalOrder[0].Module, plan.Config);
        for (var i = 0; i < globalOrder.Length; i++)
        {
            var (comp, localIndex, module, _) = globalOrder[i];
            var emitCache = comp.TryGetEmit()!;
            var modEmit = emitCache.Modules[localIndex];

            var previous = modEmit.TryGetDomainSnapshot();
            var snapshot = previous?.SupportNamespace == supportNamespace ? previous : null;
            if (snapshot is not null && (isProduction || currentBranchId == snapshot.BranchIdStart || snapshot.BranchIdCount == 0))
            {
                for (var d = 0; d < snapshot.Files.Length; d++)
                {
                    var file = snapshot.Files[d];
                    emitted.Add((module.Name, true, file.HintName, file.SourceText));
                }
                if (!isProduction)
                {
                    currentBranchId += snapshot.BranchIdCount;
                    branches!.BranchIdCounter = currentBranchId;
                }
            }
            else if (snapshot is not null && !isProduction && snapshot.CanRebase)
            {
                var baseStart = currentBranchId;
                for (var d = 0; d < snapshot.Files.Length; d++)
                {
                    var file = snapshot.Files[d];
                    var text = file.BranchSlots is { Length: > 0 } slots
                        ? RebaseBranchIds(file.SourceText, slots, baseStart)
                        : file.SourceText;
                    emitted.Add((module.Name, true, file.HintName, text));
                }
                currentBranchId = baseStart + snapshot.BranchIdCount;
                branches!.BranchIdCounter = currentBranchId;
            }
            else
            {
                var startBranchId = currentBranchId;
                if (branches is not null)
                    branches.BranchIdCounter = startBranchId;
                var builtFiles = new List<CachedDomainFile>();
                var canRebase = !isProduction;
                foreach (var (hintName, sourceText) in CSharpEmitter.EmitPrepared(
                    modEmit.Prepared, supportNamespace,
                    branches,
                    isProductionEmit: isProduction,
                    keepAllCheckParameters: false,
                    emitVerificationBridge: !isProduction))
                {
                    var fileEndBranchId = branches?.BranchIdCounter ?? 0;
                    BranchIdSlot[]? slots = null;
                    if (!isProduction)
                    {
                        if (fileEndBranchId == currentBranchId)
                        {
                            slots = Array.Empty<BranchIdSlot>();
                        }
                        else if (canRebase)
                        {
                            slots = FindBranchIdSlots(sourceText, startBranchId, currentBranchId, fileEndBranchId);
                            if (slots is null)
                                canRebase = false;
                        }
                        currentBranchId = fileEndBranchId;
                    }
                    builtFiles.Add(new CachedDomainFile(hintName, sourceText, slots));
                    emitted.Add((module.Name, true, hintName, sourceText));
                }
                if (snapshot is null)
                {
                    modEmit.PublishDomainSnapshot(
                        new DomainEmitSnapshot(supportNamespace, builtFiles.ToArray(), startBranchId, currentBranchId - startBranchId, canRebase),
                        expected: previous);
                }
            }

            var manifests = modEmit.ManifestFiles;
            for (var m = 0; m < manifests.Length; m++)
            {
                var manifest = manifests[m];
                emitted.Add((module.Name, false, manifest.HintName, manifest.SourceText));
            }
        }

        return CodeGenPipeline.QualifyCollidingHints(emitted);
    }

    private static string RebaseBranchIds(string source, BranchIdSlot[] slots, int newModuleBranchStart)
    {
        var sb = new StringBuilder(source.Length + slots.Length * 2);
        var cursor = 0;
        for (var i = 0; i < slots.Length; i++)
        {
            var slot = slots[i];
            sb.Append(source, cursor, slot.Offset - cursor);
            sb.Append((newModuleBranchStart + slot.RelativeId).ToString(CultureInfo.InvariantCulture));
            cursor = slot.Offset + slot.Length;
        }
        sb.Append(source, cursor, source.Length - cursor);
        return sb.ToString();
    }

    /// <summary>
    /// Locates every branch-ID integer argument written to <c>__TrulicVerificationContext.RecordBranch</c>,
    /// <c>RecordBranchTaken</c>, or <c>RecordGuard</c> outside C# string/char literals and comments.
    /// Returns <see langword="null"/> if any call site has an unexpected format so the caller falls back to full emit.
    /// </summary>
    private static BranchIdSlot[]? FindBranchIdSlots(string source, int moduleStart, int fileStart, int fileEnd)
    {
        const string prefix = EmittedTypeNames.VerificationContext + ".Record";
        var prefixFirst = prefix[0];
        var slots = new List<BranchIdSlot>();
        var len = source.Length;
        var i = 0;
        while (i < len)
        {
            var c = source[i];
            // Skip C# comments and string/char literals so user text can never be touched.
            if (c == '/' && i + 1 < len)
            {
                var next = source[i + 1];
                if (next == '/')
                {
                    i += 2;
                    while (i < len && source[i] != '\n') i++;
                    continue;
                }
                if (next == '*')
                {
                    i += 2;
                    while (i + 1 < len && !(source[i] == '*' && source[i + 1] == '/')) i++;
                    i += 2;
                    continue;
                }
            }
            if (c == '@' && ((i + 1 < len && source[i + 1] == '"')
                || (i + 2 < len && source[i + 1] == '$' && source[i + 2] == '"')))
            {
                i += source[i + 1] == '"' ? 2 : 3;
                while (i < len)
                {
                    if (source[i] == '"')
                    {
                        if (i + 1 < len && source[i + 1] == '"') { i += 2; continue; }
                        i++;
                        break;
                    }
                    i++;
                }
                continue;
            }
            if (c == '"' && i + 2 < len && source[i + 1] == '"' && source[i + 2] == '"')
            {
                // Raw string literal: bail out to full emit.
                return null;
            }
            if (c == '"' || c == '\'')
            {
                var quote = c;
                i++;
                while (i < len)
                {
                    if (source[i] == '\\') { i += 2; continue; }
                    if (source[i] == quote) { i++; break; }
                    i++;
                }
                continue;
            }
            if (c == prefixFirst && i + prefix.Length < len
                && string.CompareOrdinal(source, i, prefix, 0, prefix.Length) == 0)
            {
                var after = i + prefix.Length;
                int openParen;
                if (MatchesAt(source, after, "Branch(")) openParen = after + "Branch(".Length;
                else if (MatchesAt(source, after, "BranchTaken(")) openParen = after + "BranchTaken(".Length;
                else if (MatchesAt(source, after, "Guard(")) openParen = after + "Guard(".Length;
                else
                {
                    i = after;
                    continue;
                }

                var numStart = openParen;
                var numEnd = numStart;
                var val = 0;
                while (numEnd < len && source[numEnd] >= '0' && source[numEnd] <= '9')
                {
                    val = val * 10 + (source[numEnd] - '0');
                    numEnd++;
                }
                if (numEnd == numStart || numEnd >= len || source[numEnd] != ',' || val < fileStart || val >= fileEnd)
                    return null;
                slots.Add(new BranchIdSlot(numStart, numEnd - numStart, val - moduleStart));
                i = numEnd + 1;
                continue;
            }
            i++;
        }
        return slots.ToArray();
    }

    private static bool MatchesAt(string source, int offset, string expected) =>
        offset + expected.Length <= source.Length
        && string.CompareOrdinal(source, offset, expected, 0, expected.Length) == 0;

    private static ComponentCache AnalyzeColdComponent(
        ParsedModule[] compModules,
        string[] compPaths,
        TrulicProjectConfig? config,
        string? configDirectory,
        EmitMode mode)
    {
        var result = SemanticAnalyzer.Analyze(compModules, config, compPaths, configDirectory);
        var hasErrors = false;
        for (var i = 0; i < result.ModuleDiagnostics.Count; i++)
        {
            if (result.ModuleDiagnostics[i].Diagnostic.Severity == DiagnosticSeverity.Error)
            {
                hasErrors = true;
                break;
            }
        }
        return new ComponentCache
        {
            Modules = compModules,
            Paths = compPaths,
            Config = config,
            ConfigDirectory = configDirectory,
            Mode = mode,
            Diagnostics = result.ModuleDiagnostics,
            HasErrors = hasErrors,
            FullAnalysis = result,
        };
    }

    private static ComponentCache? TryAnalyzeIncremental(
        ParsedModule[] compModules,
        string[] compPaths,
        TrulicProjectConfig? config,
        string? configDirectory,
        EmitMode mode)
    {
        var baseline = FindBaselineForSingleEdit(compModules, compPaths, config, configDirectory, mode, out var changedIdx);
        if (baseline is null || changedIdx < 0)
            return null;
        var scope = baseline.GetOrCreateIncrementalScope();
        if (scope is null)
            return null;
        var incResult = scope.Analyze(changedIdx, compModules[changedIdx], out _, preconditionAdvice: true);
        if (incResult is null)
            return null;

        var hasErrors = false;
        for (var i = 0; i < incResult.ModuleDiagnostics.Count; i++)
        {
            if (incResult.ModuleDiagnostics[i].Diagnostic.Severity == DiagnosticSeverity.Error)
            {
                hasErrors = true;
                break;
            }
        }
        return new ComponentCache
        {
            Modules = compModules,
            Paths = compPaths,
            Config = config,
            ConfigDirectory = configDirectory,
            Mode = mode,
            Diagnostics = incResult.ModuleDiagnostics,
            HasErrors = hasErrors,
            Incremental = new IncrementalPending(baseline, changedIdx),
        };
    }

    private static ComponentCache? FindBaselineForSingleEdit(
        ParsedModule[] compModules,
        string[] compPaths,
        TrulicProjectConfig? config,
        string? configDirectory,
        EmitMode mode,
        out int changedIdx)
    {
        changedIdx = -1;
        // Probe both tail and head so editing index 0 finds the baseline via tail, and editing tail finds it via head.
        ParsedModule[] anchors = [compModules[compModules.Length - 1], compModules[0]];
        for (var a = 0; a < anchors.Length; a++)
        {
            var table = a == 0 ? BaselineByTailCache : ExactCache;
            if (!table.TryGetValue(anchors[a], out var candidates))
                continue;
            lock (candidates)
            {
                for (var i = 0; i < candidates.Count; i++)
                {
                    var cand = candidates[i];
                    if (cand.HasErrors || cand.FullAnalysis is null
                        || cand.Modules.Length != compModules.Length
                        || !ReferenceEquals(cand.Config, config)
                        || !string.Equals(cand.ConfigDirectory, configDirectory, StringComparison.Ordinal)
                        || cand.Mode != mode)
                        continue;

                    var diff = -1;
                    var valid = true;
                    for (var k = 0; k < compModules.Length; k++)
                    {
                        if (!string.Equals(cand.Paths[k], compPaths[k], StringComparison.Ordinal))
                        {
                            valid = false;
                            break;
                        }
                        if (!ReferenceEquals(cand.Modules[k], compModules[k]))
                        {
                            if (diff >= 0 || !string.Equals(cand.Modules[k].Name, compModules[k].Name, StringComparison.Ordinal))
                            {
                                valid = false;
                                break;
                            }
                            diff = k;
                        }
                    }
                    if (valid && diff >= 0)
                    {
                        changedIdx = diff;
                        return cand;
                    }
                }
            }
        }
        return null;
    }

    private static ComponentCache? TryGetExactCache(
        ParsedModule[] compModules,
        string[] compPaths,
        TrulicProjectConfig? config,
        string? configDirectory,
        EmitMode mode)
    {
        if (!ExactCache.TryGetValue(compModules[0], out var list))
            return null;
        lock (list)
        {
            for (var i = 0; i < list.Count; i++)
            {
                var entry = list[i];
                if (MatchesExact(entry, compModules, compPaths, config, configDirectory, mode))
                    return entry;
            }
        }
        return null;
    }

    private static void StoreExactCache(ComponentCache entry)
    {
        var list = ExactCache.GetValue(entry.Modules[0], static _ => new List<ComponentCache>(CacheEntriesPerHead));
        lock (list)
        {
            for (var i = 0; i < list.Count; i++)
                if (MatchesExact(list[i], entry.Modules, entry.Paths, entry.Config, entry.ConfigDirectory, entry.Mode))
                    return;
            list.Insert(0, entry);
            if (list.Count > CacheEntriesPerHead)
                list.RemoveRange(CacheEntriesPerHead, list.Count - CacheEntriesPerHead);
        }
    }

    private static void StoreBaselineByTail(ComponentCache entry)
    {
        var tail = entry.Modules[entry.Modules.Length - 1];
        var list = BaselineByTailCache.GetValue(tail, static _ => new List<ComponentCache>(CacheEntriesPerHead));
        lock (list)
        {
            for (var i = 0; i < list.Count; i++)
                if (MatchesExact(list[i], entry.Modules, entry.Paths, entry.Config, entry.ConfigDirectory, entry.Mode))
                    return;
            list.Insert(0, entry);
            if (list.Count > CacheEntriesPerHead)
                list.RemoveRange(CacheEntriesPerHead, list.Count - CacheEntriesPerHead);
        }
    }

    private static bool MatchesExact(
        ComponentCache entry,
        ParsedModule[] modules,
        string[] paths,
        TrulicProjectConfig? config,
        string? configDirectory,
        EmitMode mode)
    {
        if (entry.Modules.Length != modules.Length
            || !ReferenceEquals(entry.Config, config)
            || !string.Equals(entry.ConfigDirectory, configDirectory, StringComparison.Ordinal)
            || entry.Mode != mode)
            return false;
        for (var i = 0; i < modules.Length; i++)
        {
            if (!ReferenceEquals(entry.Modules[i], modules[i])
                || !string.Equals(entry.Paths[i], paths[i], StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    private static bool CanPartitionSafely(IReadOnlyList<ParsedModule> modules)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < modules.Count; i++)
        {
            var m = modules[i];
            if (m.IsExtern)
                return false;
            names.Add(m.Name);
        }

        for (var i = 0; i < modules.Count; i++)
        {
            if (VariantDomains.TryModuleSyntax(modules[i]) is not { } syntax)
                return false;
            if (TransitionFacts.Participates(syntax))
                return false;
            var decls = syntax.Declarations;
            for (var d = 0; d < decls.Count; d++)
            {
                if (decls[d] is FunctionDeclarationSyntax { FunctionKind: FunctionKind.Extern })
                    return false;
            }
            var imports = syntax.Imports;
            for (var j = 0; j < imports.Count; j++)
            {
                if (imports[j].ModulePath is { } path && !names.Contains(path))
                    return false;
            }
        }
        return true;
    }

    private static List<(ParsedModule[] Modules, string[] Paths)> PartitionIntoComponents(
        IReadOnlyList<ParsedModule> modules, IReadOnlyList<string> paths)
    {
        var n = modules.Count;
        var parent = new int[n];
        for (var i = 0; i < n; i++) parent[i] = i;

        int Find(int x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }
            return x;
        }

        void Union(int a, int b)
        {
            var ra = Find(a);
            var rb = Find(b);
            if (ra != rb)
            {
                if (ra < rb) parent[rb] = ra;
                else parent[ra] = rb;
            }
        }

        var firstByName = new Dictionary<string, int>(n, StringComparer.Ordinal);
        for (var i = 0; i < n; i++)
        {
            var name = modules[i].Name;
            if (firstByName.TryGetValue(name, out var existing))
                Union(i, existing);
            else
                firstByName[name] = i;
        }

        for (var i = 0; i < n; i++)
        {
            if (VariantDomains.TryModuleSyntax(modules[i]) is not { } syntax)
                continue;
            var imports = syntax.Imports;
            for (var j = 0; j < imports.Count; j++)
            {
                if (imports[j].ModulePath is { } path && firstByName.TryGetValue(path, out var target))
                    Union(i, target);
            }
        }

        var buckets = new Dictionary<int, List<int>>();
        for (var i = 0; i < n; i++)
        {
            var root = Find(i);
            if (!buckets.TryGetValue(root, out var list))
                buckets[root] = list = new List<int>(1);
            list.Add(i);
        }

        var result = new List<(ParsedModule[] Modules, string[] Paths)>(buckets.Count);
        foreach (var indices in buckets.Values)
        {
            if (indices.Count > 1)
            {
                indices.Sort((a, b) =>
                {
                    var byName = string.CompareOrdinal(modules[a].Name, modules[b].Name);
                    return byName != 0 ? byName : string.CompareOrdinal(paths[a], paths[b]);
                });
            }
            var compMods = new ParsedModule[indices.Count];
            var compPaths = new string[indices.Count];
            for (var k = 0; k < indices.Count; k++)
            {
                compMods[k] = modules[indices[k]];
                compPaths[k] = paths[indices[k]];
            }
            result.Add((compMods, compPaths));
        }

        return result;
    }

    private static bool HasCrossComponentNamespaceOverlap(ComponentCache[] components, TrulicProjectConfig? config)
    {
        var ownerByNamespace = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var c = 0; c < components.Length; c++)
        {
            var mods = components[c].Modules;
            for (var k = 0; k < mods.Length; k++)
            {
                var ns = EmitNamespaceResolver.Resolve(mods[k], config);
                if (ownerByNamespace.TryGetValue(ns, out var existing) && existing != c)
                    return true;
                ownerByNamespace[ns] = c;
            }
        }
        return false;
    }

    private static bool CanReuse(ModuleAnalysisSet analyses, ParsedModule[] modules)
    {
        if (analyses.Modules.Count != modules.Length)
            return false;
        for (var i = 0; i < modules.Length; i++)
            if (analyses.TryFor(modules[i]) is null)
                return false;
        return true;
    }
}
