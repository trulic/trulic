using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Config;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax;
using Trulic.Verification.MutationPolicy;
using Trulic.Verification.Smt;

namespace Trulic.Verification.Mutation;

internal sealed record MutationGatePreflightError(string Message);

internal sealed record MutationGateDiagnostic(
    (string Target, string Op, string Edit, int Occurrence) Key,
    Diagnostic Diagnostic,
    string? SourceFile,
    string Owner);

internal enum MutationGateStatus
{
    Completed,
    SkippedHasErrors,
    FailedPreflight,
}

internal sealed record MutationGateOutcome(
    MutationGateStatus Status,
    int Errors,
    IReadOnlyDictionary<string, MutationRatchet.Entry>? Evidence,
    string? PreflightError = null,
    IReadOnlyList<MutationGateDiagnostic>? Diagnostics = null,
    IReadOnlyDictionary<(string Target, string Op, string Edit, int Occurrence), Diagnostic>? DiagnosticsByKey = null,
    string? LossMessage = null,
    string? WrittenBaselinePath = null,
    IReadOnlyList<DocMutationVariant>? AllVariants = null,
    int MeasuredVariants = 0,
    int MeasuredDeclarations = 0,
    int ReusedDeclarations = 0,
    IReadOnlySet<string>? SkippedTargets = null,
    int StoredBaselineCount = 0,
    bool BaselineExisted = false,
    Func<DocMutationVariant, (MutationVariant Site, string? SourceFile, string Edit)>? LocateSite = null)
{
    internal Dictionary<MutationVariant, IReadOnlyDictionary<string, object>> Comparisons { get; init; } = [];

    public int UnmeasuredExchanges { get; init; }
}

/// <param name="Edit">A variant's edit as a build hint prints it.</param>
internal sealed record MutationGateExecutionContext(
    MutationBaseline Baseline,
    int ReusedVariants,
    int ReusedDeclarations,
    Func<MutationVariant, string> Edit);

internal static class MutationGateRunner
{
    public const string BaselineFileName = MutationRatchet.FileName;

    internal sealed record Snapshot(string? Text, MutationRatchet.Stored? Stored, MutationRatchet.ReadProblem? Problem)
    {
        internal static Snapshot Read(string rootDirectory, Snapshot? previous = null)
        {
            var path = Path.Combine(rootDirectory, BaselineFileName);
            if (!File.Exists(path)) return new(null, null, null);
            var text = File.ReadAllText(path);
            if (previous?.Text == text) return previous;
            var (stored, problem) = MutationRatchet.Read(text);
            return new(text, stored, problem);
        }
    }

    public static MutationGateOutcome Run(
        string rootDirectory,
        TrulicProjectConfig config,
        VerifyRun run,
        bool updateBaseline,
        bool hasErrorDiagnostics,
        bool hasFailingStates,
        Func<MutationGateExecutionContext, Func<IMutationProgress?, MutationRunReport>, MutationRunReport>? executeWithProgress = null,
        Action<bool>? onCancelled = null,
        Snapshot? preloadedBaseline = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rootDirectory);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(run);

        var baselinePath = Path.Combine(rootDirectory, BaselineFileName);

        if (updateBaseline && (hasErrorDiagnostics || hasFailingStates))
        {
            return new MutationGateOutcome(
                MutationGateStatus.FailedPreflight,
                Errors: 1,
                Evidence: null,
                PreflightError: $"{BaselineFileName} not written: the build fails, so its hashes would record logic no passing row measured.");
        }

        if (updateBaseline)
        {
            var unmeasured = run.Results.Count(r => r.State == VerificationState.Failed
                || (r.State == VerificationState.Unverified
                    && VerificationStatePolicy.ClaimKindOf(r) == VerificationPolicy.ClaimKind.Verify));
            if (unmeasured > 0)
            {
                return new MutationGateOutcome(
                    MutationGateStatus.FailedPreflight,
                    Errors: 1,
                    Evidence: null,
                    PreflightError: $"{BaselineFileName} not written: {unmeasured} verify row(s) failed or did not run, "
                        + "so its hashes would record logic no passing row measured, whatever verify.failOn says.");
            }
        }

