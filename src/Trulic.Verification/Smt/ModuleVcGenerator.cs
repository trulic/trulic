using System;
using System.Collections.Generic;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Diagnostics;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Smt;

public static class ModuleVcGenerator
{
    public readonly record struct Output(
        IReadOnlyList<VerificationResult> Results,
        IReadOnlyList<Diagnostic> Diagnostics)
    {
        internal IReadOnlyDictionary<Diagnostic, VerificationResult>? Claims { get; init; }
    }

    public static Output Run(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        IReadOnlyDictionary<string, VerificationResult>? verifiedProofs = null,
        IReadOnlySet<string>? limitToModules = null,
        IReadOnlySet<string>? witnessedVariants = null,
        int maxParallelSmt = 1,
        LandingProofCache? landingCache = null,
        CancellationToken cancellationToken = default) =>
        Run(modules, modulePaths, verifiedProofs, limitToModules, witnessedVariants, maxParallelSmt, landingCache, preboundModules: null, cancellationToken);

    internal static Output Run(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        IReadOnlyDictionary<string, VerificationResult>? verifiedProofs,
        IReadOnlySet<string>? limitToModules,
        IReadOnlySet<string>? witnessedVariants,
        int maxParallelSmt,
        LandingProofCache? landingCache,
        IReadOnlyList<BoundModule>? preboundModules,
        CancellationToken cancellationToken = default)
    {
        Func<int, BoundModule?>? prebound = preboundModules is { Count: > 0 } && preboundModules.Count == modules.Count
            ? i => ReferenceEquals(preboundModules[i].Syntax, modules[i]) ? preboundModules[i] : null
            : null;
        var output = Discharge(
            CollectSubjects(modules, modulePaths, limitToModules, landingCache, claimFilter: null, prebound: prebound, cancellationToken: cancellationToken),
            verifiedProofs, witnessedVariants, maxParallelSmt, cancellationToken);
        landingCache?.Commit();
        return output;
    }

