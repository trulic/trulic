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
        bool dispatch = true)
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
            splices.ToDictionary(s => s.Id, s => selected[s.Id]), dispatch);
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

        public SchemaBatch(
            ExecutionStage? stage,
            IReadOnlyList<Trulic.Compiler.Diagnostics.Diagnostic> diagnostics,
            IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables,
            Dictionary<int, IReadOnlySet<(string TargetFunction, string EntryName)>> selected,
            bool dispatch)
        {
            _dispatch = dispatch;
            _stage = stage;
            _diagnostics = diagnostics;
            _branchTables = branchTables;
            _selected = selected;
            if (stage is not null)
            {
                _entries = stage.DiscoverManifestEntries();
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
            var stage = _stage ?? throw new ObjectDisposedException(nameof(SchemaBatch));
            var selected = _selected[id];
            var chosen = _entries!.Where(e => selected.Contains((e.TargetFunction, e.Name))).ToList();
            // The switch is thread-static, so variants run in parallel on separate threads.
            if (_dispatch) _active!.SetValue(null, id);
            try
            {
                return new ExecutionStage.RunFragment(
                    // A variant's rows are scored, and their call records
                    // have no reader: they record none (#1281).
                    _diagnostics, stage.Execute(chosen, cancellationToken, recordCalls: false), _branchTables, Executed: true);
            }
            finally
            {
                _active!.SetValue(null, 0);
            }
        }

        public void Dispose()
        {
            _entries = null;
            _active = null;
            _stage?.Dispose();
            _stage = null;
        }
    }
}