        IReadOnlyDictionary<string, MutationRatchet.Entry> stored = new Dictionary<string, MutationRatchet.Entry>();
        var storedCatalog = MutationRatchet.CatalogVersion;
        var (text, read, problem) = Snapshot.Read(rootDirectory, preloadedBaseline);
        var baselineExists = text is not null;
        if (baselineExists)
        {
            if (read is not null)
            {
                stored = read.Entries;
                storedCatalog = read.Catalog;
            }
            else if (!updateBaseline)
            {
                var error = problem is MutationRatchet.ReadProblem.OlderSchema or MutationRatchet.ReadProblem.RetiredAcceptance
                    ? $"{baselinePath} uses retired mutation evidence (#1285). `trulic compile --update-baseline` rewrites it."
                    : $"{baselinePath} is not a readable mutation baseline. `trulic compile --update-baseline` rewrites it.";
                return new MutationGateOutcome(
                    MutationGateStatus.FailedPreflight,
                    Errors: 1,
                    Evidence: null,
                    PreflightError: error);
            }
        }

        if (hasErrorDiagnostics)
        {
            return new MutationGateOutcome(
                MutationGateStatus.SkippedHasErrors,
                Errors: 0,
                Evidence: null);
        }

        var baselineResult = MutationBaseline.From(run, config, rootDirectory, skipFailedDeclarations: true);
        if (baselineResult.IsError)
        {
            var reason = baselineResult.Error.Reason;
            return new MutationGateOutcome(
                MutationGateStatus.FailedPreflight,
                Errors: 1,
                Evidence: null,
                PreflightError: updateBaseline
                    ? $"{BaselineFileName} not written: {reason}."
                    : $"mutation analysis could not run: {reason}.");
        }

        var baseline = baselineResult.Value;
        var current = MutationRatchet.Current(baseline.Modules, baseline.UntakenOutcomes, baseline.Analysis)
            .Where(entry => run.IsOwnTarget(entry.Key))
            .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
        MutationResults.TryRead(rootDirectory, out var file);
        var currentMeasurements = file.Declarations;
        var partial = file.SkippedTargets?.Select(subject => subject.Target).ToHashSet(StringComparer.Ordinal);

        // Compute the changed-target set once instead of re-evaluating per consumer.
        // Keep skipped declaration names eligible in changedTargets because a same-named
        // type alias and function share one FQN and MutationRunner skips by (TargetFqn, SubjectKind).
        var changedTargets = new HashSet<string>(StringComparer.Ordinal);
        var reused = new List<string>();
        foreach (var target in current.Keys)
        {
            var hasCurrent = currentMeasurements.TryGetValue(target, out var live)
                && !baseline.SkippedDeclarations.Contains(target) && partial?.Contains(target) != true
                && live.Logic == current[target].Logic && live.Rows == current[target].Rows;
            var complete = hasCurrent && live!.Verdicts is { } counts && live.Details is { } variants
                && counts == DocMutationCounts.Of(variants)
                && variants.All(variant => variant.Owners is not null && variant.Verdict != DocMutationVerdict.Unassessed);
            var isChanged = !MutationPolicyFunctions.ReuseEvidence(
                storedCatalog == MutationRatchet.CatalogVersion,
                !MutationRatchet.IsChanged(target, current, stored),
                hasCurrent,
                complete);
            if (isChanged)
                changedTargets.Add(target);
            else
                reused.Add(target);
        }

        var reusedVariantCount = reused.Sum(target => currentMeasurements[target].Details!.Count);
        VerificationWork.Current.Value?.Count("reusedVariants", reusedVariantCount);
        // A hint hides what the guide hides; binding for it waits for the first hint.
        var redaction = new Lazy<DocMutationRedaction>(() => new DocMutationRedaction(baseline.Modules, baseline.BoundModules));
        string Edit(MutationVariant site) => redaction.Value.ShowsEdit(site) ? RenderedEdit(site) : DocRedaction.Placeholder;
        var execContext = new MutationGateExecutionContext(baseline, reusedVariantCount, reused.Count, Edit);

