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
    /// Runs the step and returns the number of errors it reported.
    /// <paramref name="hasErrorDiagnostics"/> stops it: a run with error
    /// diagnostics is no baseline to measure variants against. A failed row
    /// does not: only its own declaration is skipped (Q48).
    /// <paramref name="hasFailingStates"/> refuses <c>--update-baseline</c>,
    /// which would record logic those rows did not pass.
    /// </summary>
    public static int Run(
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
            return 1;
        }

        if (!updateBaseline && !File.Exists(baselinePath))
        {
            AnsiConsole.MarkupLine(
                $"[dim]Mutation analysis off: no {BaselineFileName} at the root. `trulic compile --update-baseline` writes one.[/]");
            return 0;
        }

        IReadOnlyDictionary<string, MutationRatchet.Entry> stored = new Dictionary<string, MutationRatchet.Entry>();
        if (File.Exists(baselinePath))
        {
            var (entries, problem) = MutationRatchet.Read(File.ReadAllText(baselinePath));
            if (entries is not null)
            {
                stored = entries;
            }
            else if (!updateBaseline)
            {
                AnsiConsole.MarkupLine(problem == MutationRatchet.ReadProblem.OlderSchema
                    ? $"[red]Error:[/] {Markup.Escape(baselinePath)} is a schema 0.1 baseline, which stores no rows hash and no accepted survivors. `trulic compile --update-baseline` rewrites it."
                    : $"[red]Error:[/] {Markup.Escape(baselinePath)} is not a readable mutation baseline. `trulic compile --update-baseline` rewrites it.");
                return 1;
            }
        }

        if (hasErrorDiagnostics)
        {
            AnsiConsole.MarkupLine("[yellow]Mutation analysis skipped: the build has errors.[/]");
            return 0;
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
                return 1;
            }
            AnsiConsole.MarkupLine(
                $"[yellow]Mutation analysis skipped — {Markup.Escape(baselineResult.Error.Reason)}.[/]");
            return 0;
        }

        var baseline = baselineResult.Value;
        var current = MutationRatchet.Current(baseline.Modules);
        bool Changed(string target) => MutationRatchet.IsChanged(target, current, stored);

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
        var unacceptable = new HashSet<string>(StringComparer.Ordinal);
        var refusedIdentities = new HashSet<(string Target, string Op, string Edit, int Occurrence)>();

        foreach (var v in survivors)
        {
            if (!MutationPolicyAdapter.SurfacesContractDiagnostic(
                    v.Outcome, IsPublicDeclaration(baseline.Modules, v.Variant.TargetFqn)))
            {
                continue;
            }

            var target = v.Variant.TargetFqn;
            var identity = identities[v.Variant];
            var disproved = v.EquivalenceAssessment?.Verdict == EquivalenceVerdict.Disproved;
            if (!disproved) refusedIdentities.Add((target, identity.Op, identity.Edit, identity.Occurrence));
            var voided = !disproved
                && stored.TryGetValue(target, out var then)
                && then.Accepted?.Any(a => a.Identity == identity) == true;

            var diagnostic = new Diagnostic(
                DiagnosticCodes.IndistinguishableMutationVariant,
                $"Indistinguishable mutation variant of '{target}': {EditText(v)} — {OracleText(v)}.{Guidance(v, voided)}",
                DiagnosticSeverity.Error,
                v.Variant.Location);
            if (!TrulicProjectConfigLoader.TryApplyOverride(diagnostic, system.Config, out var adjusted))
                continue;
            var failsTheBuild = adjusted.Severity == DiagnosticSeverity.Error;
            if (failsTheBuild && !disproved && updateBaseline)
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
            DiagnosticOutput.WriteDiagnosticLine(adjusted, SourceFileOf(system.Directory, baseline, target));
            if (!failsTheBuild) continue;
            errors++;
            if (disproved) unacceptable.Add(target);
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
        foreach (var target in current.Keys.Where(Changed).Order(StringComparer.Ordinal))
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

        var accepted = 0;
        IReadOnlyDictionary<string, MutationRatchet.Entry> next;
        if (updateBaseline)
        {
            var written = new Dictionary<string, MutationRatchet.Entry>(StringComparer.Ordinal);
            foreach (var (target, entry) in current)
            {
                if (unacceptable.Contains(target)) continue;
                if (!Changed(target))
                {
                    written[target] = stored[target];
                    continue;
                }
                written[target] = entry with
                {
                    Accepted = acceptable.TryGetValue(target, out var list) ? list : null,
                };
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
            if (entry.Accepted is null || Changed(target) && !updateBaseline) continue;
            if (!current.ContainsKey(target)) continue;
            foreach (var acceptance in entry.Accepted)
            {
                accepted++;
                if (!string.IsNullOrWhiteSpace(acceptance.Reason)) continue;
                AnsiConsole.MarkupLine(
                    $"[red]Error:[/] the acceptance in {BaselineFileName} of '{Markup.Escape(target)}': "
                    + $"`{Markup.Escape(acceptance.Edit)}` (occurrence {acceptance.Occurrence}) has no reason. "
                    + "Write why this survivor may stand in its `Reason`.");
                errors++;
            }
        }

        MutationResults.Record(
            system.Directory, report, identities, current, next,
            target => Changed(target) && !baseline.SkippedTargets.Contains(target));

        var declarations = mutated.Count;
        var skipped = baseline.SkippedTargets.Count > 0
            ? $"; {baseline.SkippedTargets.Count} declaration(s) skipped because their rows failed"
            : "";
        AnsiConsole.MarkupLine(
            $"Mutation: {report.Variants.Count} variant(s) of {declarations} declaration(s) changed since "
            + $"{BaselineFileName}, {survivors.Count} survivor(s), {accepted} accepted{skipped}.");
        return errors;
    }

    /// <summary>
    /// What the author does about one survivor. A disproved one can never be
    /// accepted, and the input Z3 found is the row that kills it. A refused one
    /// either gets a row or is accepted with a reason.
    /// </summary>
    private static string Guidance(MutationVariantResult v, bool voided)
    {
        var function = v.Variant.TargetFqn[(v.Variant.TargetFqn.LastIndexOf('.') + 1)..];
        var assessment = v.EquivalenceAssessment;
        if (assessment?.Verdict == EquivalenceVerdict.Disproved)
        {
            return (assessment.Witness, assessment.Row) switch
            {
                (not null, not null) =>
                    $" Z3 found an input that tells it apart ({assessment.Witness}): add the row `{assessment.Row}` to a verify block of `{function}`.",
                (not null, null) =>
                    $" Z3 found an input that tells it apart ({assessment.Witness}): add a verify row for that input.",
                _ => " Z3 found an input that tells it apart; add a verify row that pins the edited behavior.",
            };
        }

        var why = assessment is { Verdict: EquivalenceVerdict.Refused } refusal
            ? $" The equivalence check refused: {refusal.DiagnosticCode} — {refusal.Cause}."
            : " The equivalence check does not decide this kind of declaration.";
        var accept = voided
            ? $" Its acceptance in {BaselineFileName} no longer holds, because the declaration or the rows that judge it changed; {Rerecord}."
            : $" Add a verify row that pins the edited behavior, or accept it in {BaselineFileName} with a reason (`trulic compile --update-baseline` records it).";
        return why + accept;
    }

    private static string EditText(MutationVariantResult v) =>
        $"`{v.Variant.Original}` -> `{v.Variant.Replacement}`";

    private static string OracleText(MutationVariantResult v) =>
        v.ExecutedRowCount > 0
            ? $"{v.ExecutedRowCount} oracle row(s) ran and passed"
            : $"no oracle row reaches the edited site ({v.OracleRowCount} row(s) in its oracle)";

    /// <summary>Whether the mutated declaration is public. Only a bare
    /// (non-<c>public</c>) <c>extern</c> is library-internal.</summary>
    private static bool IsPublicDeclaration(IReadOnlyList<ModuleDecl> modules, string targetFqn)
    {
        var split = targetFqn.LastIndexOf('.');
        if (split <= 0) return true;
        var moduleName = targetFqn[..split];
        var declName = targetFqn[(split + 1)..];
        foreach (var module in modules)
        {
            if (!string.Equals(module.Name, moduleName, StringComparison.Ordinal)) continue;
            foreach (var decl in module.Declarations)
            {
                if (decl is FunctionDecl fn && string.Equals(fn.Name, declName, StringComparison.Ordinal))
                    return fn.IsPublic;
            }
        }
        return true;
    }

    private static string? SourceFileOf(string rootDirectory, MutationBaseline baseline, string targetFqn)
    {
        var split = targetFqn.LastIndexOf('.');
        if (split <= 0) return null;
        var moduleName = targetFqn[..split];
        for (var i = 0; i < baseline.Modules.Count && i < baseline.ModulePaths.Count; i++)
        {
            if (string.Equals(baseline.Modules[i].Name, moduleName, StringComparison.Ordinal))
                return Path.GetRelativePath(rootDirectory, baseline.ModulePaths[i]);
        }
        return null;
    }
}
