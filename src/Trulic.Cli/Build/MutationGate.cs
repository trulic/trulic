using System.Globalization;
using Spectre.Console;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Verification;
using Trulic.Verification.Mutation;
using Trulic.Cli.Output;
using MutationPolicyAdapter = Trulic.Verification.Mutation.MutationOutcomePolicy;

namespace Trulic.Cli.Build;

internal sealed record MutationGateResult(int Errors, IReadOnlyDictionary<string, MutationRatchet.Entry>? Evidence);

internal static class MutationGate
{
    public const string BaselineFileName = MutationRatchet.FileName;

    private static readonly AsyncLocal<IMutationProgress?> Observer = new();

    /// <summary>Test seam: the mutation step in this call context also
    /// reports its progress to <paramref name="observer"/>, so a test can
    /// cancel it at a chosen point. Dispose to restore.</summary>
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

    /// <summary>Reports each event to both sinks, the build's first.</summary>
    private sealed class Both(IMutationProgress first, IMutationProgress second) : IMutationProgress
    {
        public void Planned(IReadOnlyList<MutationVariant> variants) { first.Planned(variants); second.Planned(variants); }

        public void PhaseStarted(MutationPhase phase, int items, int cached) { first.PhaseStarted(phase, items, cached); second.PhaseStarted(phase, items, cached); }

        public void Advanced(MutationPhase phase) { first.Advanced(phase); second.Advanced(phase); }

