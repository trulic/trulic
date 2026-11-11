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

/// <summary>
/// The production <see cref="IVariantBatchStage"/> (ADR-0037): emit the
/// scope's baseline once, splice every variant that <see cref="MutationSchema.Find"/>
/// accepts, and load one assembly for all of them. With <c>dispatch</c>
/// false the batch never sets the switch, so every variant runs the baseline:
/// the negative control of <c>MutationBatchTests</c>.
/// </summary>
internal static class MutationSchemaStage
{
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
        // Host C# can keep state across rows and call any emitted method, and
        // no syntax walk proves it does not, so a scope with host code loads per variant.
        // The same test as MutationScope.RunIndicesOf, so a batch never sees a run set wider than its scope.
        if (scope.Modules.Any(module => module.ImplPaths.Count > 0))
            return SchemaBatch.Empty;
        var analyzed = SemanticAnalyzer.Analyze(
            scope.Modules, config, scope.AbsolutePaths, scope.ConfigDirectory).Modules.ToList();
        var baseSources = VerificationPipeline.EmitAll(analyzed, scope.ModulePaths, config, out var branchTables);
        var baselineFiles = new MutationSchema.Baseline(baseSources);

        var splices = new ConcurrentBag<(int Id, MutationSchema.Splice Splice)>();
        Parallel.ForEach(requests, parallelOptions, request =>
        {
            var variantSources = VerificationPipeline.EmitAll(request.AnalyzedModules, scope.ModulePaths, config);
            if (MutationSchema.Find(baselineFiles, variantSources, out _) is { } splice)
                splices.Add((request.Id, splice));
        });
        if (splices.IsEmpty) return SchemaBatch.Empty;

        var sources = MutationSchema.Build(baseSources, splices.OrderBy(s => s.Id).ToList());
        var load = ExecutionStage.LoadEmitted(
            sources, branchTables, analyzed, scope.ModulePaths, references, cancellationToken);
        // A schema that does not compile costs speed only: every variant then
        // runs the per-variant path.
        if (load.Stage is null) return SchemaBatch.Empty;

        var selected = requests.ToDictionary(r => r.Id, r => r.Selected);
        return new SchemaBatch(
            load.Stage, load.Diagnostics, branchTables,
            splices.ToDictionary(s => s.Id, s => selected[s.Id]), dispatch, wrapEntry);
    }

    /// <summary>
    /// A loaded schema. An admitted <see cref="Run"/> keeps the stage, entries
    /// and switch it took until its <c>finally</c> ends, even after
    /// <see cref="Dispose"/>: the runner abandons a call at its wall clock and
    /// disposes the batch without waiting. Dispose refuses new calls, and the
    /// last admitted call to end unloads the stage.
    /// </summary>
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
                    // A variant's rows are scored, and their call records
                    // have no reader: they record none (#1281).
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