        using var runner = new MutationRunner(equivalenceProver: new EquivalenceChecker(keepInputs: run.Inputs is not null));
        MutationRunReport Execute(IMutationProgress? progress) => runner.Run(baseline, new MutationRunOptions
        {
            IncludeProofTier = true,
            CheckEquivalence = true,
            MaxDegreeOfParallelism = Environment.ProcessorCount,
            CacheRoot = rootDirectory,
            TargetFilter = changedTargets.Contains,
            Progress = progress,
        }, cancellationToken);

        var report = executeWithProgress is not null
            ? executeWithProgress(execContext, Execute)
            : Execute(null);

        var identities = report.Identities();
        var measured = report.Variants.GroupBy(result => result.Variant.TargetFqn, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => (IReadOnlyList<DocMutationVariant>)group.Select(result =>
                MutationEvidence.Of(result, identities[result.Variant], ModuleOf(baseline, result.Variant.TargetFqn))).ToArray(),
                StringComparer.Ordinal);

        var evidence = new SortedDictionary<string, MutationRatchet.Entry>(StringComparer.Ordinal);
        foreach (var (target, entry) in current)
        {
            if (baseline.SkippedDeclarations.Contains(target) && !measured.ContainsKey(target)) continue;
            if (!changedTargets.Contains(target))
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

        // Seed the site index from already-measured variants; only generate the full
        // catalog lazily when a reused variant actually needs a site lookup.
        var sites = new Dictionary<(string Target, string Op, string Edit, int Occurrence), MutationVariant>();
        foreach (var (variant, identity) in identities)
            sites[(variant.TargetFqn, identity.Op, identity.Edit, identity.Occurrence)] = variant;
        var catalogLoaded = false;

        MutationVariant Locate(DocMutationVariant variant)
        {
            var key = (variant.Subject, variant.Op, variant.Edit, variant.Occurrence);
            if (!sites.TryGetValue(key, out var found))
            {
                if (!catalogLoaded)
                {
                    catalogLoaded = true;
                    var catalog = runner.Catalog(baseline)
                        .Select(item => item.Variant);
                    foreach (var (candidate, identity) in MutationRatchet.Identities(catalog))
                        sites[(candidate.TargetFqn, identity.Op, identity.Edit, identity.Occurrence)] = candidate;
                }
                if (!sites.TryGetValue(key, out found))
                    throw new InvalidOperationException("Persisted mutation identity is absent from the current catalog: " + key);
            }
            return found;
        }

        var errors = 0;
        var diagnosticsByKey = new Dictionary<(string Target, string Op, string Edit, int Occurrence), Diagnostic>();
        var emittedDiagnostics = new List<MutationGateDiagnostic>();
        var all = evidence.Values.SelectMany(entry => entry.Variants!).ToArray();

        foreach (var variant in all.Where(variant => variant.Verdict == DocMutationVerdict.Indistinguishable
            || variant.DiagnosticCode == DiagnosticCodes.ToolchainDisagreement))
        {
            var site = Locate(variant);
            var shown = redaction.Value.Shown(variant);
            var disputed = variant.DiagnosticCode == DiagnosticCodes.ToolchainDisagreement;
            if (!disputed && variant.Verdict == DocMutationVerdict.Indistinguishable
                && !MutationOutcomePolicy.SurfacesContractDiagnostic(MutationVariantOutcome.Indistinguishable,
                    site.SubjectKind == MutationSubjectKind.Function
                        ? baseline.Locate(variant.Subject)?.Function?.Visibility ?? Visibility.Public : Visibility.Public))
                continue;

            var diagnostic = disputed
                ? new Diagnostic(DiagnosticCodes.ToolchainDisagreement,
                    $"Mutation equivalence of '{variant.Subject}' ({Edit(site)}): {CauseFragment(shown.Cause)}. "
                    + "Z3 and the run disagree, so the toolchain is wrong here. Report it with this variant; trulic.json cannot lower it."
                    + (variant.Equivalence == DocEquivalenceVerdict.Disproved ? Guidance(shown, site) : ""),
                    DiagnosticSeverity.Error, site.Location)
                : new Diagnostic(DiagnosticCodes.IndistinguishableMutationVariant,
                    $"The checks missed a change to '{variant.Subject}': {Edit(site)} — "
                    + (variant.ExecutedRows > 0 ? $"Examples that reached the change and passed: {variant.ExecutedRows}."
                        : $"None of the {variant.OracleRows} examples reached the change.")
                    + Guidance(shown, site), DiagnosticSeverity.Error, site.Location)
                {
                    SuggestedRow = shown.Row is null || Hidden(shown.Row) ? null
                        : MutationSuggestion.For(variant.Subject, site.SubjectKind, shown.Row),
                };

            if (!TrulicProjectConfigLoader.TryApplyOverride(diagnostic, config, out var adjusted))
                continue;
            var key = (variant.Subject, variant.Op, variant.Edit, variant.Occurrence);
            diagnosticsByKey[key] = adjusted;
            emittedDiagnostics.Add(new MutationGateDiagnostic(key, adjusted, SourceFileOf(rootDirectory, baseline, variant.Subject),
                MutationOracleIndex.OutcomeTarget(site)));
            if (adjusted.Severity == DiagnosticSeverity.Error) errors++;
        }

        var unassessed = all.Count(result => result.Verdict == DocMutationVerdict.Unassessed);
        var noOracle = all.Count(result => result.Verdict == DocMutationVerdict.NoIndependentOracle);
        var loss = MutationOutcomePolicy.MutateMeasurementLoss(unassessed, noOracle, all.Count(variant => variant.InDenominator), all.Length);
        var lossMessage = MutationOutcomePolicy.FoldLoss<string?>(loss, noLoss: null,
            variantsLost: $"Mutation analysis lost {unassessed} of {all.Length} variant(s) to the harness; a lost variant is not a measurement.",
            nothingAssessed: $"Mutation analysis assessed nothing: {noOracle} of {all.Length} variant(s) report no independent oracle and none entered the denominator.",
            nothingDerived: null);
        if (lossMessage is not null) errors++;

        // A build that Ctrl+C cancelled publishes nothing; the outcome cache keeps its runs.
        if (cancellationToken.IsCancellationRequested)
        {
            onCancelled?.Invoke(true);
            cancellationToken.ThrowIfCancellationRequested();
        }

        string? writtenBaselinePath = null;
        if (updateBaseline)
        {
            File.WriteAllText(baselinePath, MutationRatchet.Write(evidence));
            writtenBaselinePath = baselinePath;
        }

        var fresh = report.Variants.Where(v => v.EquivalenceAssessment is
                { Verdict: EquivalenceVerdict.Disproved, ArgumentsComplete: true, Arguments: not null })
            .ToDictionary(v => v.Variant, v => v.EquivalenceAssessment!.Arguments!);
        var comparisons = new Dictionary<MutationVariant, IReadOnlyDictionary<string, object>>();
        Dictionary<string, ReplayValue>? Input(DocMutationVariant variant)
        {
            var site = Locate(variant);
            if (site.SubjectKind != MutationSubjectKind.Function) return null;
            try
            {
                if (fresh.TryGetValue(site, out var values))
                {
                    comparisons.Add(site, values);
                    return ReplayValue.Pack(values);
                }
                if (changedTargets.Contains(variant.Subject)) return null;
                var storedInput = currentMeasurements[variant.Subject].Survivors?.FirstOrDefault(s =>
                    s.Op == variant.Op && s.Edit == variant.Edit && s.Occurrence == variant.Occurrence)?.Input;
                if (storedInput is not null && run.Inputs is not null)
                    comparisons.Add(site, ReplayValue.Unpack(storedInput));
                return storedInput;
            }
            catch (Exception error) when (error is System.Text.Json.JsonException or FormatException or ArithmeticException or ArgumentException)
            {
                return null;
            }
        }

        MutationResults.Record(rootDirectory, evidence, diagnosticsByKey, report.SkippedSubjects,
            variant => redaction.Value.Shown(variant), Input);
        var measuredDeclarations = report.Variants.Select(result => (result.Variant.TargetFqn, result.Variant.SubjectKind)).Distinct().Count();

        // Pre-resolve survivor sites before disposing runner so callers can render step summaries without a live runner.
        var survivorSites = new Dictionary<(string Target, string Op, string Edit, int Occurrence), (MutationVariant Site, string? SourceFile, string Edit)>();
        foreach (var survivor in all.Where(v => v.Verdict == DocMutationVerdict.Indistinguishable))
        {
            var key = (survivor.Subject, survivor.Op, survivor.Edit, survivor.Occurrence);
            var site = Locate(survivor);
            survivorSites[key] = (site, SourceFileOf(rootDirectory, baseline, survivor.Subject), Edit(site));
        }

        return new MutationGateOutcome(
            MutationGateStatus.Completed,
            Errors: errors + baseline.SkippedTargets.Count,
            Evidence: evidence,
            Diagnostics: emittedDiagnostics,
            DiagnosticsByKey: diagnosticsByKey,
            LossMessage: lossMessage,
            WrittenBaselinePath: writtenBaselinePath,
            AllVariants: all,
            MeasuredVariants: report.Variants.Count,
            MeasuredDeclarations: measuredDeclarations,
            ReusedDeclarations: reused.Count,
            SkippedTargets: baseline.SkippedTargets,
            StoredBaselineCount: stored.Count,
            BaselineExisted: baselineExists,
            LocateSite: variant => survivorSites[(variant.Subject, variant.Op, variant.Edit, variant.Occurrence)])
        {
            Comparisons = comparisons,
            UnmeasuredExchanges = report.UnmeasuredExchanges,
        };
    }

