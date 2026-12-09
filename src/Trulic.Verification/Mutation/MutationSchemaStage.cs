using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.Internal;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.CodeGen;

namespace Trulic.Verification.Mutation;

internal static class MutationSchemaStage
{
    private const int MaxSplicesPerAssembly = 32;
    private const int MaxSplicesPerMergedAssembly = 80;

    internal sealed record ScopeBatchGroup(
        MutationScope Scope,
        IReadOnlyList<VariantBatchRequest> Requests);

    private static readonly IReadOnlySet<string> EmptyStringSet = new HashSet<string>(0, StringComparer.Ordinal);

    private sealed class MergedChunk
    {
        public bool Isolated { get; init; }
        public HashSet<int> GroupIndices { get; } = [];
        public HashSet<string> ModuleNames { get; } = new(StringComparer.Ordinal);
        public HashSet<string> ManifestModuleNames { get; } = new(StringComparer.Ordinal);
        public List<(int Id, MutationSchema.Splice Splice)> Splices { get; } = [];
        public Dictionary<int, IReadOnlySet<(string TargetFunction, string EntryName)>> Selected { get; } = new();
        public int TotalSpliceChars { get; set; }
    }

    private sealed class PreparedScope(
        MutationScope scope,
        List<ModuleDecl> analyzed,
        CodeGenPipeline.BaselineEmitState emitState,
        MutationSchema.Baseline baselineFiles,
        Dictionary<int, IReadOnlySet<(string TargetFunction, string EntryName)>> selected)
    {
        public MutationScope Scope { get; } = scope;
        public List<ModuleDecl> Analyzed { get; } = analyzed;
        public CodeGenPipeline.BaselineEmitState EmitState { get; } = emitState;
        public MutationSchema.Baseline BaselineFiles { get; } = baselineFiles;
        public Dictionary<int, IReadOnlySet<(string TargetFunction, string EntryName)>> Selected { get; } = selected;
        public ConcurrentBag<(int Id, MutationSchema.Splice Splice)> Splices { get; } = [];
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Ownership of the loaded stages transfers to the returned batches.")]
    public static IVariantBatch[] PrepareAll(
        IReadOnlyList<ScopeBatchGroup> groups,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        MetadataReference[] references,
        ParallelOptions parallelOptions,
        CancellationToken cancellationToken,
        Action? onGroupCompleted = null,
        bool baselineAnalyzed = true,
        Action<IReadOnlyList<int>>? onUnsplicedReady = null)
    {
        var results = new IVariantBatch[groups.Count];
        if (groups.Count == 0) return results;

        var pureGroupIndices = new List<int>(groups.Count);
        for (var g = 0; g < groups.Count; g++)
        {
            if (groups[g].Scope.Modules.Any(module => module.ImplPaths.Count > 0))
            {
                results[g] = SchemaBatch.Empty;
                onGroupCompleted?.Invoke();
            }
            else
            {
                pureGroupIndices.Add(g);
            }
        }
        if (pureGroupIndices.Count == 0) return results;

        if (baselineAnalyzed && TryBuildSharedPureBaseline(groups, pureGroupIndices, config, out var sharedEmitState, out var sharedBaseline))
        {
            return PrepareAllMerged(
                groups, pureGroupIndices, results, sharedEmitState, sharedBaseline,
                references, parallelOptions, onGroupCompleted, onUnsplicedReady, cancellationToken);
        }

        return PrepareAllPerScope(
            groups, pureGroupIndices, results, config, references, parallelOptions,
            onGroupCompleted, baselineAnalyzed, cancellationToken);
    }

    private static bool TryBuildSharedPureBaseline(
        IReadOnlyList<ScopeBatchGroup> groups,
        List<int> pureGroupIndices,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        out CodeGenPipeline.BaselineEmitState emitState,
        out MutationSchema.Baseline baselineFiles)
    {
        emitState = null!;
        baselineFiles = null!;
        var unionModules = new List<ModuleDecl>();
        var unionPaths = new List<string>();
        var byName = new Dictionary<string, ModuleDecl>(StringComparer.Ordinal);
        foreach (var g in pureGroupIndices)
        {
            var scope = groups[g].Scope;
            for (var m = 0; m < scope.Modules.Count; m++)
            {
                var mod = scope.Modules[m];
                if (byName.TryGetValue(mod.Name, out var existing))
                {
                    if (!ReferenceEquals(existing, mod))
                        return false;
                    continue;
                }
                byName[mod.Name] = mod;
                unionModules.Add(mod);
                unionPaths.Add(scope.ModulePaths[m]);
            }
        }
        if (unionModules.Count == 0) return false;

        emitState = CodeGenPipeline.CreateBaselineEmitState(
            unionModules, unionPaths, config, computeLogicHashes: false, omitInstrumentation: true);
        baselineFiles = new MutationSchema.Baseline(emitState.BaselineSources, computeStaticallyReached: false);
        return true;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Ownership of the loaded stages transfers to the returned batches.")]
    private static IVariantBatch[] PrepareAllMerged(
        IReadOnlyList<ScopeBatchGroup> groups,
        List<int> pureGroupIndices,
        IVariantBatch[] results,
        CodeGenPipeline.BaselineEmitState sharedEmitState,
        MutationSchema.Baseline sharedBaseline,
        MetadataReference[] references,
        ParallelOptions parallelOptions,
        Action? onGroupCompleted,
        Action<IReadOnlyList<int>>? onUnsplicedReady,
        CancellationToken cancellationToken)
    {
        var groupSplices = new ConcurrentBag<(int Id, MutationSchema.Splice Splice)>[groups.Count];
        var groupIsolatedSplices = new ConcurrentBag<(int Id, MutationSchema.Splice Splice)>[groups.Count];
        var groupSelected = new Dictionary<int, IReadOnlySet<(string TargetFunction, string EntryName)>>[groups.Count];
        var groupStaticallyReached = new HashSet<string>[groups.Count];
        var allRequests = new List<(int GroupIndex, VariantBatchRequest Request)>();
        foreach (var g in pureGroupIndices)
        {
            groupSplices[g] = [];
            groupIsolatedSplices[g] = [];
            groupSelected[g] = groups[g].Requests.ToDictionary(r => r.Id, r => r.Selected);
            foreach (var request in groups[g].Requests)
                allRequests.Add((g, request));
        }

        // Compute static-state reachability per scope so unrelated modules' examples do not block splicing.
        Parallel.ForEach(pureGroupIndices, parallelOptions, g =>
        {
            var scope = groups[g].Scope;
            var scopeFileIndices = new List<int>(scope.Modules.Count * 2);
            for (var m = 0; m < scope.Modules.Count; m++)
            {
                var name = scope.Modules[m].Name;
                if (sharedEmitState.TryGetModuleDomainIndices(name, out var dom))
                    scopeFileIndices.AddRange(dom);
                if (sharedEmitState.TryGetModuleManifestIndices(name, out var man))
                    scopeFileIndices.AddRange(man);
            }
            groupStaticallyReached[g] = sharedBaseline.StaticallyReachedForFiles(scopeFileIndices);
        });

        // Stage 2: emit and diff every variant once against the shared baseline, routing edits
        // touched by static initializers into isolated ALCs without re-emitting.
        var unsplicedIds = onUnsplicedReady is not null ? new ConcurrentBag<int>() : null;
        if (allRequests.Count > 0)
        {
            Parallel.For(0, allRequests.Count, parallelOptions, idx =>
            {
                var (g, request) = allRequests[idx];
                var mutatedMod = FindMutatedModule(request);
                if (mutatedMod is null)
                {
                    unsplicedIds?.Add(request.Id);
                    return;
                }
                if (FindSpliceShared(sharedEmitState, sharedBaseline, mutatedMod, EmptyStringSet) is { } splice)
                {
                    var reached = groupStaticallyReached[g];
                    var hitsStatic = false;
                    if (reached.Count > 0)
                    {
                        for (var e = 0; e < splice.Edits.Count; e++)
                        {
                            if (reached.Contains(splice.Edits[e].VariantMethod.Identifier.ValueText))
                            {
                                hitsStatic = true;
                                break;
                            }
                        }
                    }
                    if (hitsStatic)
                        groupIsolatedSplices[g].Add((request.Id, splice));
                    else
                        groupSplices[g].Add((request.Id, splice));
                    return;
                }
                unsplicedIds?.Add(request.Id);
            });
        }
        if (onUnsplicedReady is not null && unsplicedIds is { IsEmpty: false })
            onUnsplicedReady(unsplicedIds.ToArray());

        // Stage 3: balance scopes into merged chunks by emitted size so all cores compile in parallel.
        var chunks = new List<MergedChunk>();
        var groupChunks = new List<int>[groups.Count];
        var remainingChunks = new int[groups.Count];
        var activeGroups = new List<(int GroupIndex, List<(int Id, MutationSchema.Splice Splice, int Size)> Ordered, int TotalChars)>();
        var activeIsolatedGroups = new List<(int GroupIndex, List<(int Id, MutationSchema.Splice Splice, int Size)> Ordered, int TotalChars)>();
        var totalAllChars = 0;
        var totalAllSplices = 0;
        foreach (var g in pureGroupIndices)
        {
            if (groupSplices[g].IsEmpty && groupIsolatedSplices[g].IsEmpty)
            {
                results[g] = SchemaBatch.Empty;
                onGroupCompleted?.Invoke();
                continue;
            }
            groupChunks[g] = [];
            if (!groupSplices[g].IsEmpty)
            {
                var ordered = groupSplices[g]
                    .OrderBy(s => s.Id)
                    .Select(s => (s.Id, s.Splice, Size: SpliceCharSize(s.Splice)))
                    .ToList();
                var totalChars = 0;
                for (var i = 0; i < ordered.Count; i++) totalChars += ordered[i].Size;
                totalAllChars += totalChars;
                totalAllSplices += ordered.Count;
                activeGroups.Add((g, ordered, totalChars));
            }
            if (!groupIsolatedSplices[g].IsEmpty)
            {
                var ordered = groupIsolatedSplices[g]
                    .OrderBy(s => s.Id)
                    .Select(s => (s.Id, s.Splice, Size: SpliceCharSize(s.Splice)))
                    .ToList();
                var totalChars = 0;
                for (var i = 0; i < ordered.Count; i++) totalChars += ordered[i].Size;
                activeIsolatedGroups.Add((g, ordered, totalChars));
            }
        }

        var targetChunkCount = Math.Max(
            1, Math.Min(parallelOptions.MaxDegreeOfParallelism, Math.Max(1, (totalAllSplices + 31) / 32)));
        var charCap = Math.Max(160_000, (totalAllChars + targetChunkCount - 1) / targetChunkCount);

        // Pack largest groups first; split only groups that exceed charCap or MaxSplicesPerMergedAssembly.
        activeGroups.Sort((a, b) => b.TotalChars.CompareTo(a.TotalChars));
        var knownPureModules = new HashSet<string>(StringComparer.Ordinal);
        foreach (var g in pureGroupIndices)
            foreach (var m in groups[g].Scope.Modules)
                knownPureModules.Add(m.Name);

        foreach (var (g, ordered, totalChars) in activeGroups)
        {
            var scope = groups[g].Scope;
            var sel = groupSelected[g];
            if (ordered.Count > MaxSplicesPerMergedAssembly || totalChars > charCap)
            {
                var pos = 0;
                while (pos < ordered.Count)
                {
                    var chunk = new MergedChunk();
                    var start = pos;
                    var chars = 0;
                    while (pos < ordered.Count
                        && (pos == start
                            || (pos - start < MaxSplicesPerMergedAssembly && chars + ordered[pos].Size <= charCap)))
                    {
                        chars += ordered[pos].Size;
                        pos++;
                    }
                    AddSliceToChunk(chunk, g, scope, sel, ordered, start, pos - start, knownPureModules);
                    groupChunks[g].Add(chunks.Count);
                    chunks.Add(chunk);
                }
                continue;
            }

            // Place small groups into the lightest chunk with capacity (or open a new chunk up to targetChunkCount).
            MergedChunk? target = null;
            var targetIdx = -1;
            if (chunks.Count >= targetChunkCount)
            {
                var bestChars = int.MaxValue;
                for (var c = 0; c < chunks.Count; c++)
                {
                    if (chunks[c].Isolated) continue;
                    if (chunks[c].Splices.Count + ordered.Count <= MaxSplicesPerMergedAssembly
                        && chunks[c].TotalSpliceChars < bestChars)
                    {
                        bestChars = chunks[c].TotalSpliceChars;
                        target = chunks[c];
                        targetIdx = c;
                    }
                }
            }
            if (target is null)
            {
                target = new MergedChunk();
                targetIdx = chunks.Count;
                chunks.Add(target);
            }
            AddSliceToChunk(target, g, scope, sel, ordered, 0, ordered.Count, knownPureModules);
            groupChunks[g].Add(targetIdx);
        }

        // Pack all isolated pure groups into a single isolated chunk (up to MaxSplicesPerMergedAssembly).
        MergedChunk? isolatedChunk = null;
        var isolatedChunkIdx = -1;
        foreach (var (g, ordered, _) in activeIsolatedGroups)
        {
            var scope = groups[g].Scope;
            var sel = groupSelected[g];
            if (isolatedChunk is null || isolatedChunk.Splices.Count + ordered.Count > MaxSplicesPerMergedAssembly)
            {
                isolatedChunk = new MergedChunk { Isolated = true };
                isolatedChunkIdx = chunks.Count;
                chunks.Add(isolatedChunk);
            }
            AddSliceToChunk(isolatedChunk, g, scope, sel, ordered, 0, ordered.Count, knownPureModules);
            groupChunks[g].Add(isolatedChunkIdx);
        }

        var allActiveGroupIndices = activeGroups.Select(a => a.GroupIndex)
            .Concat(activeIsolatedGroups.Select(a => a.GroupIndex))
            .Distinct()
            .ToList();
        foreach (var g in allActiveGroupIndices)
            remainingChunks[g] = groupChunks[g].Count;

        // Schedule largest chunks first across cores to minimize tail latency.
        var chunkOrder = new int[chunks.Count];
        for (var c = 0; c < chunkOrder.Length; c++) chunkOrder[c] = c;
        Array.Sort(chunkOrder, (a, b) => chunks[b].TotalSpliceChars.CompareTo(chunks[a].TotalSpliceChars));

        var compiledChunks = new IVariantBatch?[chunks.Count];
        var emptyModules = Array.Empty<ModuleDecl>();
        var emptyPaths = Array.Empty<string>();
        var allowConcurrentRoslyn = chunks.Count <= 3 && parallelOptions.MaxDegreeOfParallelism > 1;
        try
        {
            Parallel.For(0, chunkOrder.Length, parallelOptions, orderIdx =>
            {
                var c = chunkOrder[orderIdx];
                var chunk = chunks[c];
                var fileIndices = new List<int>();
                var seenFile = new HashSet<int>();
                foreach (var modName in chunk.ModuleNames)
                {
                    if (sharedEmitState.TryGetModuleDomainIndices(modName, out var domIndices))
                        foreach (var fi in domIndices)
                            if (seenFile.Add(fi)) fileIndices.Add(fi);
                }
                foreach (var modName in chunk.ManifestModuleNames)
                {
                    if (sharedEmitState.TryGetModuleManifestIndices(modName, out var manIndices))
                        foreach (var fi in manIndices)
                            if (seenFile.Add(fi)) fileIndices.Add(fi);
                }
                // Also include any file directly edited by a splice.
                foreach (var (_, splice) in chunk.Splices)
                    foreach (var edit in splice.Edits)
                        if (sharedBaseline.TryGetFileIndex(edit.HintName, out var fi) && seenFile.Add(fi))
                            fileIndices.Add(fi);
                fileIndices.Sort();

                var trees = MutationSchema.BuildTreesSubset(sharedBaseline, fileIndices, chunk.Splices);
                if (chunk.Isolated)
                {
                    var (peBytes, diags) = ExecutionStage.CompileEmittedTreesToPe(
                        trees, emptyModules, emptyPaths, references, cancellationToken, concurrentBuild: allowConcurrentRoslyn);
                    if (peBytes is not null)
                    {
                        compiledChunks[c] = new IsolatedSchemaBatch(
                            peBytes, diags, sharedEmitState.BaselineBranchTables, chunk.Selected);
                    }
                }
                else
                {
                    var load = ExecutionStage.LoadEmittedTrees(
                        trees, sharedEmitState.BaselineBranchTables, emptyModules, emptyPaths,
                        references, cancellationToken, concurrentBuild: allowConcurrentRoslyn);
                    if (load.Stage is not null)
                    {
                        compiledChunks[c] = new SchemaBatch(
                            load.Stage, load.Diagnostics, sharedEmitState.BaselineBranchTables,
                            chunk.Selected, dispatch: true);
                    }
                }

                foreach (var g in chunk.GroupIndices)
                {
                    if (Interlocked.Decrement(ref remainingChunks[g]) == 0)
                        onGroupCompleted?.Invoke();
                }
            });
        }
        catch
        {
            foreach (var chunk in compiledChunks)
                chunk?.Dispose();
            throw;
        }

        foreach (var g in allActiveGroupIndices)
        {
            var chunkIndices = groupChunks[g];
            if (chunkIndices.Count == 1)
            {
                results[g] = compiledChunks[chunkIndices[0]] ?? SchemaBatch.Empty;
                continue;
            }
            var live = new List<IVariantBatch>(chunkIndices.Count);
            var byId = new Dictionary<int, IVariantBatch>();
            foreach (var ci in chunkIndices)
            {
                var batch = compiledChunks[ci];
                if (batch is null) continue;
                live.Add(batch);
                foreach (var id in IdsOf(batch))
                    byId[id] = batch;
            }
            results[g] = live.Count == 0 ? SchemaBatch.Empty : new CompositeSchemaBatch(live, byId);
        }

        return results;
    }

    private static int SpliceCharSize(MutationSchema.Splice splice)
    {
        var total = 0;
        for (var i = 0; i < splice.Edits.Count; i++)
            total += splice.Edits[i].VariantMethod.Span.Length;
        return total;
    }

    private static void AddSliceToChunk(
        MergedChunk chunk,
        int groupIndex,
        MutationScope scope,
        Dictionary<int, IReadOnlySet<(string TargetFunction, string EntryName)>> selected,
        List<(int Id, MutationSchema.Splice Splice, int Size)> ordered,
        int start,
        int len,
        HashSet<string> knownPureModules)
    {
        chunk.GroupIndices.Add(groupIndex);
        for (var m = 0; m < scope.Modules.Count; m++)
            chunk.ModuleNames.Add(scope.Modules[m].Name);
        for (var i = 0; i < len; i++)
        {
            var item = ordered[start + i];
            chunk.Splices.Add((item.Id, item.Splice));
            chunk.TotalSpliceChars += item.Size;
            var selSet = selected[item.Id];
            chunk.Selected[item.Id] = selSet;
            foreach (var (targetFn, _) in selSet)
            {
                if (MutationScope.ResolveModuleName(targetFn, knownPureModules.Contains) is { } manMod)
                    chunk.ManifestModuleNames.Add(manMod);
            }
        }
    }

    private static ModuleDecl? FindMutatedModule(VariantBatchRequest request)
    {
        if (request.MutatedModuleName is not { } name) return null;
        for (var i = 0; i < request.AnalyzedModules.Count; i++)
            if (string.Equals(request.AnalyzedModules[i].Name, name, StringComparison.Ordinal))
                return request.AnalyzedModules[i];
        return null;
    }

    private static MutationSchema.Splice? FindSpliceShared(
        CodeGenPipeline.BaselineEmitState emitState,
        MutationSchema.Baseline baselineFiles,
        ModuleDecl mutatedMod,
        IReadOnlySet<string> scopeStaticallyReached)
    {
        if (emitState.TryEmitSingleFunctionForModule(mutatedMod) is { } single)
        {
            var fast = MutationSchema.FindSingleFunction(
                baselineFiles, single.Namespace, single.ClassName, single.HintName, single.MethodSource,
                out var handled, scopeStaticallyReached);
            if (handled)
                return fast;
        }
        var variantSources = emitState.EmitSingleModuleVariant(mutatedMod);
        return MutationSchema.Find(baselineFiles, variantSources, out _, scopeStaticallyReached);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Ownership of the loaded stages transfers to the returned batches.")]
    private static IVariantBatch[] PrepareAllPerScope(
        IReadOnlyList<ScopeBatchGroup> groups,
        List<int> pureGroupIndices,
        IVariantBatch[] results,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        MetadataReference[] references,
        ParallelOptions parallelOptions,
        Action? onGroupCompleted,
        bool baselineAnalyzed,
        CancellationToken cancellationToken)
    {
        var prepared = new PreparedScope?[groups.Count];

        // Stage 1: build baseline emit state and syntax trees per scope in parallel.
        Parallel.ForEach(pureGroupIndices, parallelOptions, g =>
        {
            var group = groups[g];
            var analyzed = baselineAnalyzed
                ? group.Scope.Modules.ToList()
                : SemanticAnalyzer.Analyze(
                    group.Scope.Modules, config, group.Scope.AbsolutePaths, group.Scope.ConfigDirectory).Modules.ToList();
            var emitState = CodeGenPipeline.CreateBaselineEmitState(
                analyzed, group.Scope.ModulePaths, config, computeLogicHashes: false, omitInstrumentation: true);
            var baselineFiles = new MutationSchema.Baseline(emitState.BaselineSources);
            var selected = group.Requests.ToDictionary(r => r.Id, r => r.Selected);
            prepared[g] = new PreparedScope(group.Scope, analyzed, emitState, baselineFiles, selected);
        });

        // Stage 2: emit and diff every variant across all scopes in one flat parallel pass.
        var allRequests = new List<(int GroupIndex, VariantBatchRequest Request)>();
        for (var g = 0; g < groups.Count; g++)
        {
            if (prepared[g] is null) continue;
            foreach (var request in groups[g].Requests)
                allRequests.Add((g, request));
        }

        if (allRequests.Count > 0)
        {
            Parallel.For(0, allRequests.Count, parallelOptions, idx =>
            {
                var (g, request) = allRequests[idx];
                var scopeState = prepared[g]!;
                var variantModules = ReuseBaselineModules(request, scopeState.Analyzed);
                if (FindSplice(scopeState.EmitState, scopeState.BaselineFiles, variantModules, scopeState.Scope.ModulePaths) is { } splice)
                    scopeState.Splices.Add((request.Id, splice));
            });
        }

        // Stage 3: build syntax trees and compile every chunk across all scopes in one flat parallel pass.
        var chunks = new List<(int GroupIndex, int ChunkIndex, List<(int Id, MutationSchema.Splice Splice)> Slice)>();
        var chunkCounts = new int[groups.Count];
        var remainingChunks = new int[groups.Count];
        var compiledChunks = new SchemaBatch?[groups.Count][];

        for (var g = 0; g < groups.Count; g++)
        {
            var scopeState = prepared[g];
            if (scopeState is null) continue;
            if (scopeState.Splices.IsEmpty)
            {
                results[g] = SchemaBatch.Empty;
                onGroupCompleted?.Invoke();
                continue;
            }

            var orderedSplices = scopeState.Splices.OrderBy(s => s.Id).ToList();
            var count = (orderedSplices.Count + MaxSplicesPerAssembly - 1) / MaxSplicesPerAssembly;
            chunkCounts[g] = count;
            remainingChunks[g] = count;
            compiledChunks[g] = new SchemaBatch?[count];
            for (var c = 0; c < count; c++)
            {
                var start = c * MaxSplicesPerAssembly;
                var len = Math.Min(MaxSplicesPerAssembly, orderedSplices.Count - start);
                chunks.Add((g, c, orderedSplices.GetRange(start, len)));
            }
        }

        // Schedule largest chunks first to minimize tail latency.
        chunks.Sort((a, b) => b.Slice.Count.CompareTo(a.Slice.Count));

        try
        {
            Parallel.For(0, chunks.Count, parallelOptions, idx =>
            {
                var (g, c, slice) = chunks[idx];
                var scopeState = prepared[g]!;
                var trees = MutationSchema.BuildTrees(scopeState.BaselineFiles, slice);
                var load = ExecutionStage.LoadEmittedTrees(
                    trees, scopeState.EmitState.BaselineBranchTables, scopeState.Analyzed,
                    scopeState.Scope.ModulePaths, references, cancellationToken,
                    concurrentBuild: false);
                if (load.Stage is not null)
                {
                    compiledChunks[g][c] = new SchemaBatch(
                        load.Stage, load.Diagnostics, scopeState.EmitState.BaselineBranchTables,
                        slice.ToDictionary(s => s.Id, s => scopeState.Selected[s.Id]), dispatch: true);
                }

                if (Interlocked.Decrement(ref remainingChunks[g]) == 0)
                    onGroupCompleted?.Invoke();
            });
        }
        catch
        {
            for (var g = 0; g < groups.Count; g++)
            {
                if (compiledChunks[g] is not { } groupChunks) continue;
                foreach (var chunk in groupChunks)
                    chunk?.Dispose();
            }
            throw;
        }

        for (var g = 0; g < groups.Count; g++)
        {
            if (results[g] is not null) continue;
            var groupChunks = compiledChunks[g];
            if (groupChunks is null || groupChunks.Length == 0)
            {
                results[g] = SchemaBatch.Empty;
                continue;
            }
            if (groupChunks.Length == 1)
            {
                results[g] = groupChunks[0] ?? SchemaBatch.Empty;
                continue;
            }

            var live = new List<IVariantBatch>(groupChunks.Length);
            var byId = new Dictionary<int, IVariantBatch>();
            foreach (var chunk in groupChunks)
            {
                if (chunk is null) continue;
                live.Add(chunk);
                foreach (var id in chunk.Ids)
                    byId[id] = chunk;
            }
            results[g] = live.Count == 0 ? SchemaBatch.Empty : new CompositeSchemaBatch(live, byId);
        }

        return results;
    }

    private static MutationSchema.Splice? FindSplice(
        CodeGenPipeline.BaselineEmitState emitState,
        MutationSchema.Baseline baselineFiles,
        IReadOnlyList<ModuleDecl> variantModules,
        IReadOnlyList<string> modulePaths)
    {
        if (emitState.TryEmitSingleFunctionVariant(variantModules, modulePaths) is { } single)
        {
            var fast = MutationSchema.FindSingleFunction(
                baselineFiles, single.Namespace, single.ClassName, single.HintName, single.MethodSource,
                out var handled);
            if (handled)
                return fast;
        }
        var variantSources = emitState.EmitVariant(variantModules, modulePaths);
        return MutationSchema.Find(baselineFiles, variantSources, out _);
    }

    private static IReadOnlyList<ModuleDecl> ReuseBaselineModules(
        VariantBatchRequest request, List<ModuleDecl> analyzed)
    {
        var variantModules = request.AnalyzedModules;
        if (request.MutatedModuleName is { } mutatedName && variantModules.Count == analyzed.Count)
        {
            var reused = new ModuleDecl[analyzed.Count];
            var ok = true;
            for (var k = 0; k < analyzed.Count; k++)
            {
                if (!string.Equals(variantModules[k].Name, analyzed[k].Name, StringComparison.Ordinal))
                {
                    ok = false;
                    break;
                }
                reused[k] = string.Equals(analyzed[k].Name, mutatedName, StringComparison.Ordinal)
                    ? variantModules[k]
                    : analyzed[k];
            }
            if (ok) return reused;
        }
        return variantModules;
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Ownership of the loaded stage transfers to the returned batch.")]
    public static IVariantBatch Prepare(
        MutationScope scope,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        MetadataReference[] references,
        IReadOnlyList<VariantBatchRequest> requests,
        ParallelOptions parallelOptions,
        CancellationToken cancellationToken,
        bool dispatch = true,
        Func<VerifyEntry, VerifyEntry>? wrapEntry = null)
    {
        if (scope.Modules.Any(module => module.ImplPaths.Count > 0))
            return SchemaBatch.Empty;
        var analyzed = SemanticAnalyzer.Analyze(
            scope.Modules, config, scope.AbsolutePaths, scope.ConfigDirectory).Modules.ToList();
        var emitState = CodeGenPipeline.CreateBaselineEmitState(
            analyzed, scope.ModulePaths, config, computeLogicHashes: false, omitInstrumentation: true);
        var baseSources = emitState.BaselineSources;
        var branchTables = emitState.BaselineBranchTables;
        var baselineFiles = new MutationSchema.Baseline(baseSources);

        var splices = new ConcurrentBag<(int Id, MutationSchema.Splice Splice)>();
        Parallel.ForEach(requests, parallelOptions, request =>
        {
            var variantModules = ReuseBaselineModules(request, analyzed);
            if (FindSplice(emitState, baselineFiles, variantModules, scope.ModulePaths) is { } splice)
                splices.Add((request.Id, splice));
        });
        if (splices.IsEmpty) return SchemaBatch.Empty;

        var orderedSplices = splices.OrderBy(s => s.Id).ToList();
        var selected = requests.ToDictionary(r => r.Id, r => r.Selected);

        if (orderedSplices.Count <= MaxSplicesPerAssembly)
        {
            var trees = MutationSchema.BuildTrees(baselineFiles, orderedSplices);
            var load = ExecutionStage.LoadEmittedTrees(
                trees, branchTables, analyzed, scope.ModulePaths, references, cancellationToken,
                concurrentBuild: false);
            if (load.Stage is null) return SchemaBatch.Empty;

            return new SchemaBatch(
                load.Stage, load.Diagnostics, branchTables,
                orderedSplices.ToDictionary(s => s.Id, s => selected[s.Id]), dispatch, wrapEntry);
        }

        var chunkCount = (orderedSplices.Count + MaxSplicesPerAssembly - 1) / MaxSplicesPerAssembly;
        var chunks = new SchemaBatch?[chunkCount];
        try
        {
            Parallel.For(0, chunkCount, parallelOptions, chunkIndex =>
            {
                var start = chunkIndex * MaxSplicesPerAssembly;
                var count = Math.Min(MaxSplicesPerAssembly, orderedSplices.Count - start);
                var slice = orderedSplices.GetRange(start, count);
                var trees = MutationSchema.BuildTrees(baselineFiles, slice);
                var load = ExecutionStage.LoadEmittedTrees(
                    trees, branchTables, analyzed, scope.ModulePaths, references, cancellationToken,
                    concurrentBuild: false);
                if (load.Stage is not null)
                {
                    chunks[chunkIndex] = new SchemaBatch(
                        load.Stage, load.Diagnostics, branchTables,
                        slice.ToDictionary(s => s.Id, s => selected[s.Id]), dispatch, wrapEntry);
                }
            });
        }
        catch
        {
            foreach (var chunk in chunks)
                chunk?.Dispose();
            throw;
        }

        var live = new List<IVariantBatch>(chunkCount);
        var byId = new Dictionary<int, IVariantBatch>(orderedSplices.Count);
        for (var c = 0; c < chunkCount; c++)
        {
            if (chunks[c] is not { } batch) continue;
            live.Add(batch);
            var start = c * MaxSplicesPerAssembly;
            var end = Math.Min(start + MaxSplicesPerAssembly, orderedSplices.Count);
            for (var i = start; i < end; i++)
                byId[orderedSplices[i].Id] = batch;
        }
        return live.Count == 0 ? SchemaBatch.Empty : new CompositeSchemaBatch(live, byId);
    }

    internal static IVariantBatch? TryPrepareIsolatedHostBatch(
        IReadOnlyList<ModuleDecl> baselineModules,
        IReadOnlyList<string> baselinePaths,
        IReadOnlySet<string> mutableModuleNames,
        IReadOnlySet<string> manifestModuleNames,
        IReadOnlyList<VariantBatchRequest> requests,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        MetadataReference[] references,
        ParallelOptions parallelOptions,
        CancellationToken cancellationToken)
    {
        if (requests.Count == 0) return null;
        var indexByName = new Dictionary<string, int>(baselineModules.Count, StringComparer.Ordinal);
        for (var i = 0; i < baselineModules.Count; i++)
            indexByName[baselineModules[i].Name] = i;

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
            foreach (var imp in baselineModules[cur].Imports)
            {
                if (indexByName.TryGetValue(imp.ModulePath, out var depIdx) && forwardSet.Add(depIdx))
                    queue.Enqueue(depIdx);
            }
        }
        if (forwardSet.Count == 0) return null;

        var activeIndices = forwardSet.OrderBy(i => i).ToArray();
        var activeMods = activeIndices.Select(i => baselineModules[i]).ToList();
        var activePaths = activeIndices.Select(i => baselinePaths[i]).ToList();
        var emitState = CodeGenPipeline.CreateBaselineEmitState(
            activeMods, activePaths, config, computeLogicHashes: false, omitInstrumentation: true);
        var baselineFiles = new MutationSchema.Baseline(emitState.BaselineSources, computeStaticallyReached: false);

        var splices = new ConcurrentBag<(int Id, MutationSchema.Splice Splice)>();
        Parallel.For(0, requests.Count, parallelOptions, idx =>
        {
            var req = requests[idx];
            var mutatedMod = FindMutatedModule(req);
            if (mutatedMod is null) return;
            if (FindSpliceShared(emitState, baselineFiles, mutatedMod, EmptyStringSet) is { } splice)
                splices.Add((req.Id, splice));
        });
        if (splices.IsEmpty) return null;

        var orderedSplices = splices.OrderBy(s => s.Id).ToList();
        var fileIndices = new List<int>();
        var seenFile = new HashSet<int>();
        foreach (var mod in activeMods)
        {
            if (emitState.TryGetModuleDomainIndices(mod.Name, out var domIndices))
                foreach (var fi in domIndices)
                    if (seenFile.Add(fi)) fileIndices.Add(fi);
            if (manifestModuleNames.Contains(mod.Name) && emitState.TryGetModuleManifestIndices(mod.Name, out var manIndices))
                foreach (var fi in manIndices)
                    if (seenFile.Add(fi)) fileIndices.Add(fi);
        }
        foreach (var (_, splice) in orderedSplices)
            foreach (var edit in splice.Edits)
                if (baselineFiles.TryGetFileIndex(edit.HintName, out var fi) && seenFile.Add(fi))
                    fileIndices.Add(fi);
        fileIndices.Sort();

        var trees = MutationSchema.BuildTreesSubset(baselineFiles, fileIndices, orderedSplices);
        var (peBytes, diags) = ExecutionStage.CompileEmittedTreesToPe(
            trees, activeMods, activePaths, references, cancellationToken,
            concurrentBuild: parallelOptions.MaxDegreeOfParallelism > 1);
        if (peBytes is null) return null;

        var selectedById = new Dictionary<int, IReadOnlySet<(string TargetFunction, string EntryName)>>(orderedSplices.Count);
        var reqById = requests.ToDictionary(r => r.Id, r => r.Selected);
        foreach (var (id, _) in orderedSplices)
            selectedById[id] = reqById[id];

        return new IsolatedSchemaBatch(peBytes, diags, emitState.BaselineBranchTables, selectedById);
    }

    private static IEnumerable<int> IdsOf(IVariantBatch batch) => batch switch
    {
        SchemaBatch sb => sb.Ids,
        IsolatedSchemaBatch ib => ib.Ids,
        _ => Array.Empty<int>(),
    };

    private sealed class IsolatedSchemaBatch(
        byte[] peBytes,
        IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> diagnostics,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables,
        Dictionary<int, IReadOnlySet<(string TargetFunction, string EntryName)>> selected) : IVariantBatch
    {
        public IEnumerable<int> Ids => selected.Keys;

        public bool Contains(int id) => selected.ContainsKey(id);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public ExecutionStage.RunFragment Run(int id, CancellationToken cancellationToken)
        {
            var sel = selected[id];
            var alc = new System.Runtime.Loader.AssemblyLoadContext(
                name: "Trulic.Verification.Isolated_" + Guid.NewGuid().ToString("N"),
                isCollectible: true);
            Assembly assembly;
            using (var ms = new System.IO.MemoryStream(peBytes, writable: false))
                assembly = alc.LoadFromStream(ms);

            // Set the variant selector before any manifest or user static constructor runs in this ALC.
            assembly.GetType(MutationSchema.SwitchTypeName, throwOnError: true)!
                .GetField("Active", BindingFlags.Public | BindingFlags.Static)!
                .SetValue(null, id);

            using var stage = new ExecutionStage(assembly, alc);
            var results = stage.ExecuteSelected(
                entry => sel.Contains((entry.TargetFunction, entry.Name)),
                cancellationToken, recordCalls: false, captureTraceOnFailure: false);
            return new ExecutionStage.RunFragment(diagnostics, results, branchTables, Executed: true);
        }

        public void Dispose()
        {
        }
    }

    private sealed class CompositeSchemaBatch(
        List<IVariantBatch> batches,
        Dictionary<int, IVariantBatch> byId) : IVariantBatch
    {
        public bool Contains(int id) => byId.ContainsKey(id);

        public ExecutionStage.RunFragment Run(int id, CancellationToken cancellationToken) =>
            byId[id].Run(id, cancellationToken);

        public void Dispose()
        {
            foreach (var batch in batches)
                batch.Dispose();
        }
    }

    private sealed class SchemaBatch : IVariantBatch
    {
        public static readonly SchemaBatch Empty = new(null, [], new Dictionary<string, IReadOnlyList<EmittedBranchSite>>(), new(), dispatch: true);

        private readonly IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> _diagnostics;
        private readonly IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> _branchTables;
        private readonly Dictionary<int, IReadOnlySet<(string TargetFunction, string EntryName)>> _selected;
        private ExecutionStage? _stage;
        private Dictionary<(string TargetFunction, string EntryName), List<VerifyEntry>>? _entriesByKey;
        private Action<int>? _setActive;
        private readonly bool _dispatch;
        private readonly object _lifetime = new();
        private int _admitted;
        private bool _disposed;

        public IEnumerable<int> Ids => _selected.Keys;

        public SchemaBatch(
            ExecutionStage? stage,
            IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> diagnostics,
            IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables,
            Dictionary<int, IReadOnlySet<(string TargetFunction, string EntryName)>> selected,
            bool dispatch,
            Func<VerifyEntry, VerifyEntry>? wrapEntry = null)
        {
            _dispatch = dispatch;
            _stage = stage;
            _diagnostics = diagnostics;
            _branchTables = branchTables;
            _selected = selected;
            if (stage is not null)
            {
                var entries = wrapEntry is null
                    ? stage.DiscoverManifestEntries()
                    : stage.DiscoverManifestEntries().Select(wrapEntry).ToList();
                var byKey = new Dictionary<(string TargetFunction, string EntryName), List<VerifyEntry>>(entries.Count);
                foreach (var entry in entries)
                {
                    var key = (entry.TargetFunction, entry.Name);
                    if (!byKey.TryGetValue(key, out var list))
                        byKey[key] = list = new List<VerifyEntry>(1);
                    list.Add(entry);
                }
                _entriesByKey = byKey;

                var field = stage.LoadContext.Assemblies
                    .Select(a => a.GetType(MutationSchema.SwitchTypeName))
                    .OfType<Type>()
                    .Single()
                    .GetField("Active", BindingFlags.Public | BindingFlags.Static)!;
                var valueParam = Expression.Parameter(typeof(int), "value");
                _setActive = Expression.Lambda<Action<int>>(
                    Expression.Assign(Expression.Field(null, field), valueParam), valueParam).Compile();
            }
        }

        public bool Contains(int id) => _selected.ContainsKey(id);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public ExecutionStage.RunFragment Run(int id, CancellationToken cancellationToken)
        {
            ExecutionStage stage;
            Dictionary<(string TargetFunction, string EntryName), List<VerifyEntry>> entriesByKey;
            Action<int> setActive;
            lock (_lifetime)
            {
                ObjectDisposedException.ThrowIf(_disposed || _stage is null, this);
                (stage, entriesByKey, setActive) = (_stage!, _entriesByKey!, _setActive!);
                _admitted++;
            }
            try
            {
                var selected = _selected[id];
                var chosen = new List<VerifyEntry>(selected.Count);
                foreach (var key in selected)
                {
                    if (entriesByKey.TryGetValue(key, out var list))
                        chosen.AddRange(list);
                }
                // The switch is thread-static, so variants run in parallel on separate threads.
                if (_dispatch) setActive(id);
                return new ExecutionStage.RunFragment(
                    _diagnostics, stage.Execute(chosen, cancellationToken, recordCalls: false, captureTraceOnFailure: false), _branchTables, Executed: true);
            }
            finally
            {
                setActive(0);
                lock (_lifetime)
                    _admitted--;
                ReleaseIfDone();
            }
        }

        public void Dispose()
        {
            lock (_lifetime)
                _disposed = true;
            ReleaseIfDone();
        }

        private void ReleaseIfDone()
        {
            ExecutionStage? stage;
            lock (_lifetime)
            {
                if (!_disposed || _admitted > 0) return;
                stage = _stage;
                (_stage, _entriesByKey, _setActive) = (null, null, null);
            }
            stage?.Dispose();
        }
    }
}
