using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Compiler.Syntax;
using Trulic.Runtime;
using Trulic.Verification.Internal;

namespace Trulic.Verification.Mutation;

/// <summary>The baseline of a pure mutation scope, from its rows run on the Core-IR evaluator instead of compiled C#
/// (ADR-0049). The editor's live mutation takes it, so a pure import closure needs no Roslyn compile and no load
/// context before its variants run.</summary>
internal static class EvaluatedMutationBaseline
{
    /// <summary>Runs every row of the modules in <paramref name="runModuleNames"/> on an evaluator over
    /// <paramref name="analysis"/>, and builds the baseline from their results, the evaluator's branch tables and
    /// <paramref name="sources"/>, the parse of each module by name.
    /// Returns null, with the reason in <paramref name="refusal"/>, when the evaluator cannot lower the program or
    /// refuses a row: the baseline then runs as compiled C#.</summary>
    public static Result<MutationBaseline, MutationBaselineRejection>? Capture(
        AnalysisResult analysis,
        IReadOnlyList<string> modulePaths,
        IReadOnlyDictionary<string, SourceModule> sources,
        IReadOnlySet<string> runModuleNames,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        string? configDirectory,
        out string? refusal,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(analysis);
        ArgumentNullException.ThrowIfNull(runModuleNames);
        CoreEvaluator evaluator;
        try
        {
            evaluator = CoreEvaluator.Build(analysis.Modules, modulePaths, config, typed: analysis.Analyses);
        }
#pragma warning disable CA1031 // A program the evaluator cannot lower runs as compiled C#; the reason is reported.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            refusal = $"the evaluator cannot lower the program: {ex.Message}";
            return null;
        }

        var moduleNames = analysis.Modules.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        var rows = evaluator.Rows
            .Where(row => MutationScope.ResolveModuleName(row.Entry.TargetFunction, moduleNames.Contains) is { } module
                && runModuleNames.Contains(module))
            .ToList();
        var results = VerificationExecutor.Run(
            rows.Select(row => row.Entry).ToList(), recordCalls: true, captureTraceOnFailure: true, cancellationToken);
        if (rows.FirstOrDefault(row => row.Refusal is not null) is { } refused)
        {
            refusal = $"{refused.Entry.TargetFunction} {refused.Entry.Name}: {refused.Refusal}";
            return null;
        }

        refusal = null;
        var run = new VerifyRun(analysis.Diagnostics, results)
        {
            Modules = analysis.Modules,
            ModulePaths = modulePaths,
            BranchTables = evaluator.BranchTables,
            Sources = sources,
        };
        return MutationBaseline.From(run, config, configDirectory, skipFailedDeclarations: true);
    }
}