    public static string RenderedEdit(MutationVariant variant) =>
        variant.Op == MutationOp.CheckOperandDrop
            ? $"drop `{variant.RemovedOperand ?? variant.Original}` from its check"
            : $"`{variant.Original}` -> `{variant.Replacement}`";

    public static string? SourceFileOf(string rootDirectory, MutationBaseline baseline, string targetFqn) =>
        baseline.Locate(targetFqn) is { } site ? Path.GetRelativePath(rootDirectory, site.Path) : null;

    private static ParsedModule ModuleOf(MutationBaseline baseline, string targetFqn) =>
        baseline.Modules
            .Where(module => targetFqn.StartsWith(module.Name + ".", StringComparison.Ordinal))
            .OrderByDescending(module => module.Name.Length)
            .First();

    private static string Guidance(DocMutationVariant variant, MutationVariant site)
    {
        // No run replays a shape or an arrow on its own, so the input comes without a row.
        if (variant is { Equivalence: DocEquivalenceVerdict.Refused, Witness: { } input }
            && site.SubjectKind is not (MutationSubjectKind.Function or MutationSubjectKind.TypeAlias))
        {
            var (tells, requires) = site.Op == MutationOp.CheckReorder ? ("decides the order", "rejection") : ("tells it apart", "result");
            return (Hidden(input) ? $" An input {tells}, but the hint leaves it out, because a protected value decides it."
                : $" An input {tells} ({input}).") + $" Add a verify row at such an input, and state the {requires} that the rule requires.";
        }
        if (variant.Comparison is { } comparison)
        {
            if (variant.OriginalOutcome is null || variant.VariantOutcome is not { } variantOutcome)
                return RefusalGuidance(variant, site);
            var guidance = MutationOutcomePolicy.GuidanceFor(comparison, variantOutcome, variant.Row is not null);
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
            return Disproof(new EquivalenceAssessment(EquivalenceVerdict.Disproved, Witness: variant.Witness,
                Row: variant.Row, Sampling: variant.Sampling is null ? null : new EquivalenceSamplingEvidence(
                    variant.Sampling.Seed, variant.Sampling.Requested, variant.Sampling.Attempted, variant.Sampling.Compared,
                    variant.Sampling.Excluded, variant.Sampling.Lost, variant.Sampling.RequiredBoundaryCases,
                    variant.Sampling.BoundariesComplete)), site);
        }
        return variant.Equivalence == DocEquivalenceVerdict.Refused
            ? RefusalGuidance(variant, site)
            : " The equivalence check does not decide this kind of declaration. Add a verify row that pins the edited behavior.";
    }

