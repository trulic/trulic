using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.CoreIr.Evaluation;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.Internal;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Mutation;

/// <summary>Runs the variants of a pure mutation scope on the Core-IR evaluator instead of compiled C# (ADR-0049).
/// <para>A scope uses the evaluator only after its baseline rows, run on the evaluator, give the same evidence as the
/// baseline's emitted C# (the continuous oracle). The check builds the evaluator as a variant's run builds it: over the
/// mutation analysis of the scope. A variant that selects a row the evaluator refused, a variant the evaluator refuses,
/// and every variant of a scope where the evidence differs run as compiled C#.</para></summary>
internal static class MutationEvaluatorStage
{
    /// <summary>What the baseline rows of one scope showed on the evaluator.</summary>
    /// <param name="Trusted">No row's evidence differs from the emitted C#.</param>
    /// <param name="Rows">The rows the evaluator ran with the emitted evidence. A variant runs on the evaluator only when
    /// it selects none but these.</param>
    /// <param name="Refusals">One line per row the evaluator refused.</param>
    /// <param name="Differences">One line per field where a row's evidence differs, or why the scope did not build.</param>
    internal sealed record ScopeTrust(
        bool Trusted,
        IReadOnlySet<(string TargetFunction, string EntryName)> Rows,
        IReadOnlyList<string> Refusals,
        IReadOnlyList<string> Differences)
    {
        public bool Admits(IReadOnlySet<(string TargetFunction, string EntryName)> selected) =>
            Trusted && selected.All(Rows.Contains);
    }

    /// <summary>Runs every baseline oracle row of <paramref name="scope"/> on an evaluator built over the mutation
    /// analysis of the scope, and compares each result with the baseline's emitted result.</summary>
    public static ScopeTrust CheckScope(
        MutationBaseline baseline,
        MutationScope scope,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        CancellationToken cancellationToken,
        AnalysisResult? analysis = null)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(scope);
        using var workScope = VerificationWork.Current.Value?.Scope("parity");
        var none = new HashSet<(string, string)>();
        analysis ??= SemanticAnalyzer.AnalyzeForMutation(scope.Modules, config, scope.AbsolutePaths, scope.ConfigDirectory);
        if (VerificationPipeline.TheBuildRejects(baseline.Judging(analysis), config))
            return new ScopeTrust(false, none, [], [$"scope {scope.Key}: the baseline scope does not analyze on its own"]);
        var evaluator = TryBuild(
            scope.ForRun(analysis.Modules, baseline.Modules), scope.RunModulePaths, config, analysis.Analyses, out var failure);
        if (evaluator is null)
            return new ScopeTrust(false, none, [], [$"scope {scope.Key}: {failure}"]);

