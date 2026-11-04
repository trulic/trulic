using Spectre.Console;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using Trulic.Verification.Mutation;
using MutationPolicyAdapter = Trulic.Verification.Mutation.MutationOutcomePolicy;

namespace Trulic.Cli.Build;

/// <summary>What the mutation step reported: its error count, and the
/// acceptances in the baseline in force that the build honoured, which the
/// trust report lists. <paramref name="Honoured"/> is null when the step did
/// not judge them (it is off, or it stopped before it mutated); the trust
/// report then lists no accepted survivor.</summary>
internal sealed record MutationGateResult(
    int Errors, IReadOnlyList<(string Target, MutationRatchet.Acceptance Acceptance)>? Honoured);

/// <summary>
/// The mutation step of <c>trulic compile</c> (ADR-0019, #922): incremental
/// mutation against the root <c>mutation-baseline.json</c>. A declaration
/// whose Logic Hash and rows hash both match the baseline keeps its stored
/// result, so only the declarations that changed, or that the baseline does
/// not name, are mutated. A survivor among them fails the build (TRULIC3017):
/// a disproved one names the row that kills it, and only a refused one may be
/// accepted in the baseline, with a reason. With no baseline file the step
/// does not run; <c>--update-baseline</c> writes one.
/// </summary>
internal static class MutationGate
{
    public const string BaselineFileName = MutationRatchet.FileName;

    private const string Rerecord = "`trulic compile --update-baseline` records the survivors again";

    /// <summary>
    /// Runs the step and returns the number of errors it reported, and the
    /// acceptances the build honoured (null when the step did not judge them).
    /// <paramref name="hasErrorDiagnostics"/> stops it: a run with error
    /// diagnostics is no baseline to measure variants against. A failed row
    /// does not: only its own declaration is skipped (Q48). Nor does an
    /// untaken outcome (TRULIC3005), which the caller leaves out of
    /// <paramref name="hasErrorDiagnostics"/>: the variants inside it are left
    /// out of the run (#302).
    /// <paramref name="hasFailingStates"/> (a failing row state or an untaken
    /// outcome) refuses <c>--update-baseline</c>, which would record logic
    /// those rows did not pass.
    /// </summary>
    public static MutationGateResult Run(
        TrulicRoot system,
        VerifyRun run,
        bool updateBaseline,
        bool hasErrorDiagnostics,
        bool hasFailingStates,
        CancellationToken cancellationToken)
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

        if (!updateBaseline && !File.Exists(baselinePath))
        {
            AnsiConsole.MarkupLine(
                $"[dim]Mutation analysis off: no {BaselineFileName} at the root. `trulic compile --update-baseline` writes one.[/]");
            return new MutationGateResult(0, null);
        }

