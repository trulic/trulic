using Spectre.Console;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using Trulic.Verification.Mutation;
using MutationLoss = Trulic.Verification.MutationPolicy.MutationLoss;
using MutationPolicyAdapter = Trulic.Verification.Mutation.MutationOutcomePolicy;

namespace Trulic.Cli.Build;

/// <summary>
/// The mutation step of <c>trulic compile</c> (ADR-0019) while the
/// incremental runner is not built: the Logic-Hash ratchet against the root
/// <c>mutation-baseline.json</c>. A declaration whose Logic Hash matches the
/// baseline has its survivors accepted, so only the declarations that changed
/// or that the baseline does not name are mutated, and a variant no row
/// distinguishes there fails the build (TRULIC3017). With no baseline file the
/// step does not run; <c>--update-baseline</c> writes one.
/// </summary>
internal static class MutationGate
{
    public const string BaselineFileName = "mutation-baseline.json";

    /// <summary>
    /// Runs the step and returns the number of errors it reported.
    /// <paramref name="hasErrorDiagnostics"/> stops it: a run with error
    /// diagnostics is no baseline to measure variants against. A failed row
    /// does not: only its own declaration is skipped (Q48).
    /// <paramref name="hasFailingStates"/> refuses <c>--update-baseline</c>,
    /// which would accept the logic those rows did not pass.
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

        if (updateBaseline)
        {
            if (hasErrorDiagnostics || hasFailingStates)
            {
                AnsiConsole.MarkupLine(
                    $"[red]Error:[/] {BaselineFileName} not written: the build fails, so its Logic Hashes would accept logic no passing row measured.");
                return 1;
            }
            File.WriteAllText(baselinePath, MutationRatchet.WriteBaseline(run.Modules));
            AnsiConsole.MarkupLine($"Mutation baseline written to [blue]{Markup.Escape(baselinePath)}[/].");
            return 0;
        }

        if (!File.Exists(baselinePath))
        {
            AnsiConsole.MarkupLine(
                $"[dim]Mutation analysis off: no {BaselineFileName} at the root. `trulic compile --update-baseline` writes one.[/]");
            return 0;
        }

        var stored = MutationRatchet.ReadBaseline(File.ReadAllText(baselinePath));
        if (stored is null)
        {
            AnsiConsole.MarkupLine(
                $"[red]Error:[/] {Markup.Escape(baselinePath)} is not a readable mutation baseline. `trulic compile --update-baseline` rewrites it.");
            return 1;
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
            AnsiConsole.MarkupLine(
                $"[yellow]Mutation analysis skipped — {Markup.Escape(baselineResult.Error.Reason)}.[/]");
            return 0;
        }

        var baseline = baselineResult.Value;
        var currentHashes = LogicHasher.ComputeTargetHashes(baseline.Modules);
        bool Changed(string target) => MutationRatchet.IsNew(target, currentHashes, stored);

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

        var errors = 0;
        var survivors = report.Variants.Where(v => v.Outcome == MutationVariantOutcome.Indistinguishable).ToList();
        foreach (var v in survivors)
        {
            if (!MutationPolicyAdapter.SurfacesContractDiagnostic(
                    v.Outcome, IsPublicDeclaration(baseline.Modules, v.Variant.TargetFqn)))
            {
                continue;
            }
            var guidance = v.EquivalenceAssessment?.Verdict == EquivalenceVerdict.Disproved
                ? " The verification surface under-constrains this logic; add a verify row that pins the edited behavior."
                : v.EquivalenceAssessment is { Verdict: EquivalenceVerdict.Refused } refusal
                    ? $" The equivalence check refused: {refusal.DiagnosticCode} — {refusal.Cause}."
                    : " The equivalence check did not run, so no distinguishing verify row is prescribed.";
            var diagnostic = new Diagnostic(
                DiagnosticCodes.IndistinguishableMutationVariant,
                $"Indistinguishable mutation variant of '{v.Variant.TargetFqn}': {EditText(v)} — {OracleText(v)}.{guidance}",
                DiagnosticSeverity.Error,
                v.Variant.Location);
            if (TrulicProjectConfigLoader.TryApplyOverride(diagnostic, system.Config, out var adjusted))
            {
                DiagnosticOutput.WriteDiagnosticLine(adjusted, SourceFileOf(system.Directory, baseline, v.Variant.TargetFqn));
                if (adjusted.Severity == DiagnosticSeverity.Error)
                    errors++;
            }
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

        var declarations = report.Variants.Select(v => v.Variant.TargetFqn).Distinct(StringComparer.Ordinal).Count();
        var skipped = baseline.SkippedTargets.Count > 0
            ? $"; {baseline.SkippedTargets.Count} declaration(s) skipped because their rows failed"
            : "";
        AnsiConsole.MarkupLine(
            $"Mutation: {report.Variants.Count} variant(s) of {declarations} declaration(s) changed since "
            + $"{BaselineFileName}, {survivors.Count} survivor(s){skipped}.");
        return errors;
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
