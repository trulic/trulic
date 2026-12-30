using System.Globalization;
using Spectre.Console;
using Trulic.Cli.Output;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Verification;
using Trulic.Verification.Mutation;

namespace Trulic.Cli.Build;

internal sealed record MutationGateResult(
    int Errors,
    IReadOnlyDictionary<string, MutationRatchet.Entry>? Evidence,
    IReadOnlyList<AttributedDiagnostic>? ErrorDiagnostics = null,
    IReadOnlySet<string>? SkippedTargets = null,
    string? Failure = null);

internal static class MutationGate
{
    public const string BaselineFileName = MutationGateRunner.BaselineFileName;

    private static readonly AsyncLocal<IMutationProgress?> Observer = new();

    internal static IDisposable Observe(IMutationProgress observer)
    {
        var previous = Observer.Value;
        Observer.Value = observer;
        return new Restore(() => Observer.Value = previous);
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }

    private sealed class Both(IMutationProgress first, IMutationProgress second) : IMutationProgress
    {
        public void Planned(IReadOnlyList<MutationVariant> variants) { first.Planned(variants); second.Planned(variants); }

        public void PhaseStarted(MutationPhase phase, int items, int cached) { first.PhaseStarted(phase, items, cached); second.PhaseStarted(phase, items, cached); }

        public void Advanced(MutationPhase phase) { first.Advanced(phase); second.Advanced(phase); }

        public void Assessed(MutationVariantResult result, TimeSpan spent) { first.Assessed(result, spent); second.Assessed(result, spent); }

        public void EvaluatorUsed(MutationEvaluatorUse use) { first.EvaluatorUsed(use); second.EvaluatorUsed(use); }
    }

    public static MutationGateResult Run(
        TrulicRoot system,
        VerifyRun run,
        bool updateBaseline,
        bool hasErrorDiagnostics,
        bool hasFailingStates,
        CancellationToken cancellationToken,
        bool verbose = false,
        string? displayRoot = null,
        Action<MutationGateOutcome>? suggest = null,
        MutationGateRunner.Snapshot? preloadedBaseline = null)
    {
        // A workspace compile names a member's files from the workspace folder.
        string? Shown(string? file) => displayRoot is null || file is null || Path.IsPathRooted(file)
            ? file
            : Path.GetRelativePath(displayRoot, Path.Combine(system.Directory, file));
        var github = GitHubActions.Current;
        MutationProgressDisplay? display = null;

        var outcome = MutationGateRunner.Run(
            system.Directory,
            system.Config,
            run,
            updateBaseline,
            hasErrorDiagnostics,
            hasFailingStates,
            executeWithProgress: (execContext, execute) =>
            {
                var tally = new MutationProgressTally(TimeProvider.System);
                display = new MutationProgressDisplay(
                    AnsiConsole.Console, tally, TimeProvider.System,
                    OutputPolicy.OutputPolicyFunctions.ProgressStyleOf(
                        Console.IsOutputRedirected, AnsiConsole.Console.Profile.Capabilities.Interactive),
                    verbose, github, displayRoot ?? system.Directory,
                    new MutationReuse(execContext.ReusedVariants, execContext.ReusedDeclarations),
                    survivor => $"  survived {survivor.Variant.TargetFqn}: {execContext.Edit(survivor.Variant)}"
                        + At(Shown(MutationGateRunner.SourceFileOf(system.Directory, execContext.Baseline, survivor.Variant.TargetFqn)), survivor.Variant));
                var progress = Observer.Value is { } observer ? new Both(tally, observer) : (IMutationProgress)tally;
                return display.Run(() => execute(progress));
            },
            onCancelled: cancelled => display?.End(cancelled),
            preloadedBaseline,
            cancellationToken);

        switch (outcome.Status)
        {
            case MutationGateStatus.FailedPreflight:
                AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(outcome.PreflightError ?? "mutation analysis failed.")}");
                return new MutationGateResult(outcome.Errors, outcome.Evidence, Failure: outcome.PreflightError);

            case MutationGateStatus.SkippedHasErrors:
                AnsiConsole.MarkupLine("[yellow]Mutation analysis skipped: the build has errors.[/]");
                return new MutationGateResult(0, null);
        }

        var errorDiagnostics = new List<AttributedDiagnostic>();
        var moduleByCanonicalFile = new Dictionary<string, string>(ProjectFolders.Comparer);
        for (var i = 0; i < run.Modules.Count && i < run.ModulePaths.Count; i++)
            moduleByCanonicalFile.TryAdd(ProjectFolders.Canonical(run.ModulePaths[i]), run.Modules[i].Name);

        foreach (var emitted in outcome.Diagnostics ?? [])
        {
            var shown = Shown(emitted.SourceFile);
            DiagnosticOutput.WriteDiagnosticLine(emitted.Diagnostic, shown);
            if (emitted.Diagnostic.Severity == DiagnosticSeverity.Error)
            {
                string? moduleName = null;
                if (emitted.SourceFile is not null)
                {
                    var full = Path.IsPathRooted(emitted.SourceFile)
                        ? emitted.SourceFile
                        : Path.GetFullPath(Path.Combine(system.Directory, emitted.SourceFile));
                    moduleByCanonicalFile.TryGetValue(ProjectFolders.Canonical(full), out moduleName);
                }
                errorDiagnostics.Add(new AttributedDiagnostic(moduleName, emitted.Diagnostic, shown, emitted.Owner));
            }
        }

