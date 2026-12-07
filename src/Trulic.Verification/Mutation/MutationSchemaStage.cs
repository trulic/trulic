using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Runtime.Verification;
using Trulic.Verification.Internal;

namespace Trulic.Verification.Mutation;

internal static class MutationSchemaStage
{
    private const int MaxSplicesPerAssembly = 32;

    private sealed record PreparedScope(
        MutationScope Scope,
        List<ModuleDecl> Analyzed,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> BranchTables,
        MutationSchema.Baseline BaselineFiles,
        List<(int Id, MutationSchema.Splice Splice)> OrderedSplices,
        Dictionary<int, IReadOnlySet<(string TargetFunction, string EntryName)>> Selected);

    private static PreparedScope? AnalyzeAndSplice(
        MutationScope scope,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        IReadOnlyList<VariantBatchRequest> requests,
        ParallelOptions parallelOptions)
    {
        if (scope.Modules.Any(module => module.ImplPaths.Count > 0))
            return null;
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
                if (ok) variantModules = reused;
            }
            var variantSources = emitState.EmitVariant(variantModules, scope.ModulePaths);
            if (MutationSchema.Find(baselineFiles, variantSources, out _) is { } splice)
                splices.Add((request.Id, splice));
        });
        if (splices.IsEmpty) return null;

        return new PreparedScope(
            scope,
            analyzed,
            branchTables,
            baselineFiles,
            splices.OrderBy(s => s.Id).ToList(),
            requests.ToDictionary(r => r.Id, r => r.Selected));
    }

    private static SchemaBatch? CompileChunk(
        PreparedScope prepared,
        List<(int Id, MutationSchema.Splice Splice)> slice,
        MetadataReference[] references,
        bool dispatch,
        Func<VerifyEntry, VerifyEntry>? wrapEntry,
        CancellationToken cancellationToken)
    {
        var sources = MutationSchema.Build(prepared.BaselineFiles, slice);
        var load = ExecutionStage.LoadEmitted(
            sources, prepared.BranchTables, prepared.Analyzed, prepared.Scope.ModulePaths, references, cancellationToken,
            concurrentBuild: false);
        if (load.Stage is null) return null;
        return new SchemaBatch(
            load.Stage, load.Diagnostics, prepared.BranchTables,
            slice.ToDictionary(s => s.Id, s => prepared.Selected[s.Id]), dispatch, wrapEntry);
    }

    private static IVariantBatch AssembleBatch(PreparedScope prepared, SchemaBatch?[] chunks)
    {
        if (chunks.Length == 1)
            return chunks[0] is { } single ? single : SchemaBatch.Empty;

        var live = new List<SchemaBatch>(chunks.Length);
        var byId = new Dictionary<int, SchemaBatch>(prepared.OrderedSplices.Count);
        for (var c = 0; c < chunks.Length; c++)
        {
            if (chunks[c] is not { } batch) continue;
            live.Add(batch);
            var start = c * MaxSplicesPerAssembly;
            var end = Math.Min(start + MaxSplicesPerAssembly, prepared.OrderedSplices.Count);
            for (var i = start; i < end; i++)
                byId[prepared.OrderedSplices[i].Id] = batch;
        }
        return live.Count == 0 ? SchemaBatch.Empty : new CompositeSchemaBatch(live, byId);
    }

    // Compiles every scope's schema chunks in one flat parallel pool so large
    // scopes never starve idle cores at the tail and Roslyn never oversubscribes.
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope",
        Justification = "Ownership of every loaded batch transfers to the returned array.")]
    public static IVariantBatch[] PrepareAll(
        IReadOnlyList<(MutationScope Scope, IReadOnlyList<VariantBatchRequest> Requests)> groups,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        MetadataReference[] references,
        ParallelOptions parallelOptions,
        Action? onGroupCompleted,
        CancellationToken cancellationToken)
    {
        var prepared = new PreparedScope?[groups.Count];
        var serial = new ParallelOptions { MaxDegreeOfParallelism = 1, CancellationToken = cancellationToken };
        var spliceParallel = groups.Count >= parallelOptions.MaxDegreeOfParallelism ? serial : parallelOptions;
        Parallel.For(0, groups.Count, parallelOptions, g =>
        {
            prepared[g] = AnalyzeAndSplice(groups[g].Scope, config, groups[g].Requests, spliceParallel);
            if (prepared[g] is null) onGroupCompleted?.Invoke();
        });

        var work = new List<(int Group, int Chunk, List<(int Id, MutationSchema.Splice Splice)> Slice)>();
        var chunkArrays = new SchemaBatch?[groups.Count][];
        var remaining = new int[groups.Count];
        for (var g = 0; g < groups.Count; g++)
        {
            if (prepared[g] is not { } p) continue;
            var chunkCount = (p.OrderedSplices.Count + MaxSplicesPerAssembly - 1) / MaxSplicesPerAssembly;
            chunkArrays[g] = new SchemaBatch?[chunkCount];
            remaining[g] = chunkCount;
            for (var c = 0; c < chunkCount; c++)
            {
                var start = c * MaxSplicesPerAssembly;
                var count = Math.Min(MaxSplicesPerAssembly, p.OrderedSplices.Count - start);
                work.Add((g, c, p.OrderedSplices.GetRange(start, count)));
            }
        }

        try
        {
            Parallel.For(0, work.Count, parallelOptions, w =>
            {
                var item = work[w];
                chunkArrays[item.Group][item.Chunk] = CompileChunk(
                    prepared[item.Group]!, item.Slice, references, dispatch: true, wrapEntry: null, cancellationToken);
                if (Interlocked.Decrement(ref remaining[item.Group]) == 0)
                    onGroupCompleted?.Invoke();
            });
        }
        catch
        {
            foreach (var chunks in chunkArrays)
            {
                if (chunks is null) continue;
                foreach (var chunk in chunks)
                    chunk?.Dispose();
            }
            throw;
        }

        var results = new IVariantBatch[groups.Count];
        for (var g = 0; g < groups.Count; g++)
            results[g] = prepared[g] is { } p ? AssembleBatch(p, chunkArrays[g]) : SchemaBatch.Empty;
        return results;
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
        var prepared = AnalyzeAndSplice(scope, config, requests, parallelOptions);
        if (prepared is null) return SchemaBatch.Empty;

        var chunkCount = (prepared.OrderedSplices.Count + MaxSplicesPerAssembly - 1) / MaxSplicesPerAssembly;
        var chunks = new SchemaBatch?[chunkCount];
        try
        {
            if (chunkCount == 1)
            {
                chunks[0] = CompileChunk(prepared, prepared.OrderedSplices, references, dispatch, wrapEntry, cancellationToken);
            }
            else
            {
                Parallel.For(0, chunkCount, parallelOptions, chunkIndex =>
                {
                    var start = chunkIndex * MaxSplicesPerAssembly;
                    var count = Math.Min(MaxSplicesPerAssembly, prepared.OrderedSplices.Count - start);
                    var slice = prepared.OrderedSplices.GetRange(start, count);
                    chunks[chunkIndex] = CompileChunk(prepared, slice, references, dispatch, wrapEntry, cancellationToken);
                });
            }
        }
        catch
        {
            foreach (var chunk in chunks)
                chunk?.Dispose();
            throw;
        }

        return AssembleBatch(prepared, chunks);
    }

    private sealed class CompositeSchemaBatch(
        List<SchemaBatch> batches,
        Dictionary<int, SchemaBatch> byId) : IVariantBatch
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
        private IReadOnlyList<VerifyEntry>? _entries;
        private FieldInfo? _active;
        private readonly bool _dispatch;
        private readonly object _lifetime = new();
        private int _admitted;
        private bool _disposed;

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
                _entries = wrapEntry is null
                    ? stage.DiscoverManifestEntries()
                    : stage.DiscoverManifestEntries().Select(wrapEntry).ToList();
                _active = stage.LoadContext.Assemblies
                    .Select(a => a.GetType(MutationSchema.SwitchTypeName))
                    .OfType<Type>()
                    .Single()
                    .GetField("Active", BindingFlags.Public | BindingFlags.Static)!;
            }
        }

        public bool Contains(int id) => _selected.ContainsKey(id);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public ExecutionStage.RunFragment Run(int id, CancellationToken cancellationToken)
        {
            ExecutionStage stage;
            IReadOnlyList<VerifyEntry> entries;
            FieldInfo active;
            lock (_lifetime)
            {
                ObjectDisposedException.ThrowIf(_disposed || _stage is null, this);
                (stage, entries, active) = (_stage!, _entries!, _active!);
                _admitted++;
            }
            try
            {
                var selected = _selected[id];
                var chosen = entries.Where(e => selected.Contains((e.TargetFunction, e.Name))).ToList();
                // The switch is thread-static, so variants run in parallel on separate threads.
                if (_dispatch) active.SetValue(null, id);
                return new ExecutionStage.RunFragment(
                    _diagnostics, stage.Execute(chosen, cancellationToken, recordCalls: false), _branchTables, Executed: true);
            }
            finally
            {
                active.SetValue(null, 0);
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
                (_stage, _entries, _active) = (null, null, null);
            }
            stage?.Dispose();
        }
    }
}