        IReadOnlyDictionary<string, MutationRatchet.Entry> stored = new Dictionary<string, MutationRatchet.Entry>();
        var storedCatalog = MutationRatchet.CatalogVersion;
        if (File.Exists(baselinePath))
        {
            var (read, problem) = MutationRatchet.Read(File.ReadAllText(baselinePath));
            if (read is not null)
            {
                stored = read.Entries;
                storedCatalog = read.Catalog;
            }
            else if (!updateBaseline)
            {
                AnsiConsole.MarkupLine(problem == MutationRatchet.ReadProblem.OlderSchema
                    ? $"[red]Error:[/] {Markup.Escape(baselinePath)} is a schema 0.1 baseline, which stores no rows hash and no accepted survivors. `trulic compile --update-baseline` rewrites it."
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
            if (updateBaseline)
            {
                AnsiConsole.MarkupLine(
                    $"[red]Error:[/] {BaselineFileName} not written: {Markup.Escape(baselineResult.Error.Reason)}.");
                return new MutationGateResult(1, null);
            }
            AnsiConsole.MarkupLine(
                $"[yellow]Mutation analysis skipped — {Markup.Escape(baselineResult.Error.Reason)}.[/]");
            return new MutationGateResult(0, null);
        }

        var baseline = baselineResult.Value;
        var current = MutationRatchet.Current(baseline.Modules, baseline.UntakenOutcomes);
        // A baseline another catalog measured is measured again in full; an
        // acceptance whose declaration and rows are unchanged still holds.
        var catalogChanged = storedCatalog != MutationRatchet.CatalogVersion;
        // Schema 0.3 cannot retain sampled verdicts for an unchanged declaration.
        var requireFreshEquivalence = system.Config.Diagnostics.TryGetValue(DiagnosticCodes.ProofRefusedNonExactOperation, out var sampleSeverity)
            && sampleSeverity == ConfigSeverityOverride.Error;
        bool HashesChanged(string target) => MutationRatchet.IsChanged(target, current, stored);
        bool Changed(string target) => catalogChanged || HashesChanged(target) || requireFreshEquivalence;
        if (catalogChanged && !updateBaseline)
        {
            // Only a written baseline records the catalog, so until then every
            // build measures every declaration again.
            AnsiConsole.MarkupLine(
                $"[yellow]Note:[/] {BaselineFileName} was measured with mutation catalog {storedCatalog}; this build "
                + $"measures every declaration again with catalog {MutationRatchet.CatalogVersion}. "
                + "`trulic compile --update-baseline` records the new catalog.");
        }

        MutationRunReport report;
        using (var runner = new MutationRunner())
        {
            report = runner.Run(
                baseline,
                new MutationRunOptions
                {
                    IncludeProofTier = true,
                    CheckEquivalence = true,
                    MaxDegreeOfParallelism = Environment.ProcessorCount,
                    CacheRoot = system.Directory,
                    TargetFilter = Changed,
                },
                cancellationToken);
        }

        var identities = MutationRatchet.Identities(report.Variants.Select(v => v.Variant));
        var errors = 0;
        var survivors = report.Variants.Where(v => v.Outcome == MutationVariantOutcome.Indistinguishable).ToList();

        // Survivors a written baseline may accept, per declaration, and the
        // declarations it must leave out because a survivor there can never be.
        var acceptable = new Dictionary<string, List<MutationRatchet.Acceptance>>(StringComparer.Ordinal);
        var carried = new Dictionary<string, List<MutationRatchet.Acceptance>>(StringComparer.Ordinal);
        var unacceptable = new HashSet<string>(StringComparer.Ordinal);
        var refusedIdentities = new HashSet<(string Target, string Op, string Edit, int Occurrence)>();
        var reported = new Dictionary<MutationVariant, Diagnostic>(ReferenceEqualityComparer.Instance);

        foreach (var variant in report.Variants.Where(variant => variant.Outcome == MutationVariantOutcome.EquivalentBySampling))
            errors += ReportSampling(baseline, variant.Variant, variant.EquivalenceAssessment!);

        foreach (var v in survivors)
        {
            if (!MutationPolicyAdapter.SurfacesContractDiagnostic(
                    v.Outcome, baseline.Locate(v.Variant.TargetFqn)?.Function?.Visibility ?? Visibility.Public))
            {
                continue;
            }

            var target = v.Variant.TargetFqn;
            var identity = identities[v.Variant];
            var disproved = v.EquivalenceAssessment?.Verdict == EquivalenceVerdict.Disproved;
            if (!disproved) refusedIdentities.Add((target, identity.Op, identity.Edit, identity.Occurrence));
            var previous = disproved || !stored.TryGetValue(target, out var then)
                ? null
                : then.Accepted?.FirstOrDefault(a => a.Identity == identity);
            if (previous is not null && !HashesChanged(target))
            {
                // Measured again for the catalog alone: the acceptance holds.
                if (!carried.TryGetValue(target, out var kept))
                {
                    kept = [];
                    carried[target] = kept;
                }
                kept.Add(previous);
                continue;
            }
            var voided = previous is not null;

            var diagnostic = new Diagnostic(
                DiagnosticCodes.IndistinguishableMutationVariant,
                $"Indistinguishable mutation variant of '{target}': {EditText(v)} — {OracleText(v)}.{Guidance(v, voided)}",
                DiagnosticSeverity.Error,
                v.Variant.Location);
            // What the baseline records does not depend on the severity the
            // config gives TRULIC3017: a written Logic Hash stops the
            // declaration being mutated again, so a survivor it leaves out
            // would be hidden from every later build, under any config.
            if (disproved) unacceptable.Add(target);
            if (!disproved && updateBaseline)
            {
                // Recorded, not reported: the line asking for its reason
                // below names it.
                if (!acceptable.TryGetValue(target, out var list))
                {
                    list = [];
                    acceptable[target] = list;
                }
                list.Add(new MutationRatchet.Acceptance(identity.Op, identity.Edit, identity.Occurrence, ""));
                continue;
            }
            if (!TrulicProjectConfigLoader.TryApplyOverride(diagnostic, system.Config, out var adjusted))
                continue;
            reported[v.Variant] = adjusted;
            DiagnosticOutput.WriteDiagnosticLine(adjusted, SourceFileOf(system.Directory, baseline, target));
            if (adjusted.Severity == DiagnosticSeverity.Error) errors++;
        }

        var unassessed = report.Variants.Count(v => v.Outcome == MutationVariantOutcome.Unassessed);
        var noOracle = report.Variants.Count(v => v.Outcome == MutationVariantOutcome.NoIndependentOracle);
        var loss = MutationPolicyAdapter.MutateMeasurementLoss(
            unassessed, noOracle, report.DenominatorSize, report.Variants.Count);
        var lossLine = MutationPolicyAdapter.FoldLoss<string?>(
            loss,
            noLoss: null,
            variantsLost: $"[red]Mutation analysis lost {unassessed} of {report.Variants.Count} variant(s) "
                + "to the harness; a lost variant is not a measurement.[/]",
            nothingAssessed: $"[red]Mutation analysis assessed nothing: {noOracle} of {report.Variants.Count} "
                + "variant(s) report no independent oracle and none entered the denominator.[/]",
            // With no changed declaration there is nothing to derive, which
            // is the common build, not a loss.
            nothingDerived: null);
        if (lossLine is not null)
        {
            AnsiConsole.MarkupLine(lossLine);
            errors++;
        }
        // A declaration that lost a variant to the harness was not measured.
        foreach (var v in report.Variants.Where(v => v.Outcome == MutationVariantOutcome.Unassessed))
            unacceptable.Add(v.Variant.TargetFqn);

        var mutated = report.Variants.Select(v => v.Variant.TargetFqn).ToHashSet(StringComparer.Ordinal);

        // An acceptance of a declaration that was mutated again no longer
        // holds; one whose survivor is gone is stale, because nothing needs it.
        foreach (var target in current.Keys
            .Where(t => Changed(t) && !baseline.SkippedDeclarations.Contains(t)).Order(StringComparer.Ordinal))
        {
            if (!stored.TryGetValue(target, out var then) || then.Accepted is null) continue;
            foreach (var acceptance in then.Accepted)
            {
                if (refusedIdentities.Contains((target, acceptance.Op, acceptance.Edit, acceptance.Occurrence)))
                    continue;
                if (updateBaseline) continue;
                AnsiConsole.MarkupLine(
                    $"[red]Error:[/] stale acceptance in {BaselineFileName} for '{Markup.Escape(target)}': "
                    + $"`{Markup.Escape(acceptance.Edit)}` (occurrence {acceptance.Occurrence}) no longer survives. "
                    + "Remove it; `trulic compile --update-baseline` drops it.");
                errors++;
            }
        }

        var answers = new Dictionary<(string Target, (string Op, string Edit, int Occurrence) Identity), EquivalenceAssessment?>();
        var withdrawn = Recheck(
            baseline, stored, current, Changed, updateBaseline, unacceptable, answers, ref errors, cancellationToken);

        var accepted = 0;
        var honoured = new List<(string Target, MutationRatchet.Acceptance Acceptance)>();
        IReadOnlyDictionary<string, MutationRatchet.Entry> next;
        if (updateBaseline)
        {
            var written = new Dictionary<string, MutationRatchet.Entry>(StringComparer.Ordinal);
            foreach (var (target, entry) in current)
            {
                if (unacceptable.Contains(target)) continue;
                if (!Changed(target))
                {
                    var kept = stored[target].Accepted?
                        .Where(a => !withdrawn.Contains((target, a.Identity)))
                        .ToList();
                    written[target] = stored[target] with { Accepted = kept is { Count: > 0 } ? kept : null };
                    continue;
                }
                var accepting = new List<MutationRatchet.Acceptance>();
                if (carried.TryGetValue(target, out var holding)) accepting.AddRange(holding);
                if (acceptable.TryGetValue(target, out var list)) accepting.AddRange(list);
                written[target] = entry with { Accepted = accepting.Count > 0 ? accepting : null };
            }
            File.WriteAllText(baselinePath, MutationRatchet.Write(written));
            AnsiConsole.MarkupLine($"Mutation baseline written to [blue]{Markup.Escape(baselinePath)}[/].");
            next = written;
        }
        else
        {
            next = stored;
        }

        foreach (var (target, entry) in next.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (entry.Accepted is null || HashesChanged(target) && !updateBaseline) continue;
            if (!current.ContainsKey(target)) continue;
            // Its rows failed, so the step judged none of its acceptances.
            if (baseline.SkippedDeclarations.Contains(target)) continue;
            foreach (var acceptance in entry.Accepted)
            {
                if (withdrawn.Contains((target, acceptance.Identity))) continue;
                // Measured again for the catalog, a survivor that is gone is
                // stale, reported above, and not accepted.
                if (!updateBaseline && catalogChanged
                    && !refusedIdentities.Contains((target, acceptance.Op, acceptance.Edit, acceptance.Occurrence)))
                    continue;
                accepted++;
                honoured.Add((target, acceptance));
                if (!string.IsNullOrWhiteSpace(acceptance.Reason)) continue;
                // A survivor accepted before its declaration changed keeps no
                // reason: the old one was about the old code.
                var previous = stored.TryGetValue(target, out var then)
                    ? then.Accepted?.FirstOrDefault(a => a.Identity == acceptance.Identity
                        && !string.IsNullOrWhiteSpace(a.Reason))?.Reason
                    : null;
                AnsiConsole.MarkupLine(
                    $"[red]Error:[/] the acceptance in {BaselineFileName} of '{Markup.Escape(target)}': "
                    + $"`{Markup.Escape(acceptance.Edit)}` (occurrence {acceptance.Occurrence}) has no reason. "
                    + (previous is null
                        ? "Write why this survivor may stand in its `Reason`."
                        : $"It was accepted before the declaration changed, because \"{Markup.Escape(previous)}\". "
                            + "Write why it may still stand in its `Reason`."));
                errors++;
            }
        }

        MutationResults.Record(
            system.Directory, report, identities, reported, answers, current, next,
            target => Changed(target) && !baseline.SkippedDeclarations.Contains(target));

        var declarations = report.Variants.Select(result => (result.Variant.TargetFqn, result.Variant.SubjectKind)).Distinct().Count();
        var skipped = baseline.SkippedTargets.Count > 0
            ? $"; {baseline.SkippedTargets.Count} declaration(s) skipped because their rows failed"
            : "";
        // A changed declaration that yields no variant is not counted.
        var measured = requireFreshEquivalence ? "declaration(s) measured for TRULIC3006 severity"
            : catalogChanged ? "declaration(s) measured again for the catalog" : "changed declaration(s)";
        AnsiConsole.MarkupLine(
            $"Mutation: {report.Variants.Count} variant(s) from {declarations} {measured} with variants "
            + $"(against {BaselineFileName}), {survivors.Count} survivor(s), {accepted} accepted{skipped}.");
        return new MutationGateResult(errors, honoured);
    }

    /// <summary>
    /// Asks the equivalence check again about every accepted survivor of an
    /// unchanged declaration (#922). Its rows hash pins the rows that judge
    /// it, so no row can newly kill it, but the prover may now decide it, and
    /// a cold CI run would otherwise never notice. An acceptance the prover
    /// now proves, or whose variant is gone, is stale; one it now disproves
    /// can never stand, so its declaration leaves a written baseline and is
    /// mutated again. Returns the acceptances that no longer hold, and fills
    /// <paramref name="answers"/> with what the check said about each one it
    /// asked about (null when its variant is gone).
    /// </summary>
    private static HashSet<(string Target, (string Op, string Edit, int Occurrence) Identity)> Recheck(
        MutationBaseline baseline,
        IReadOnlyDictionary<string, MutationRatchet.Entry> stored,
        IReadOnlyDictionary<string, MutationRatchet.Entry> current,
        Func<string, bool> changed,
        bool updateBaseline,
        HashSet<string> unacceptable,
        Dictionary<(string Target, (string Op, string Edit, int Occurrence) Identity), EquivalenceAssessment?> answers,
        ref int errors,
        CancellationToken cancellationToken)
    {
        var withdrawn = new HashSet<(string, (string, string, int))>();
        var rechecked = stored
            .Where(p => p.Value.Accepted is { Count: > 0 }
                && current.ContainsKey(p.Key)
                && !changed(p.Key)
                && !baseline.SkippedDeclarations.Contains(p.Key))
            .ToDictionary(p => p.Key, p => p.Value.Accepted!, StringComparer.Ordinal);
        if (rechecked.Count == 0) return withdrawn;

        var verdicts = new Dictionary<(string, (string, string, int)), (MutationVariant Variant, EquivalenceAssessment Assessment)>();
        using (var runner = new MutationRunner())
        {
            IReadOnlyDictionary<MutationVariant, (string Op, string Edit, int Occurrence)> identities =
                new Dictionary<MutationVariant, (string, string, int)>();
            var reassessed = runner.Reassess(
                baseline,
                rechecked.ContainsKey,
                variants =>
                {
                    identities = MutationRatchet.Identities(variants);
                    return variants.Where(v => rechecked[v.TargetFqn].Any(a => a.Identity == identities[v]));
                },
                cancellationToken);
            foreach (var (variant, assessment) in reassessed)
                verdicts[(variant.TargetFqn, identities[variant])] = (variant, assessment);
        }

        foreach (var (target, acceptances) in rechecked.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            foreach (var acceptance in acceptances)
            {
                var key = (target, acceptance.Identity);
                answers[key] = verdicts.TryGetValue(key, out var answer) ? answer.Assessment : null;
                var subject = $"stale acceptance in {BaselineFileName} for '{Markup.Escape(target)}': "
                    + $"`{Markup.Escape(acceptance.Edit)}` (occurrence {acceptance.Occurrence})";
                if (!verdicts.TryGetValue(key, out var verdict))
                {
                    withdrawn.Add(key);
                    if (updateBaseline) continue;
                    AnsiConsole.MarkupLine(
                        $"[red]Error:[/] {subject} no longer survives. Remove it; `trulic compile --update-baseline` drops it.");
                    errors++;
                }
                else if (verdict.Assessment.Verdict is EquivalenceVerdict.Proved or EquivalenceVerdict.EquivalentBySampling)
                {
                    withdrawn.Add(key);
                    if (verdict.Assessment.Verdict == EquivalenceVerdict.EquivalentBySampling)
                        errors += ReportSampling(baseline, verdict.Variant, verdict.Assessment);
                    if (updateBaseline) continue;
                    var evidence = verdict.Assessment.Verdict == EquivalenceVerdict.Proved ? "proved" : "sampled";
                    AnsiConsole.MarkupLine(
                        $"[red]Error:[/] {subject} is now {evidence} equivalent, so no survivor needs it. "
                        + "Remove it; `trulic compile --update-baseline` drops it.");
                    errors++;
                }
                else if (verdict.Assessment.Verdict == EquivalenceVerdict.Disproved)
                {
                    withdrawn.Add(key);
                    unacceptable.Add(target);
                    AnsiConsole.MarkupLine(
                        $"[red]Error:[/] {subject} is now disproved, and a disproved survivor is never accepted."
                        + Markup.Escape(Disproof(verdict.Assessment, verdict.Variant)));
                    errors++;
                }
            }
        }
        return withdrawn;
    }

    /// <summary>
    /// What the author does about one survivor. A disproved one can never be
    /// accepted, and the input Z3 found is the row that kills it. A refused one
    /// either gets a row or is accepted with a reason.
    /// </summary>
    private static string Guidance(MutationVariantResult v, bool voided)
    {
        var assessment = v.EquivalenceAssessment;
        if (assessment?.Verdict == EquivalenceVerdict.Disproved) return Disproof(assessment, v.Variant);

        var why = assessment is { Verdict: EquivalenceVerdict.Refused } refusal
            ? $" The equivalence check refused: {refusal.DiagnosticCode} — {refusal.Cause}."
            : " The equivalence check does not decide this kind of declaration.";
        var accept = voided
            ? $" Its acceptance in {BaselineFileName} no longer holds, because the declaration or the rows that judge it changed; {Rerecord}."
            : $" Add a verify row that pins the edited behavior, or accept it in {BaselineFileName} with a reason (`trulic compile --update-baseline` records it).";
        return why + accept;
    }

    /// <summary>The input Z3 found that tells a disproved variant apart, and
    /// the row that kills it.</summary>
    private static string Disproof(EquivalenceAssessment assessment, MutationVariant variant)
    {
        var function = variant.TargetFqn[(variant.TargetFqn.LastIndexOf('.') + 1)..];
        if (assessment.Sampling is not null)
            return assessment.Row is null
                ? $" Sampling found an input that tells it apart ({assessment.Witness}); add a verify row for that input."
                : $" Sampling found an input that tells it apart ({assessment.Witness}): add the row `{assessment.Row}` to a verify block of `{function}` and fill its expected side from the rule.";
        return (assessment.Witness, assessment.Row) switch
        {
            (not null, not null) =>
                $" Z3 found an input that tells it apart ({assessment.Witness}): add the row `{assessment.Row}` to a verify block of `{function}`. Its expected side is read from the code, so check it against the rule first."
                + (assessment.RowNote is null ? "" : $" The row names the member only: {assessment.RowNote}."),
            (not null, null) =>
                $" Z3 found an input that tells it apart ({assessment.Witness}): add a verify row for that input.",
            _ => " Z3 found an input that tells it apart; add a verify row that pins the edited behavior.",
        };
    }

    private static int ReportSampling(MutationBaseline baseline, MutationVariant variant, EquivalenceAssessment assessment)
    {
        var diagnostic = new Diagnostic(assessment.DiagnosticCode
            ?? throw new InvalidOperationException("A sampled equivalence must carry its diagnostic code."),
            $"Sampled mutation equivalence of '{variant.TargetFqn}': {assessment.Cause}.",
            DiagnosticSeverity.Warning, variant.Location);
        if (!TrulicProjectConfigLoader.TryApplyOverride(diagnostic, baseline.Config ?? TrulicProjectConfig.Empty, out var adjusted)) return 0;
        DiagnosticOutput.WriteDiagnosticLine(adjusted, SourceFileOf(baseline.ConfigDirectory ?? ".", baseline, variant.TargetFqn));
        return adjusted.Severity == DiagnosticSeverity.Error ? 1 : 0;
    }

    private static string EditText(MutationVariantResult v) =>
        $"`{v.Variant.Original}` -> `{v.Variant.Replacement}`";

    private static string OracleText(MutationVariantResult v) =>
        v.ExecutedRowCount > 0
            ? $"{v.ExecutedRowCount} oracle row(s) ran and passed"
            : $"no oracle row reaches the edited site ({v.OracleRowCount} row(s) in its oracle)";

    private static string? SourceFileOf(string rootDirectory, MutationBaseline baseline, string targetFqn) =>
        baseline.Locate(targetFqn) is { } site ? Path.GetRelativePath(rootDirectory, site.Path) : null;
}