        if (outcome.LossMessage is not null)
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(outcome.LossMessage)}[/]");

        if (outcome.WrittenBaselinePath is not null)
            AnsiConsole.MarkupLine($"Mutation baseline written to [blue]{Markup.Escape(outcome.WrittenBaselinePath)}[/].");

        var all = outcome.AllVariants ?? [];
        var targets = outcome.SkippedTargets;
        var skipped = targets is { Count: > 0 }
            ? $"; {targets.Count} declaration(s) skipped due to failed or unverified rows: {Markup.Escape(string.Join(", ", targets.Order(StringComparer.Ordinal)))}"
            : "";
        var comparison = outcome.StoredBaselineCount switch
        {
            > 0 => $" (against {BaselineFileName})",
            0 when !outcome.BaselineExisted && !updateBaseline && !hasFailingStates && targets is { Count: 0 }
                => " (use --update-baseline to record a baseline)",
            _ => "",
        };
        AnsiConsole.MarkupLine(
            $"Mutation: {outcome.MeasuredVariants} variant(s) from {outcome.MeasuredDeclarations} changed declaration(s) with variants{comparison}, "
            + $"{all.Count(variant => variant.Verdict == DocMutationVerdict.Indistinguishable)} survivor(s){skipped}.");
        if (verbose && outcome.UnmeasuredExchanges > 0)
            AnsiConsole.MarkupLine($"Mutation: {outcome.UnmeasuredExchanges} exchange(s) of two arms or checks not measured; no input was found that the order decides.");

        github?.AppendStepSummary(StepSummary(
            all,
            outcome.MeasuredVariants,
            outcome.MeasuredDeclarations,
            outcome.ReusedDeclarations,
            outcome.DiagnosticsByKey ?? new Dictionary<(string, string, string, int), Diagnostic>(),
            variant =>
            {
                var (site, file, edit) = outcome.LocateSite!(variant);
                return (site, Shown(file), edit);
            },
            display?.Slowest() ?? []));

        suggest?.Invoke(outcome);
        return new MutationGateResult(outcome.Errors, outcome.Evidence, errorDiagnostics, targets, outcome.LossMessage);
    }

    internal static string StepSummary(
        IReadOnlyList<DocMutationVariant> all,
        int measuredVariants,
        int measuredDeclarations,
        int reusedDeclarations,
        IReadOnlyDictionary<(string Target, string Op, string Edit, int Occurrence), Diagnostic> diagnostics,
        Func<DocMutationVariant, (MutationVariant Site, string? SourceFile, string Edit)> locate,
        IReadOnlyList<(string Target, TimeSpan Spent, int Variants)> slowest)
    {
        var counts = DocMutationCounts.Of(all);
        var text = new System.Text.StringBuilder();
        text.Append("### Mutation analysis\n\n");
        text.Append(CultureInfo.InvariantCulture, $"Measured {measuredVariants} variant(s) in {measuredDeclarations} changed declaration(s); reused {reusedDeclarations} unchanged declaration(s).\n\n");
        text.Append("| Verdict | Variants |\n| --- | ---: |\n");
        foreach (var (label, count) in new[]
        {
            ("Told apart by a row", counts.ByRow), ("Told apart by a defect", counts.ByDefect),
            ("Rejected by analysis", counts.ByAnalysis), ("Told apart by a proof", counts.ByProof),
            ("Equivalent (Z3)", counts.EquivalentZ3), ("Equivalent (exhaustive)", counts.EquivalentExhaustive),
            ("Survived", counts.Survivors), ("No independent oracle", counts.NoIndependentOracle),
            ("Unassessed", counts.Unassessed), ("Total", counts.Variants),
        })
            text.Append(CultureInfo.InvariantCulture, $"| {label} | {count} |\n");
        var survivors = all.Where(variant => variant.Verdict == DocMutationVerdict.Indistinguishable).ToList();
        if (survivors.Count > 0)
        {
            text.Append("\n**Survivors**\n\n");
            foreach (var survivor in survivors)
            {
                var (site, file, edit) = locate(survivor);
                var code = diagnostics.TryGetValue((survivor.Subject, survivor.Op, survivor.Edit, survivor.Occurrence), out var diagnostic)
                    ? $" ({diagnostic.Code} {diagnostic.Severity.ToString().ToLowerInvariant()})" : "";
                var location = At(file, site);
                text.Append(CultureInfo.InvariantCulture, $"- `{survivor.Subject}`{(location.Length == 0 ? "" : " " + CodeSpan(location.TrimStart()))}: {edit}{code}\n");
            }
        }
        if (slowest.Count > 0)
        {
            text.Append("\n**Slowest declarations**\n\n");
            foreach (var (target, spent, variants) in slowest)
                text.Append(CultureInfo.InvariantCulture, $"- {MutationProgressDisplay.Duration(spent)} `{target}`, {variants} variant(s)\n");
        }
        return text.Append('\n').ToString();
    }

    internal static string CodeSpan(string text)
    {
        var longest = 0;
        for (var i = 0; i < text.Length;)
        {
            var run = 0;
            while (i < text.Length && text[i] == '`') { run++; i++; }
            longest = Math.Max(longest, run);
            if (run == 0) i++;
        }
        var fence = new string('`', longest + 1);
        var padded = text.StartsWith('`') || text.EndsWith('`') ? " " + text + " " : text;
        return fence + padded + fence;
    }

    private static string At(string? sourceFile, MutationVariant site) =>
        DiagnosticOutput.Position(sourceFile, site.Location.Line, site.Location.Column) is { Length: > 0 } position ? " " + position : "";
}