    private static string Noun(MutationVariant variant) => variant.RemovedConnective switch
    {
        "||" => "alternative",
        "&&" => "operand",
        _ => "check",
    };

    private static string Direction(DocMutationVariant evidence, MutationVariant variant) =>
        variant.Op != MutationOp.CheckOperandDrop || Hidden(evidence.Witness) || Hidden(evidence.Row) ? "" : evidence.VariantOutcome switch
        {
            DocMutationOutcomeKind.Returned => $" If the rule should accept that input, delete the {Noun(variant)} instead.",
            DocMutationOutcomeKind.Rejected when !string.IsNullOrWhiteSpace(evidence.VariantRejectionDisplay)
                && !Hidden(evidence.VariantRejectionDisplay) =>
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
        if (Hidden(cause))
            return "the hint leaves out the cause, because a protected value decides it";
        var text = string.IsNullOrWhiteSpace(cause)
            ? "the whole-subject comparison did not decide equivalence"
            : cause.Trim().TrimEnd('.', '!', '?');
        if (!lowerFirst || text.Length == 0) return text;
        return char.ToLowerInvariant(text[0]) + text[1..];
    }

    private static string ComparedInput(DocMutationVariant variant) =>
        Hidden(variant.Witness) || variant.ComparedInput?.Any(value => Hidden(value.Display)) == true
            ? " The hint leaves out the compared input, because a protected value decides it."
        : variant.ComparedInput is { Count: > 0 } values
        ? $" The compared input was {string.Join(", ", values.Select(value => value.Name + " = " + value.Display))}."
        : variant.Witness is null ? "" : $" The compared input was {variant.Witness}.";

