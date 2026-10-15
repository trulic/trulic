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
using Trulic.Verification.Internal;

namespace Trulic.Verification.Mutation;

/// <summary>
/// Spike (#1201): the execution stage for many variants at once. It emits the
/// baseline once, splices each variant's changed method into it
/// (<see cref="MutationSchema"/>), compiles one assembly, and runs each
/// variant's selected rows with the variant's id active on the thread.
/// Variants it cannot splice are left out of the result, and the caller runs
/// them one by one as before.
/// </summary>
internal static class MutationSchemaStage
{
    public sealed record Request(int Id, IReadOnlyList<ModuleDecl> AnalyzedModules, HashSet<(string, string)> Selected);

    public static Dictionary<int, ExecutionStage.RunFragment> Run(
        MutationBaseline baseline,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        MetadataReference[] references,
        IReadOnlyList<Request> requests,
        ParallelOptions parallelOptions,
        CancellationToken cancellationToken,
        out string report)
    {
        var result = new Dictionary<int, ExecutionStage.RunFragment>();
        var timing = Environment.GetEnvironmentVariable("TRULIC_MUTATION_TIMING") == "1";
        var clock = System.Diagnostics.Stopwatch.StartNew();
        void Phase(string name)
        {
            if (timing) Console.Error.WriteLine($"[mutation-timing]   schema.{name} {clock.Elapsed.TotalSeconds:F2}s");
            clock.Restart();
        }
        var analyzed = SemanticAnalyzer.Analyze(
            baseline.Modules, config, baseline.AbsolutePaths, baseline.ConfigDirectory).Modules.ToList();
        var baseSources = VerificationPipeline.EmitAll(analyzed, baseline.ModulePaths, config, out var branchTables);

        Phase("baseline-emit");
        var splices = new ConcurrentBag<(int Id, MutationSchema.Splice Splice)>();
        var reasons = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var baselineFiles = new MutationSchema.Baseline(baseSources);
        long emitTicks = 0, findTicks = 0;
        Parallel.ForEach(requests, parallelOptions, request =>
        {
            var t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            var variantSources = VerificationPipeline.EmitAll(request.AnalyzedModules, baseline.ModulePaths, config);
            var t1 = System.Diagnostics.Stopwatch.GetTimestamp();
            var splice = MutationSchema.Find(baselineFiles, variantSources, out var reason);
            Interlocked.Add(ref emitTicks, t1 - t0);
            Interlocked.Add(ref findTicks, System.Diagnostics.Stopwatch.GetTimestamp() - t1);
            if (splice is null) reasons.AddOrUpdate(reason!, 1, (_, n) => n + 1);
            else splices.Add((request.Id, splice));
        });
        Phase($"variant-emit-and-find (cpu: emit {emitTicks / (double)System.Diagnostics.Stopwatch.Frequency:F2}s, find {findTicks / (double)System.Diagnostics.Stopwatch.Frequency:F2}s)");
        var reasonText = string.Join(", ", reasons.Select(kv => $"{kv.Key}={kv.Value}"));
        if (splices.IsEmpty)
        {
            report = $"nothing spliced ({reasonText})";
            return result;
        }

        var sources = MutationSchema.Build(baseSources, splices.OrderBy(s => s.Id).ToList());
        var implSources = VerificationPipeline.CollectExternImplSources(
            analyzed, baseline.ModulePaths, out var implDiagnostics, out var implHintNames);
        sources.AddRange(implSources);
        Phase("build");
        var (assembly, loadContext, compileDiagnostics) = VerificationPipeline.CompileInMemory(
            sources, references, cancellationToken, implHintNames);
        Phase("compile");
        if (assembly is null || loadContext is null
            || VerificationPipeline.HasErrors(implDiagnostics) || VerificationPipeline.HasErrors(compileDiagnostics))
        {
            loadContext?.Unload();
            report = $"schema compile failed: {(compileDiagnostics.Count > 0 ? compileDiagnostics[0].Message : "no diagnostics")}";
            return result;
        }

        try
        {
            RunAll(assembly, splices.Select(s => s.Id).ToList(), requests, branchTables, result, parallelOptions, cancellationToken);
            Phase("run");
        }
        finally
        {
            loadContext.Unload();
        }
        report = reasonText.Length == 0 ? "all spliced" : $"not spliced: {reasonText}";
        return result;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunAll(
        Assembly assembly,
        IReadOnlyList<int> ids,
        IReadOnlyList<Request> requests,
        IReadOnlyDictionary<string, IReadOnlyList<Trulic.Compiler.CodeGen.EmittedBranchSite>> branchTables,
        Dictionary<int, ExecutionStage.RunFragment> result,
        ParallelOptions parallelOptions,
        CancellationToken cancellationToken)
    {
        var active = assembly.GetType(MutationSchema.SwitchTypeName)!.GetField("Active")!;
        var entries = ManifestLoader.DiscoverEntries(assembly);
        var byId = requests.ToDictionary(r => r.Id);
        // Negative control: with the switch never set, every variant runs the
        // baseline method, so no variant may be distinguished by a row.
        var control = Environment.GetEnvironmentVariable("TRULIC_MUTATION_SCHEMA_CONTROL") == "1";
        var fragments = new ConcurrentDictionary<int, ExecutionStage.RunFragment>();
        Parallel.ForEach(ids, parallelOptions, id =>
        {
            var selected = byId[id].Selected;
            var chosen = entries.Where(e => selected.Contains((e.TargetFunction, e.Name))).ToList();
            if (!control) active.SetValue(null, id);
            try
            {
                var rows = VerificationExecutor.Run(chosen, cancellationToken);
                fragments[id] = new ExecutionStage.RunFragment(
                    Array.Empty<Trulic.Compiler.Diagnostics.Diagnostic>(), rows, branchTables, Executed: true);
            }
            finally
            {
                active.SetValue(null, 0);
            }
        });
        foreach (var kv in fragments) result[kv.Key] = kv.Value;
    }
}
