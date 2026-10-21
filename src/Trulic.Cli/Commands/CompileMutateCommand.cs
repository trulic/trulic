using System.ComponentModel;
using Spectre.Console;
using Spectre.Console.Cli;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Verification;
using Trulic.Verification.Mutation;
using MutationLoss = Trulic.Verification.MutationPolicy.MutationLoss;
using MutationPolicyAdapter = Trulic.Verification.Mutation.MutationOutcomePolicy;

namespace Trulic.Cli.Commands;

/// <summary>
/// Mutation analysis over a `.trulic` source tree (ADR-0019, #82): derive
/// variants of every executable declaration, judge each against its
/// entangle-filtered verify-row oracle, and report the native outcomes —
/// distinguished (by channel), indistinguishable, no independent oracle,
/// unassessed, equivalent. Two invocations refuse with exit 2, the code for
/// a run that never measured anything: one against a non-green baseline, and
/// <c>--write-baseline</c> scoped by <c>--target</c>, which would file
/// whole-tree Logic Hashes off one declaration's measurement. Gate findings
/// under <c>--fail-on</c> / <c>--fail-on-new</c> exit 3. What the run lost is one MutationLoss value
/// every output reads; under a selected gate, a variant lost to the harness
/// and a run that assessed nothing exit 4 when no finding outranks them,
/// while a run that derived no variant says so and exits 0. The CLI renders;
/// every decision lives in the dogfooded <c>MutationPolicy.trulic</c>.
/// </summary>
public sealed class CompileMutateCommand : Command<CompileMutateCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandOption("-i|--input <DIR>")]
        [Description("Directory containing .trulic source files")]
        public required string InputDir { get; init; }

        [CommandOption("--config <PATH>")]
        [Description("Path to trulic.json project config (default: auto-discovered from --input)")]
        public string? ConfigPath { get; init; }

        [CommandOption("--target <DECLARATION>")]
        [Description("Scope the run to one declaration (module-qualified, e.g. Billing.Invoice.TotalDue)")]
        public string? Target { get; init; }

        [CommandOption("--with-proofs")]
        [Description("Opt-in forall tier: re-discharge baseline-verified `verify … forall` claims, proven and sampled, against otherwise-indistinguishable variants (full SMT cost)")]
        public bool WithProofs { get; init; }

        [CommandOption("--no-prove-equivalence")]
        [Description("Skip the default SMT equivalence check for indistinguishable variants")]
        public bool NoProveEquivalence { get; init; }

        [CommandOption("--format <FORMAT>")]
        [Description("Output format: 'table' (default) or 'json' (the schema-pinned run artifact on stdout)")]
        public string? Format { get; init; }

        [CommandOption("--fail-on <OUTCOMES>")]
        [Description("Comma-separated outcomes that fail the build. Valid: indistinguishable (default: none — the run is informational)")]
        public string? FailOn { get; init; }

        [CommandOption("--fail-on-new <BASELINE>")]
        [Description("Logic-Hash ratchet: fail only on indistinguishable variants whose declaration's Logic Hash changed against the stored baseline file (the intended CI gate)")]
        public string? RatchetBaselinePath { get; init; }

        [CommandOption("--write-baseline <PATH>")]
        [Description("Write the per-declaration Logic-Hash baseline file consumed by --fail-on-new (whole-tree only: refused with --target)")]
        public string? WriteBaseline { get; init; }

        [CommandOption("--max-parallel <N>")]
        [Description("Upper bound on concurrently-executing variants (default: processor count). Result ordering does not change.")]
        public int? MaxParallel { get; init; }

        [CommandOption("--no-cache")]
        [Description("Execute every variant fresh, ignoring the .trulic/mutation-cache")]
        public bool NoCache { get; init; }

        [CommandOption("--allow-empty")]
        [Description("Exit 0 and end the run when the input directory holds no .trulic file; --format json then writes an empty artifact with Loss 'NothingDerived' (without it, an empty tree fails the run)")]
        public bool AllowEmpty { get; init; }
    }

    protected override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken)
    {
        if (CommandInput.IsInvalid(settings.InputDir, out var badInput))
            return badInput;

        if (settings.MaxParallel is < 1)
        {
            AnsiConsole.MarkupLine("[red]Error:[/] --max-parallel must be a positive integer.");
            return 1;
        }

        var jsonFormat = false;
        if (settings.Format is not null)
        {
            switch (settings.Format.ToLowerInvariant())
            {
                case "table": break;
                case "json": jsonFormat = true; break;
                default:
                    AnsiConsole.MarkupLine(
                        $"[red]Error:[/] Unknown --format '{Markup.Escape(settings.Format)}'. Expected one of: table, json.");
                    return 1;
            }
        }

        // In json mode stdout belongs to the artifact alone (the --format
        // contract): every human-facing line — config diagnostics, refusals,
        // errors — routes to standard error as plain text instead, so a
        // warning-producing but valid configuration still yields parseable
        // stdout. Plain Console.Error rather than a Spectre console: a
        // Spectre console over a redirected stderr silently drops output.
        void Status(string markup)
        {
            if (jsonFormat) Console.Error.WriteLine(Markup.Remove(markup));
            else AnsiConsole.MarkupLine(markup);
        }

        var failOnIndistinguishable = false;
        if (!string.IsNullOrWhiteSpace(settings.FailOn))
        {
            foreach (var token in settings.FailOn.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (string.Equals(token, "indistinguishable", StringComparison.OrdinalIgnoreCase))
                {
                    failOnIndistinguishable = true;
                    continue;
                }
                Status(
                    $"[red]Error:[/] Unknown --fail-on outcome '{Markup.Escape(token)}'. Valid: indistinguishable.");
                return 1;
            }
        }

        // A baseline records every declaration the hasher covers, while
        // --target narrows the run to one. The pair would file whole-tree
        // hashes from a run that assessed one declaration, absolving the rest
        // until their logic changes — the ratchet's own silent green.
        if (settings.WriteBaseline is not null && settings.Target is not null)
        {
            Status(
                "[yellow]Mutation analysis refused — --write-baseline records every declaration, "
                + "so it needs a full run.[/]");
            Status(
                "[yellow]Drop --target, or write the baseline from an unscoped run.[/]");
            // The refusal code, not the option-error code: nothing was
            // measured, which is the same claim a red baseline makes.
            return MutationPolicyAdapter.MutateExitCode(
                baselineRefused: true, MutationLoss.NoLoss, gateSelected: false, gateFindings: 0);
        }

        // The ratchet's stored side is read before any expensive work: gating
        // against a missing or malformed baseline would be gating against
        // garbage, so both are hard errors, not silent full-gate fallbacks.
        IReadOnlyDictionary<string, string>? storedBaseline = null;
        if (settings.RatchetBaselinePath is not null)
        {
            if (!File.Exists(settings.RatchetBaselinePath))
            {
                Status(
                    $"[red]Error:[/] --fail-on-new baseline file not found: [yellow]{Markup.Escape(settings.RatchetBaselinePath)}[/]. Generate one with --write-baseline.");
                return 1;
            }
            storedBaseline = MutationRatchet.ReadBaseline(File.ReadAllText(settings.RatchetBaselinePath));
            if (storedBaseline is null)
            {
                Status(
                    $"[red]Error:[/] --fail-on-new baseline file is not a readable mutation baseline: [yellow]{Markup.Escape(settings.RatchetBaselinePath)}[/].");
                return 1;
            }
        }

        var gateSelected = failOnIndistinguishable || settings.RatchetBaselinePath is not null;

        // Config discovery mirrors `compile verify`: explicit --config wins,
        // otherwise trulic.json is discovered upward from --input; error
        // diagnostics abort before any run (the severity overrides never
        // applied, so the run would not be the one CI asked for).
        var (config, configDiagnostics) = settings.ConfigPath is not null
            ? TrulicProjectConfigLoader.Load(settings.ConfigPath)
            : TrulicProjectConfigLoader.Discover(settings.InputDir);
        var configHasError = false;
        foreach (var diag in configDiagnostics)
        {
            if (jsonFormat)
                DiagnosticOutput.WriteDiagnosticLinePlain(diag, sourceFile: null, Console.Error);
            else
                DiagnosticOutput.WriteDiagnosticLine(diag, sourceFile: null);
            if (diag.Severity == DiagnosticSeverity.Error)
                configHasError = true;
        }
        if (configHasError)
        {
            Status("[red]Error:[/] invalid trulic.json; aborting mutation analysis.");
            return 1;
        }
        var configPath = settings.ConfigPath ?? TrulicProjectConfigLoader.FindConfigFile(settings.InputDir);
        var configDirectory = configPath is not null ? Path.GetDirectoryName(configPath) : null;

        // Deterministic module order regardless of filesystem enumeration:
        // the report, the artifact, and the ratchet all promise stable order.
        var files = Directory.GetFiles(settings.InputDir, "*.trulic", SearchOption.AllDirectories);
        Array.Sort(files, StringComparer.Ordinal);

        // A tree with no module has nothing to mutate. The baseline already
        // refuses it (exit 2, "carries no modules"), which reads like a red
        // baseline rather than an empty one, so the gate answers first and in
        // the same words as its sibling commands. An allowed empty tree ends
        // the run here: there is no baseline to report on.
        switch (CommandInput.SourcesVerdict(files.Length, settings.InputDir, settings.AllowEmpty, Status))
        {
            case CliPolicy.EmptyInputDecision.Variants.RejectEmpty:
                return 1;
            case CliPolicy.EmptyInputDecision.Variants.AllowEmpty:
                // An empty tree derives nothing, so it asks the policy the same
                // question every other run asks and reads the same answer: the
                // loss line, the baseline decision, the artifact and the exit
                // code all come from this one value.
                var emptyLoss = MutationPolicyAdapter.MutateMeasurementLoss(
                    unassessed: 0, noIndependentOracle: 0, denominator: 0, derived: 0);
                if (settings.WriteBaseline is not null
                    && BaselineRefusal(emptyLoss, settings.WriteBaseline, unassessed: 0, variants: 0)
                        is { } emptyRefusal)
                {
                    Status(emptyRefusal);
                }
                if (jsonFormat)
                {
                    // --format json owns standard output, and exit 0 with no
                    // bytes there is an artifact a consumer cannot parse.
                    Console.Out.WriteLine(MutationRunExporter.ToJson(
                        MutationRunExporter.EmptyArtifact(settings.WithProofs, emptyLoss)));
                }
                var emptyLossLine = LossLine(emptyLoss, unassessed: 0, noOracle: 0, variants: 0);
                if (emptyLossLine is not null)
                    Status(emptyLossLine);
                return MutationPolicyAdapter.MutateExitCode(
                    baselineRefused: false, emptyLoss, gateSelected, gateFindings: 0);
            default:
                break;
        }

        // The green-baseline gate (ADR-0019): a run against a red baseline
        // measures nothing, so the smart constructor refuses Result-style and
        // the refusal renders the offenders — honestly, on the warning path,
        // with its own exit code so CI can tell "not measured" from "failed".
        var baselineResult = MutationBaseline.Run(files, config, configDirectory, cancellationToken);
        if (baselineResult.IsError)
        {
            var rejection = baselineResult.Error;
            Status(
                $"[yellow]Mutation analysis refused — {Markup.Escape(rejection.Reason)}.[/]");
            foreach (var offender in rejection.Offenders)
                Status($"  [yellow]{Markup.Escape(offender)}[/]");
            Status("[yellow]Make `compile verify` green, then re-run mutation analysis.[/]");
            return MutationPolicyAdapter.MutateExitCode(
                baselineRefused: true, MutationLoss.NoLoss, gateSelected: false, gateFindings: 0);
        }

        var baseline = baselineResult.Value;
        var currentHashes = LogicHasher.ComputeTargetHashes(baseline.Modules);

        if (settings.Target is not null && !currentHashes.ContainsKey(settings.Target))
        {
            Status(
                $"[red]Error:[/] --target '{Markup.Escape(settings.Target)}' names no declaration in the compiled modules.");
            return 1;
        }

        MutationRunReport report;
        using (var runner = new MutationRunner())
        {
            report = runner.Run(
                baseline,
                new MutationRunOptions
                {
                    IncludeProofTier = settings.WithProofs,
                    CheckEquivalence = !settings.NoProveEquivalence,
                    TargetFqn = settings.Target,
                    MaxDegreeOfParallelism = settings.MaxParallel ?? Environment.ProcessorCount,
                    CacheRoot = settings.NoCache ? null : settings.InputDir,
                },
                cancellationToken);
        }

        var indistinguishable = report.Variants
            .Where(v => v.Outcome == MutationVariantOutcome.Indistinguishable)
            .ToList();
        var newIndistinguishable = storedBaseline is null
            ? 0
            : indistinguishable.Count(v => MutationRatchet.IsNew(v.Variant.TargetFqn, currentHashes, storedBaseline));

        // What the run lost is a fact about the run, and MutationPolicy's
        // MutateMeasurementLoss owns it (#979). Every output below reads this
        // one value — the baseline write, the artifact, the console line and
        // the exit code — so none of them can answer the question differently.
        var unassessed = report.Variants.Count(v => v.Outcome == MutationVariantOutcome.Unassessed);
        var noOracle = report.Variants.Count(v => v.Outcome == MutationVariantOutcome.NoIndependentOracle);
        var loss = MutationPolicyAdapter.MutateMeasurementLoss(
            unassessed, noOracle, report.DenominatorSize, report.Variants.Count);

        var findings = MutationPolicyAdapter.MutateGateFindings(
            indistinguishable.Count, newIndistinguishable,
            failOnIndistinguishable, storedBaseline is not null);
        var exitCode = MutationPolicyAdapter.MutateExitCode(
            baselineRefused: false, loss, gateSelected, findings);

        // The ratchet's stored side records what a measurement accounted for,
        // so any loss declines the write — whatever gate this run selected,
        // including none, which is what --write-baseline carries.
        if (settings.WriteBaseline is not null)
        {
            var refusal = BaselineRefusal(
                loss, settings.WriteBaseline, unassessed, report.Variants.Count);
            if (refusal is not null)
            {
                Status(refusal);
            }
            else
            {
                File.WriteAllText(settings.WriteBaseline, MutationRatchet.WriteBaseline(baseline.Modules));
                if (!jsonFormat)
                    AnsiConsole.MarkupLine($"Mutation baseline written to [blue]{Markup.Escape(settings.WriteBaseline)}[/].");
            }
        }

        if (jsonFormat)
        {
            Console.Out.WriteLine(MutationRunExporter.ToJson(
                MutationRunExporter.ToArtifact(baseline, report, settings.WithProofs, loss)));
        }
        else
        {
            Render(settings, baseline, report, indistinguishable, loss, config);
        }

        var lossLine = LossLine(loss, unassessed, noOracle, report.Variants.Count);
        if (lossLine is not null)
            Status(lossLine);
        if (findings > 0)
            Status($"[red]Mutation gate failed: {findings} gated finding(s).[/]");
        return exitCode;
    }

    /// <summary>The console line naming what the run lost, or null when it
    /// lost nothing. One value per shape through the single fold, so the
    /// message and the decisions cannot describe different runs.</summary>
    private static string? LossLine(MutationLoss loss, int unassessed, int noOracle, int variants) =>
        MutationPolicyAdapter.FoldLoss<string?>(
            loss,
            noLoss: null,
            variantsLost: $"[red]Mutation run lost {unassessed} of {variants} variant(s) "
                + "to the harness; a lost variant is not a measurement.[/]",
            nothingAssessed: $"[red]Mutation run assessed nothing: {noOracle} of {variants} "
                + "variant(s) report no independent oracle and none entered the denominator.[/]",
            nothingDerived: "[yellow]Mutation run derived no variant: this measures the catalog's reach, "
                + "not the verify surface.[/]");

    /// <summary>Why `--write-baseline` declines, or null when it writes. The
    /// ratchet's stored side records what a measurement accounted for, and the
    /// notice names the path so a caller who scripted the write against
    /// `git add` sees which file is missing.</summary>
    private static string? BaselineRefusal(
        MutationLoss loss, string path, int unassessed, int variants)
    {
        var reason = MutationPolicyAdapter.FoldLoss<string?>(
            loss,
            noLoss: null,
            variantsLost: $"this run lost {unassessed} of {variants} variant(s) to the harness",
            nothingAssessed: "this run assessed no variant",
            nothingDerived: "this run derived no variant");
        return reason is null
            ? null
            : $"[yellow]Mutation baseline not written to {Markup.Escape(path)}: {reason}, "
                + "so its Logic Hashes would ratchet on no measurement.[/]";
    }

    private static void Render(
        Settings settings,
        MutationBaseline baseline,
        MutationRunReport report,
        List<MutationVariantResult> indistinguishable,
        MutationLoss loss,
        TrulicProjectConfig? config)
    {
        var groups = MutationRunExporter.GroupByDeclaration(report);

        var summary = new Table().Border(TableBorder.Rounded);
        summary.AddColumn("Declaration");
        summary.AddColumn(new TableColumn("Variants").RightAligned());
        summary.AddColumn("Distinguished");
        summary.AddColumn(new TableColumn("Indistinguishable").RightAligned());
        summary.AddColumn(new TableColumn("No oracle").RightAligned());
        summary.AddColumn(new TableColumn("Unassessed").RightAligned());
        summary.AddColumn(new TableColumn("Equivalent").RightAligned());
        foreach (var group in groups)
        {
            var variants = group.Value;
            var indist = variants.Count(v => v.Outcome == MutationVariantOutcome.Indistinguishable);
            summary.AddRow(
                Markup.Escape(group.Key),
                $"{variants.Count}",
                DistinguishedCell(variants),
                indist > 0 ? $"[yellow]{indist}[/]" : "0",
                $"{variants.Count(v => v.Outcome == MutationVariantOutcome.NoIndependentOracle)}",
                $"{variants.Count(v => v.Outcome == MutationVariantOutcome.Unassessed)}",
                $"{variants.Count(v => v.Outcome == MutationVariantOutcome.EquivalentProved)}");
        }
        AnsiConsole.Write(summary);

        if (indistinguishable.Count > 0)
        {
            AnsiConsole.MarkupLine("[yellow]Indistinguishable variants:[/]");
            foreach (var v in indistinguishable)
                AnsiConsole.MarkupLine($"  {Markup.Escape(DiffLine(v))}");
        }

        // The per-declaration contract diagnostic (TRULIC3017): warning-band,
        // subject to the project's trulic.json severity overrides like every
        // other diagnostic — the policy decides which variants surface it.
        foreach (var v in indistinguishable)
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
                DiagnosticSeverity.Warning,
                v.Variant.Location);
            if (config is null)
            {
                DiagnosticOutput.WriteDiagnosticLine(diagnostic, SourceFileOf(settings, baseline, v.Variant.TargetFqn));
            }
            else if (TrulicProjectConfigLoader.TryApplyOverride(diagnostic, config, out var adjusted))
            {
                DiagnosticOutput.WriteDiagnosticLine(adjusted, SourceFileOf(settings, baseline, v.Variant.TargetFqn));
            }
        }

        AnsiConsole.MarkupLine(
            $"Effective oracle: {report.EffectiveOracleSize} verified verify row(s)" +
            (report.RefusedVerifyRowCount > 0
                ? $" ({report.RefusedVerifyRowCount} refused row(s) excluded)."
                : "."));
        AnsiConsole.MarkupLine(
            $"[dim]Tiers not assessed: {string.Join(", ", MutationRunExporter.ExcludedTiers(settings.WithProofs))}" +
            (settings.WithProofs ? "." : " (opt in to forall claims with --with-proofs).")+ "[/]");
        // A run that derived nothing has no ratio to state, and its loss line
        // names the branch instead. Every other run prints it, an empty
        // denominator included: `0/n` is the most informative line exactly
        // when the denominator empties.
        if (MutationPolicyAdapter.FoldLoss(
                loss, noLoss: true, variantsLost: true, nothingAssessed: true, nothingDerived: false))
        {
            AnsiConsole.MarkupLine(
                $"[dim]Context: {report.DistinguishedCount}/{report.DenominatorSize} denominator variant(s) distinguished " +
                "(analysis-rejected, no-oracle, unassessed, and equivalent variants excluded) — a ratio, never a gate.[/]");
        }
    }

    /// <summary>The Distinguished cell: total plus the per-channel breakdown
    /// (row failure, defect, proof, analysis). ByAnalysis is shown here but
    /// excluded from the denominator context line — it is evidence about the
    /// type system, not the rows.</summary>
    private static string DistinguishedCell(IReadOnlyList<MutationVariantResult> variants)
    {
        var row = variants.Count(v => v.Outcome == MutationVariantOutcome.DistinguishedByRowFailure);
        var defect = variants.Count(v => v.Outcome == MutationVariantOutcome.DistinguishedByDefect);
        var proof = variants.Count(v => v.Outcome == MutationVariantOutcome.DistinguishedByProof);
        var analysis = variants.Count(v => v.Outcome == MutationVariantOutcome.DistinguishedByAnalysis);
        var total = row + defect + proof + analysis;
        if (total == 0) return "0";

        var parts = new List<string>(4);
        if (row > 0) parts.Add($"row {row}");
        if (defect > 0) parts.Add($"defect {defect}");
        if (proof > 0) parts.Add($"forall {proof}");
        if (analysis > 0) parts.Add($"analysis {analysis}");
        return $"[green]{total}[/] ({string.Join(", ", parts)})";
    }

    private static string DiffLine(MutationVariantResult v) =>
        $"{v.Variant.TargetFqn} {SpanText(v)}: {EditText(v)} — {OracleText(v)}"
        + (v.EquivalenceAssessment is { Verdict: EquivalenceVerdict.Refused } refusal
            ? $" [equivalence check refused: {refusal.DiagnosticCode} — {refusal.Cause}]"
            : "");

    private static string SpanText(MutationVariantResult v) =>
        v.Variant.End is { } end
            ? $"({v.Variant.Location.Line},{v.Variant.Location.Column}-{end.Line},{end.Column})"
            : $"({v.Variant.Location.Line},{v.Variant.Location.Column})";

    private static string EditText(MutationVariantResult v) =>
        $"`{v.Variant.Original}` -> `{v.Variant.Replacement}`";

    private static string OracleText(MutationVariantResult v) =>
        v.ExecutedRowCount > 0
            ? $"{v.ExecutedRowCount} oracle row(s) ran and passed"
            : $"no oracle row reaches the edited site ({v.OracleRowCount} row(s) in its oracle)";

    /// <summary>Whether the mutated declaration is public. Pure/contextual
    /// functions carry no visibility modifier and are implicitly public; only
    /// a bare (non-<c>public</c>) <c>extern</c> is library-internal, and
    /// non-function subjects (transitions, projections) are always part of
    /// the exported surface.</summary>
    private static bool IsPublicDeclaration(IReadOnlyList<ModuleDecl> modules, string targetFqn)
    {
        var split = targetFqn.LastIndexOf('.');
        if (split <= 0) return true;
        var moduleName = targetFqn.Substring(0, split);
        var declName = targetFqn.Substring(split + 1);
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

    /// <summary>The mutated declaration's source file, rendered relative to
    /// --input like every other command; null when the module cannot be
    /// located (the diagnostic still renders, just file-less).</summary>
    private static string? SourceFileOf(Settings settings, MutationBaseline baseline, string targetFqn)
    {
        var split = targetFqn.LastIndexOf('.');
        if (split <= 0) return null;
        var moduleName = targetFqn.Substring(0, split);
        for (var i = 0; i < baseline.Modules.Count && i < baseline.ModulePaths.Count; i++)
        {
            if (string.Equals(baseline.Modules[i].Name, moduleName, StringComparison.Ordinal))
                return Path.GetRelativePath(settings.InputDir, baseline.ModulePaths[i]);
        }
        return null;
    }
}