    internal static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        IReadOnlySet<string>? limitToModules = null,
        LandingProofCache? landingCache = null,
        CancellationToken cancellationToken = default) =>
        CollectSubjects(modules, modulePaths, limitToModules, landingCache, claimFilter: null, cancellationToken: cancellationToken);

    internal static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        IReadOnlySet<string>? limitToModules,
        LandingProofCache? landingCache,
        IReadOnlySet<ModuleVcClaim>? claimFilter,
        bool proveOnly = false,
        Func<string, bool>? rootFilter = null,
        Func<int, BoundModule?>? prebound = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(modulePaths);
        if (modules.Count != modulePaths.Count)
        {
            throw new ArgumentException(
                "modules and modulePaths must have identical length.", nameof(modulePaths));
        }

        bool Wants(ModuleVcClaim claim) => claimFilter is null || claimFilter.Contains(claim);

        ModuleAnalysisSet? sharedAnalyses = null;
        var subjects = new List<ModuleVcSubject>();
        for (int i = 0; i < modules.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (limitToModules is not null && !limitToModules.Contains(modules[i].Name))
                continue;
            // Bypass HirBinder.BoundCache: MutationRunner caches function overlays whose syntax index is the baseline's.
            var hir = prebound?.Invoke(i)
                ?? HirBinder.BindOver(modules[i], (sharedAnalyses ??= ModuleAnalysisSet.Build(modules)).For(modules[i]));
            var sourceFile = modulePaths[i];

            if (Wants(ModuleVcClaim.CheckSatisfiability))
                subjects.AddRange(CheckSatisfiabilityGenerator.CollectSubjects(sourceFile, hir));
            if (Wants(ModuleVcClaim.RejectionCompleteness))
                subjects.AddRange(RejectionCompletenessGenerator.CollectSubjects(sourceFile, hir));
            if (Wants(ModuleVcClaim.MatchExhaustivenessUnderGuards))
                subjects.AddRange(MatchExhaustivenessGenerator.CollectSubjects(sourceFile, hir));
            if (Wants(ModuleVcClaim.InvariantPreservation))
                subjects.AddRange(InvariantPreservationGenerator.CollectSubjects(sourceFile, hir, proveOnly, rootFilter));
            if (Wants(ModuleVcClaim.DecisionTableCoverage) || Wants(ModuleVcClaim.DecisionTableReachability))
                subjects.AddRange(DecisionTableGenerator.CollectSubjects(sourceFile, hir));
            if (Wants(ModuleVcClaim.TransitionArrowReachability) || Wants(ModuleVcClaim.TransitionFallthrough))
                subjects.AddRange(TransitionChainGenerator.CollectSubjects(sourceFile, hir));
            if (Wants(ModuleVcClaim.AliasLanding))
                subjects.AddRange(LandingProofGenerator.CollectSubjects(sourceFile, hir, landingCache, proveOnly, rootFilter, unstrippedModule: modules[i]));
        }
        return subjects;
    }

    internal static Output Discharge(
        IReadOnlyList<ModuleVcSubject> subjects,
        IReadOnlyDictionary<string, VerificationResult>? verifiedProofs = null,
        IReadOnlySet<string>? witnessedVariants = null,
        int maxParallelSmt = 1,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(subjects);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxParallelSmt, 1);
        using var executionCancellation = SolverBounds.UseExecutionCancellation(cancellationToken);

        var proofs = verifiedProofs ?? EmptyVerifiedProofs;
        var witnesses = witnessedVariants ?? EmptyWitnesses;
        var results = new VerificationResult[subjects.Count];
        var diagSlots = new List<Diagnostic>[subjects.Count];

        SmtWorkScheduler.For(subjects.Count, maxParallelSmt, i =>
        {
            var localDiags = new List<Diagnostic>();
            var ctx = new ModuleVcDischargeContext(proofs, witnesses, localDiags);
            VerificationResult result;
            try { result = subjects[i].Discharge(subjects[i], ctx); }
            catch (EncoderResourceException exception)
            {
                var subject = subjects[i];
                result = new VerificationResult(subject.EntryName, subject.SourceFile, subject.Line, subject.Column,
                    VerificationState.Unverified, exception.Message, TargetFunction: subject.TargetFunction,
                    Claim: subject.Claim, Reason: VerificationFailureReason.OperationalResourceFailure, Tier: subject.Tier);
            }
            results[i] = result.Reason == VerificationFailureReason.OperationalResourceFailure
                ? result with { State = VerificationState.Unverified } : result;
            if (DecisionCoverageDiagnostic(results[i]) is { } diagnostic)
                localDiags.Add(diagnostic);
            diagSlots[i] = localDiags;
        }, cancellationToken);

        var diagnostics = new List<Diagnostic>();
        Dictionary<Diagnostic, VerificationResult>? claims = null;
        for (var i = 0; i < diagSlots.Length; i++)
        {
            foreach (var diagnostic in diagSlots[i])
            {
                diagnostics.Add(diagnostic);
                claims ??= new(ReferenceEqualityComparer.Instance);
                claims[diagnostic] = results[i];
            }
        }

        return new Output(results, diagnostics) { Claims = claims };
    }

    internal static Diagnostic? DecisionCoverageDiagnostic(VerificationResult result)
    {
        if (result.State == VerificationState.Verified
            || result.Claim is not (ModuleVcClaim.DecisionTableCoverage or ModuleVcClaim.MatchExhaustivenessUnderGuards))
            return null;

        var message = result.State == VerificationState.Failed
            ? result.Message!
            : $"Cannot establish decision coverage. {result.Message}";
        return new Diagnostic(DiagnosticCodes.IncompleteDecision, message, DiagnosticSeverity.Error,
            new SourceLocation(result.Line, result.Column))
        {
            SourceFile = result.SourceFile,
            Help = result.State == VerificationState.Failed
                ? "Cover the missing input or restrict the admitted inputs."
                : "Add an unguarded wildcard (_) fallback for all inputs.",
        };
    }

    private static readonly IReadOnlyDictionary<string, VerificationResult> EmptyVerifiedProofs
        = new Dictionary<string, VerificationResult>(0);

    private static readonly IReadOnlySet<string> EmptyWitnesses = new HashSet<string>(0);

    internal static Diagnostic EncoderInternalDiagnostic(
        string claim, string subject, string detail, SourceLocation location, string? sourceFile = null)
        => new(
            DiagnosticCodes.EncoderInternalFailure,
            $"Encoder failure while discharging {claim} VC for `{subject}`: {detail}",
            DiagnosticSeverity.Warning,
            location)
        {
            SourceFile = sourceFile,
        };

    internal static VerificationFailureReason RefusalReasonFor(EncoderUnknownException ex)
        => ex switch
        {
            EncoderRefusalException refusal => refusal.Reason,
            _ => VerificationFailureReason.RefusedOperator,
        };
}