        public void Assessed(MutationVariantResult result, TimeSpan spent) { first.Assessed(result, spent); second.Assessed(result, spent); }
    }
    public static MutationGateResult Run(
        TrulicRoot system,
        VerifyRun run,
        bool updateBaseline,
        bool hasErrorDiagnostics,
        bool hasFailingStates,
        CancellationToken cancellationToken,
        bool verbose = false)
    {
        var baselinePath = Path.Combine(system.Directory, BaselineFileName);

        if (updateBaseline && (hasErrorDiagnostics || hasFailingStates))
        {
            AnsiConsole.MarkupLine(
                $"[red]Error:[/] {BaselineFileName} not written: the build fails, so its hashes would record logic no passing row measured.");
            return new MutationGateResult(1, null);
        }

        if (updateBaseline)
        {
            // The failing set is policy for the build's verdict. A row that
            // failed or did not run measured nothing, whatever it says.
            var unmeasured = run.Results.Count(r => r.State == VerificationState.Failed
                || (r.State == VerificationState.Unverified
                    && VerificationStatePolicy.ClaimKindOf(r) == Trulic.Verification.VerificationPolicy.ClaimKind.Verify));
            if (unmeasured > 0 || MutationBaseline.SkippedTargetsOf(run).Count > 0)
            {
                AnsiConsole.MarkupLine(
                    $"[red]Error:[/] {BaselineFileName} not written: {unmeasured} verify row(s) failed or did not run, "
                    + "so its hashes would record logic no passing row measured, whatever verify.failOn says.");
                return new MutationGateResult(1, null);
            }
        }

        IReadOnlyDictionary<string, MutationRatchet.Entry> stored = new Dictionary<string, MutationRatchet.Entry>();
        var storedCatalog = MutationRatchet.CatalogVersion;
        var baselineExists = File.Exists(baselinePath);
        if (baselineExists)
        {
            var (read, problem) = MutationRatchet.Read(File.ReadAllText(baselinePath));
            if (read is not null)
            {
                stored = read.Entries;
                storedCatalog = read.Catalog;
            }
            else if (!updateBaseline)
            {
                AnsiConsole.MarkupLine(problem is MutationRatchet.ReadProblem.OlderSchema or MutationRatchet.ReadProblem.RetiredAcceptance
                    ? $"[red]Error:[/] {Markup.Escape(baselinePath)} uses retired mutation evidence (#1285). `trulic compile --update-baseline` rewrites it."
                    : $"[red]Error:[/] {Markup.Escape(baselinePath)} is not a readable mutation baseline. `trulic compile --update-baseline` rewrites it.");
                return new MutationGateResult(1, null);
            }
        }

        if (hasErrorDiagnostics)
        {
            AnsiConsole.MarkupLine("[yellow]Mutation analysis skipped: the build has errors.[/]");
            return new MutationGateResult(0, null);
        }

        // A declaration whose own rows failed is skipped, and every other
        // declaration still runs (Q48).
        var baselineResult = MutationBaseline.From(run, system.Config, system.Directory, skipFailedDeclarations: true);
        if (baselineResult.IsError)
        {
            var reason = Markup.Escape(baselineResult.Error.Reason);
            AnsiConsole.MarkupLine(updateBaseline
                ? $"[red]Error:[/] {BaselineFileName} not written: {reason}."
                : $"[red]Error:[/] mutation analysis could not run: {reason}.");
            return new MutationGateResult(1, null);
        }

        var baseline = baselineResult.Value;
        var current = MutationRatchet.Current(baseline.Modules, baseline.UntakenOutcomes);
        var currentMeasurements = MutationResults.Read(system.Directory);
        bool Changed(string target)
        {
            var hasCurrent = currentMeasurements.TryGetValue(target, out var live)
                && live.Logic == current[target].Logic && live.Rows == current[target].Rows;
            var complete = hasCurrent && live!.Verdicts is { } counts && live.Details is { } variants
                && counts == DocMutationCounts.Of(variants)
                && variants.All(variant => variant.Verdict != DocMutationVerdict.Unassessed);
            return !Trulic.Verification.MutationPolicy.MutationPolicyFunctions.ReuseEvidence(
                storedCatalog == MutationRatchet.CatalogVersion,
                !MutationRatchet.IsChanged(target, current, stored), hasCurrent, complete);
        }
        var reused = current.Keys.Where(target => !baseline.SkippedDeclarations.Contains(target) && !Changed(target)).ToList();
        var tally = new MutationProgressTally(TimeProvider.System);
        var github = GitHubActions.Current;
        var display = new MutationProgressDisplay(
            AnsiConsole.Console, tally, TimeProvider.System,
            OutputPolicy.OutputPolicyFunctions.ProgressStyleOf(
                Console.IsOutputRedirected, AnsiConsole.Console.Profile.Capabilities.Interactive),
            verbose, github, system.Directory,
            new MutationReuse(reused.Sum(target => currentMeasurements[target].Details!.Count), reused.Count),
            survivor => $"  survived {survivor.Variant.TargetFqn}: {RenderedEdit(survivor.Variant)}"
                + At(SourceFileOf(system.Directory, baseline, survivor.Variant.TargetFqn), survivor.Variant));
        using var runner = new MutationRunner();
        var report = display.Run(() => runner.Run(baseline, new MutationRunOptions
        {
            IncludeProofTier = true, CheckEquivalence = true,
            MaxDegreeOfParallelism = Environment.ProcessorCount,
            CacheRoot = system.Directory, TargetFilter = Changed,
            Progress = Observer.Value is { } observer ? new Both(tally, observer) : tally,
        }, cancellationToken));
        var identities = MutationRatchet.Identities(report.Variants.Select(result => result.Variant));
        var measured = report.Variants.GroupBy(result => result.Variant.TargetFqn, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<DocMutationVariant>)group.Select(result =>
                MutationEvidence.Of(result, identities[result.Variant], baseline.Modules
                    .Where(module => result.Variant.TargetFqn.StartsWith(module.Name + ".", StringComparison.Ordinal))
                    .OrderByDescending(module => module.Name.Length).First())).ToArray(), StringComparer.Ordinal);
        var evidence = new SortedDictionary<string, MutationRatchet.Entry>(StringComparer.Ordinal);
        foreach (var (target, entry) in current)
        {
            if (baseline.SkippedDeclarations.Contains(target)) continue;
            if (!Changed(target))
            {
                var live = currentMeasurements[target];
                evidence[target] = entry with { Verdicts = live.Verdicts, Variants = live.Details };
            }
            else
            {
                var variants = measured.GetValueOrDefault(target) ?? [];
                evidence[target] = entry with { Verdicts = DocMutationCounts.Of(variants), Variants = variants };
            }
        }
        var sites = new Dictionary<(string Target, string Op, string Edit, int Occurrence), MutationVariant>();
        MutationVariant Locate(DocMutationVariant variant)
        {
            var key = (variant.Subject, variant.Op, variant.Edit, variant.Occurrence);
            if (!sites.ContainsKey(key))
            {
                var catalog = runner.OrderedVariants(baseline, new MutationRunOptions(), new MutationOracleIndex(baseline))
                    .Select(item => item.Variant);
                foreach (var (candidate, identity) in MutationRatchet.Identities(catalog))
                    sites[(candidate.TargetFqn, identity.Op, identity.Edit, identity.Occurrence)] = candidate;
            }
            return sites.TryGetValue(key, out var found) ? found
                : throw new InvalidOperationException("Persisted mutation identity is absent from the current catalog: " + key);
        }
        foreach (var (target, entry) in evidence.ToArray())
        {
            var variants = entry.Variants!.Select(variant =>
            {
                var site = Locate(variant);
                var module = baseline.Modules.Where(module => variant.Subject.StartsWith(module.Name + ".", StringComparison.Ordinal))
                    .OrderByDescending(module => module.Name.Length).First();
                var owners = MutationEvidence.Owners(module, site);
                return variant.Owners.SequenceEqual(owners, StringComparer.Ordinal) ? variant : variant with { Owners = owners };
            }).ToArray();
            evidence[target] = entry with { Variants = variants };
        }
        var errors = 0;
        var diagnostics = new Dictionary<(string Target, string Op, string Edit, int Occurrence), Diagnostic>();
        var all = evidence.Values.SelectMany(entry => entry.Variants!).ToArray();
        foreach (var variant in all.Where(variant => variant.Verdict is DocMutationVerdict.EquivalentBySampling or DocMutationVerdict.Indistinguishable
            || variant.DiagnosticCode == DiagnosticCodes.ToolchainDisagreement))
        {
            var site = Locate(variant);
            var disputed = variant.DiagnosticCode == DiagnosticCodes.ToolchainDisagreement;
            if (!disputed && variant.Verdict == DocMutationVerdict.Indistinguishable
                && !MutationPolicyAdapter.SurfacesContractDiagnostic(MutationVariantOutcome.Indistinguishable,
                    baseline.Locate(variant.Subject)?.Function?.Visibility ?? Visibility.Public)) continue;
            // A disagreement between Z3 and the run is a toolchain defect
            // (#1049): locked, and reported whatever the function's visibility.
            var diagnostic = disputed
                ? new Diagnostic(DiagnosticCodes.ToolchainDisagreement,
                    $"Mutation equivalence of '{variant.Subject}' ({RenderedEdit(site)}): {variant.Cause}. "
                    + "Z3 and the run disagree, so the toolchain is wrong here. Report it with this variant; trulic.json cannot lower it."
                    // A variant the run tells apart is a survivor whatever Z3
                    // said, so it keeps the row that kills it.
                    + (variant.Equivalence == DocEquivalenceVerdict.Disproved ? Guidance(variant, site) : ""),
                    DiagnosticSeverity.Error, site.Location)
                : variant.Verdict == DocMutationVerdict.EquivalentBySampling
                ? new Diagnostic(variant.DiagnosticCode ?? throw new InvalidOperationException("Sampled equivalence needs a diagnostic code."),
                    $"Sampled mutation equivalence of '{variant.Subject}': {variant.Cause}.", DiagnosticSeverity.Warning, site.Location)
                : new Diagnostic(DiagnosticCodes.IndistinguishableMutationVariant,
                    $"Indistinguishable mutation variant of '{variant.Subject}': {RenderedEdit(site)} — "
                    + (variant.ExecutedRows > 0 ? $"{variant.ExecutedRows} oracle row(s) ran and passed."
                        : $"no oracle row reaches the edited site ({variant.OracleRows} row(s) in its oracle).")
                    + Guidance(variant, site), DiagnosticSeverity.Error, site.Location);
            if (!TrulicProjectConfigLoader.TryApplyOverride(diagnostic, system.Config, out var adjusted)) continue;
            diagnostics[(variant.Subject, variant.Op, variant.Edit, variant.Occurrence)] = adjusted;
            DiagnosticOutput.WriteDiagnosticLine(adjusted, SourceFileOf(system.Directory, baseline, variant.Subject));
            if (adjusted.Severity == DiagnosticSeverity.Error) errors++;
        }
        var unassessed = all.Count(result => result.Verdict == DocMutationVerdict.Unassessed);
        var noOracle = all.Count(result => result.Verdict == DocMutationVerdict.NoIndependentOracle);
        var loss = MutationPolicyAdapter.MutateMeasurementLoss(unassessed, noOracle, all.Count(variant => variant.InDenominator), all.Length);
        var lossLine = MutationPolicyAdapter.FoldLoss<string?>(loss, noLoss: null,
            variantsLost: $"Mutation analysis lost {unassessed} of {all.Length} variant(s) to the harness; a lost variant is not a measurement.",
            nothingAssessed: $"Mutation analysis assessed nothing: {noOracle} of {all.Length} variant(s) report no independent oracle and none entered the denominator.",
            nothingDerived: null);
        if (lossLine is not null) { AnsiConsole.MarkupLine($"[red]{lossLine}[/]"); errors++; }
        // A build that Ctrl+C cancelled publishes nothing; the outcome cache keeps its runs.
        if (cancellationToken.IsCancellationRequested)
        {
            display.End(cancelled: true);
            cancellationToken.ThrowIfCancellationRequested();
        }
        if (updateBaseline)
        {
            File.WriteAllText(baselinePath, MutationRatchet.Write(evidence));
            AnsiConsole.MarkupLine($"Mutation baseline written to [blue]{Markup.Escape(baselinePath)}[/].");
        }
        MutationResults.Record(system.Directory, evidence, diagnostics);
        var declarations = report.Variants.Select(result => (result.Variant.TargetFqn, result.Variant.SubjectKind)).Distinct().Count();
        var skipped = baseline.SkippedTargets.Count > 0 ? $"; {baseline.SkippedTargets.Count} declaration(s) skipped because their rows failed" : "";
        var comparison = stored.Count switch
        {
            > 0 => $" (against {BaselineFileName})",
            // --update-baseline refuses while the build fails.
            0 when !baselineExists && !updateBaseline && !hasFailingStates && baseline.SkippedTargets.Count == 0 => " (use --update-baseline to record a baseline)",
            _ => "",
        };
        AnsiConsole.MarkupLine($"Mutation: {report.Variants.Count} variant(s) from {declarations} changed declaration(s) with variants{comparison}, "
            + $"{all.Count(variant => variant.Verdict == DocMutationVerdict.Indistinguishable)} survivor(s){skipped}.");
        github?.AppendStepSummary(StepSummary(all, report.Variants.Count, declarations, reused.Count, diagnostics,
            variant => (Locate(variant), SourceFileOf(system.Directory, baseline, variant.Subject)), display.Slowest()));
        return new MutationGateResult(errors, evidence);
    }

    /// <summary>The job summary section: every verdict this build holds,
    /// measured or reused, then the survivors and the slowest declarations.</summary>
    internal static string StepSummary(
        IReadOnlyList<DocMutationVariant> all,
        int measuredVariants,
        int measuredDeclarations,
        int reusedDeclarations,
        IReadOnlyDictionary<(string Target, string Op, string Edit, int Occurrence), Diagnostic> diagnostics,
        Func<DocMutationVariant, (MutationVariant Site, string? SourceFile)> locate,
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
            ("Equivalent (Z3)", counts.EquivalentZ3), ("Equivalent (sampled)", counts.EquivalentSampled),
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
                var (site, file) = locate(survivor);
                var code = diagnostics.TryGetValue((survivor.Subject, survivor.Op, survivor.Edit, survivor.Occurrence), out var diagnostic)
                    ? $" ({diagnostic.Code} {diagnostic.Severity.ToString().ToLowerInvariant()})" : "";
                // The location is code text, so a file name cannot render as Markdown.
                var location = At(file, site);
                text.Append(CultureInfo.InvariantCulture, $"- `{survivor.Subject}`{(location.Length == 0 ? "" : " " + CodeSpan(location.TrimStart()))}: {RenderedEdit(site)}{code}\n");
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

    private static string Guidance(DocMutationVariant variant, MutationVariant site)
    {
        if (variant.Comparison is { } comparison)
        {
            if (variant.OriginalOutcome is null || variant.VariantOutcome is not { } variantOutcome)
                return RefusalGuidance(variant, site);
            var guidance = MutationPolicyAdapter.GuidanceFor(comparison, variantOutcome, variant.Row is not null);
            var disproof = Disproof(new EquivalenceAssessment(
                EquivalenceVerdict.Disproved, Witness: variant.Witness, Row: variant.Row,
                Sampling: variant.Sampling is null ? null : new EquivalenceSamplingEvidence(
                    variant.Sampling.Seed, variant.Sampling.Requested, variant.Sampling.Attempted, variant.Sampling.Compared,
                    variant.Sampling.Excluded, variant.Sampling.Lost, variant.Sampling.RequiredBoundaryCases,
                    variant.Sampling.BoundariesComplete)), site);
            return guidance switch
            {
                SurvivorGuidance.OfferRowWithDirection =>
                    disproof + Direction(variant, site),
                SurvivorGuidance.OfferRowNeutral => disproof,
                SurvivorGuidance.AdviseDeletion => SampledDeletionGuidance(variant, site),
                SurvivorGuidance.ExplainInconclusive => InconclusiveGuidance(variant, site),
                SurvivorGuidance.ExplainOperationalLoss => RefusalGuidance(variant, site),
                _ => throw new InvalidOperationException("Unmapped survivor guidance."),
            };
        }
        if (variant.Equivalence == DocEquivalenceVerdict.Disproved)
        {
            var guidance = Disproof(new EquivalenceAssessment(EquivalenceVerdict.Disproved, Witness: variant.Witness,
                Row: variant.Row, Sampling: variant.Sampling is null ? null : new EquivalenceSamplingEvidence(
                    variant.Sampling.Seed, variant.Sampling.Requested, variant.Sampling.Attempted, variant.Sampling.Compared,
                    variant.Sampling.Excluded, variant.Sampling.Lost, variant.Sampling.RequiredBoundaryCases, variant.Sampling.BoundariesComplete)), site);
            return guidance;
        }
        return variant.Equivalence == DocEquivalenceVerdict.Refused
            ? RefusalGuidance(variant, site)
            : " The equivalence check does not decide this kind of declaration. Add a verify row that pins the edited behavior.";
    }

    /// <summary><paramref name="text"/> as a Markdown code span: its fence is
    /// one backtick longer than the longest run inside, and a text that starts
    /// or ends with a backtick is padded with spaces (CommonMark 6.1).</summary>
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

    private static string RenderedEdit(MutationVariant variant) =>
        variant.Op == MutationOp.CheckOperandDrop
            ? $"drop `{variant.RemovedOperand ?? variant.Original}` from its check"
            : $"`{variant.Original}` -> `{variant.Replacement}`";

    private static string Noun(MutationVariant variant) => variant.RemovedConnective switch
    {
        "||" or "or" => "alternative",
        "&&" or "and" => "operand",
        _ => "check",
    };

    private static string Direction(DocMutationVariant evidence, MutationVariant variant) =>
        variant.Op != MutationOp.CheckOperandDrop ? "" : evidence.VariantOutcome switch
        {
            DocMutationOutcomeKind.Returned => $" If the rule should accept that input, delete the {Noun(variant)} instead.",
            DocMutationOutcomeKind.Rejected when !string.IsNullOrWhiteSpace(evidence.VariantRejectionDisplay) =>
                $" If the rule should reject that input with {evidence.VariantRejectionDisplay}, delete the {Noun(variant)} instead.",
            _ => "",
        };

    private static string RefusalGuidance(DocMutationVariant variant, MutationVariant site) =>
        $" The equivalence check refused: {variant.DiagnosticCode} — {CauseFragment(variant.Cause)}."
        + ComparedInput(variant)
        + NeutralActions(site);

    private static string InconclusiveGuidance(DocMutationVariant variant, MutationVariant site)
    {
        var fact = CauseFragment(variant.Cause, lowerFirst: true);
        return $" The whole-subject comparison was inconclusive: {fact}."
            + ComparedInput(variant) + NeutralActions(site);
    }

    private static string SampledDeletionGuidance(DocMutationVariant variant, MutationVariant site)
    {
        var sampled = variant.Sampling is null ? "Whole-subject sampling found no outcome difference."
            : $"Whole-subject sampling compared {variant.Sampling.Compared} input(s) and found no outcome difference.";
        return $" {sampled} Delete the {Noun(site)} if the rule does not need it.";
    }

    private static string CauseFragment(string? cause, bool lowerFirst = false)
    {
        var text = string.IsNullOrWhiteSpace(cause)
            ? "the whole-subject comparison did not decide equivalence"
            : cause.Trim().TrimEnd('.', '!', '?');
        if (!lowerFirst || text.Length == 0) return text;
        return char.ToLowerInvariant(text[0]) + text[1..];
    }

    private static string ComparedInput(DocMutationVariant variant) => variant.ComparedInput is { Count: > 0 } values
        ? $" The compared input was {string.Join(", ", values.Select(value => value.Name + " = " + value.Display))}."
        : variant.Witness is null ? "" : $" The compared input was {variant.Witness}.";

    private static string NeutralActions(MutationVariant site) =>
        " Add a verify row that pins the intended outcome."
        + (site.Op == MutationOp.CheckOperandDrop ? $" Delete the {Noun(site)} if the rule does not need it." : "");
    private static string Disproof(EquivalenceAssessment assessment, MutationVariant variant)
    {
        var function = variant.TargetFqn[(variant.TargetFqn.LastIndexOf('.') + 1)..];
        if (assessment.Sampling is not null)
            return assessment.Row is null
                ? $" Sampling found an input that tells it apart ({assessment.Witness}), but no row could be written at that input."
                    + NeutralActions(variant)
                : $" Sampling found an input that tells it apart ({assessment.Witness}): add the row `{assessment.Row}` to a verify block of `{function}`. Its expected side is read from the code, so check it against the rule first.";
        return (assessment.Witness, assessment.Row) switch
        {
            (not null, not null) =>
                $" An input tells it apart ({assessment.Witness}): add the row `{assessment.Row}` to a verify block of `{function}`. Its expected side is read from the code, so check it against the rule first.",
            (not null, null) =>
                $" An input tells it apart ({assessment.Witness}), but no row could be written at that input."
                + NeutralActions(variant),
            _ => " An input tells it apart, but no row could be written at that input." + NeutralActions(variant),
        };
    }

    private static string? SourceFileOf(string rootDirectory, MutationBaseline baseline, string targetFqn) =>
        baseline.Locate(targetFqn) is { } site ? Path.GetRelativePath(rootDirectory, site.Path) : null;
}