    private static string NeutralActions(MutationVariant site) =>
        " Add a verify row that pins the intended outcome."
        + (site.Op == MutationOp.CheckOperandDrop ? $" Delete the {Noun(site)} if the rule does not need it." : "");

    /// <summary>Whether <paramref name="text"/> is a value the guide hides (<see cref="DocMutationRedaction"/>).</summary>
    private static bool Hidden(string? text) => text == DocRedaction.Placeholder;

    /// <summary>The advice for a validated distinguishing row: the row's inputs with the blank for the result, which
    /// the author states.</summary>
    private static string DraftAdvice(string row, string function, MutationVariant variant) =>
        RowDraft.Of(row) is { } draft
            ? $"ask the policy owner for the expected result. Add `{draft}` to a verify block of `{function}`."
            : "no row could be drafted at that input." + NeutralActions(variant);

    private static string Disproof(EquivalenceAssessment assessment, MutationVariant variant)
    {
        var function = variant.TargetFqn[(variant.TargetFqn.LastIndexOf('.') + 1)..];
        if (Hidden(assessment.Witness) || Hidden(assessment.Row))
            return (assessment.Sampling is null ? " The versions differ" : " Sampling found a difference")
                + ". Trulic hides the input to protect a value." + NeutralActions(variant);
        if (assessment.Sampling is not null)
            return assessment.Row is null
                ? $" Sampling found a difference ({assessment.Witness}), but no row could be written at that input."
                    + NeutralActions(variant)
                : $" Sampling found a difference ({assessment.Witness}): {DraftAdvice(assessment.Row, function, variant)}";
        return (assessment.Witness, assessment.Row) switch
        {
            (not null, not null) =>
                $" The versions differ ({assessment.Witness}): {DraftAdvice(assessment.Row, function, variant)}",
            (not null, null) =>
                $" The versions differ ({assessment.Witness}), but no row could be written at that input."
                + NeutralActions(variant),
            _ => " The versions differ, but no row could be written at that input." + NeutralActions(variant),
        };
    }
}
