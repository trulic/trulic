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
        if (splices.IsEmpty) return SchemaBatch.Empty;

        var orderedSplices = splices.OrderBy(s => s.Id).ToList();
        var selected = requests.ToDictionary(r => r.Id, r => r.Selected);

        if (orderedSplices.Count <= MaxSplicesPerAssembly)
        {
            var sources = MutationSchema.Build(baselineFiles, orderedSplices);
            var load = ExecutionStage.LoadEmitted(
                sources, branchTables, analyzed, scope.ModulePaths, references, cancellationToken,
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
                var sources = MutationSchema.Build(baselineFiles, slice);
                var load = ExecutionStage.LoadEmitted(
                    sources, branchTables, analyzed, scope.ModulePaths, references, cancellationToken,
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

        var live = new List<SchemaBatch>(chunkCount);
        var byId = new Dictionary<int, SchemaBatch>(orderedSplices.Count);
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