        var emitted = baseline.OracleRows
            .Where(r => scope.Holds(r.TargetFunction))
            .ToLookup(r => (r.TargetFunction, r.EntryName));
        var evaluated = evaluator.Rows.ToLookup(e => (e.Entry.TargetFunction, e.Entry.Name));
        var trusted = new HashSet<(string, string)>();
        var refusals = new List<string>();
        var differences = new List<string>();
        foreach (var group in emitted.OrderBy(g => g.Key.TargetFunction, StringComparer.Ordinal).ThenBy(g => g.Key.EntryName, StringComparer.Ordinal))
        {
            var key = group.Key;
            var left = group.ToList();
            var right = evaluated[key].ToList();
            if (left.Count != right.Count)
            {
                differences.Add($"{key.TargetFunction} {key.EntryName}: {left.Count} emitted row(s), {right.Count} evaluated row(s)");
                continue;
            }
            var agrees = true;
            for (var k = 0; k < left.Count; k++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var row = right[k];
                var result = VerificationExecutor.Run([row.Entry], recordCalls: true, captureTraceOnFailure: true, cancellationToken)[0];
                if (row.Refusal is { } refusal)
                {
                    refusals.Add($"{key.TargetFunction} {key.EntryName}: {refusal}");
                    agrees = false;
                    continue;
                }
                foreach (var difference in CoreEvaluatorParity.Differences(left[k], baseline.BranchTables, result, evaluator.BranchTables))
                {
                    differences.Add($"{key.TargetFunction} {key.EntryName}: {difference}");
                    agrees = false;
                }
            }
            if (agrees)
                trusted.Add(key);
        }
        return new ScopeTrust(differences.Count == 0, trusted, refusals, differences);
    }

    /// <summary>Runs the rows <paramref name="selected"/> of one variant on an evaluator over
    /// <paramref name="runModules"/>, bound over the typing of <paramref name="typed"/> where it holds a module. Returns
    /// null, with the reason in <paramref name="refusal"/>, when the evaluator refuses the program or any selected row.</summary>
    public static ExecutionStage.RunFragment? RunVariant(
        IReadOnlyList<ParsedModule> runModules,
        IReadOnlyList<string> runModulePaths,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        ModuleAnalysisSet? typed,
        IReadOnlySet<(string TargetFunction, string EntryName)> selected,
        out string? refusal,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(selected);
        var evaluator = TryBuild(runModules, runModulePaths, config, typed, out refusal);
        if (evaluator is null)
            return null;

        var entries = evaluator.Rows.Where(e => selected.Contains((e.Entry.TargetFunction, e.Entry.Name))).ToList();
        if (entries.Select(e => (e.Entry.TargetFunction, e.Entry.Name)).Distinct().Count() != selected.Count)
        {
            refusal = "the evaluator does not have every selected row";
            return null;
        }
        var results = new List<VerificationResult>(entries.Count);
        foreach (var row in entries)
        {
            var result = VerificationExecutor.Run([row.Entry], recordCalls: false, captureTraceOnFailure: false, cancellationToken)[0];
            if (row.Refusal is { } reason)
            {
                refusal = $"{row.Entry.TargetFunction} {row.Entry.Name}: {reason}";
                return null;
            }
            results.Add(result);
        }
        return new ExecutionStage.RunFragment([], results, evaluator.BranchTables, Executed: true);
    }

    private static CoreEvaluator? TryBuild(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        Trulic.Compiler.Config.TrulicProjectConfig? config,
        ModuleAnalysisSet? typed,
        out string? failure)
    {
        try
        {
            failure = null;
            return CoreEvaluator.Build(modules, modulePaths, config, typed: typed);
        }
#pragma warning disable CA1031 // A program the evaluator cannot lower runs as compiled C#; the reason is reported.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            failure = $"the evaluator cannot lower the program: {ex.Message}";
            return null;
        }
    }
}

/// <summary>How a mutation run used the Core-IR evaluator (ADR-0049).</summary>
/// <param name="Variants">The variants whose rows ran on the evaluator.</param>
/// <param name="Fallbacks">Each variant the evaluator refused, which ran as compiled C#, and why.</param>
/// <param name="Refusals">Each baseline row the evaluator refused; a variant that selects one runs as compiled C#.</param>
/// <param name="Disagreements">Each baseline row whose evidence on the evaluator differs from the emitted C#; every
/// variant of its scope runs as compiled C#.</param>
internal sealed record MutationEvaluatorUse(
    int Variants,
    IReadOnlyList<string> Fallbacks,
    IReadOnlyList<string> Refusals,
    IReadOnlyList<string> Disagreements)
{
    public static MutationEvaluatorUse None { get; } = new(0, [], [], []);

    /// <summary>The variants whose analysis ran over their changed function only (<c>IncrementalAnalysis</c>).</summary>
    public int IncrementalAnalyses { get; init; }

    /// <summary>Why the other variants were analyzed in full: one line per reason, with its count of variants.</summary>
    public IReadOnlyList<string> FullAnalyses { get; init; } = [];
}
