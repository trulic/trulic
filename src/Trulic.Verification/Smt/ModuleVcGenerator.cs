using System;
using System.Collections.Generic;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification.Smt;

public static class ModuleVcGenerator
{
    public readonly record struct Output(
        IReadOnlyList<VerificationResult> Results,
        IReadOnlyList<Diagnostic> Diagnostics);

    public static Output Run(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        IReadOnlyDictionary<string, VerificationResult>? verifiedProofs = null,
        IReadOnlySet<string>? limitToModules = null,
        IReadOnlySet<string>? witnessedVariants = null,
        int maxParallelSmt = 1,
        LandingProofCache? landingCache = null,
        CancellationToken cancellationToken = default)
    {
        var output = Discharge(
            CollectSubjects(modules, modulePaths, limitToModules, landingCache, cancellationToken: cancellationToken),
            verifiedProofs, witnessedVariants, maxParallelSmt, cancellationToken);
        landingCache?.Commit();
        return output;
    }

    internal static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        IReadOnlySet<string>? limitToModules = null,
        LandingProofCache? landingCache = null,
        CancellationToken cancellationToken = default) =>
        CollectSubjects(modules, modulePaths, limitToModules, landingCache, claimFilter: null, cancellationToken: cancellationToken);

    internal static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        IReadOnlySet<string>? limitToModules,
        LandingProofCache? landingCache,
        IReadOnlySet<ModuleVcClaim>? claimFilter,
        bool proveOnly = false,
        Func<string, bool>? rootFilter = null,
        ModuleAnalysisSet? precomputedAnalyses = null,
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

        var subjects = new List<ModuleVcSubject>();
        IReadOnlyDictionary<string, ModuleDecl>? moduleLookup = null;
        IReadOnlyDictionary<(string Module, string Function), bool>? calleeEmits = null;
        for (int i = 0; i < modules.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (limitToModules is not null && !limitToModules.Contains(modules[i].Name))
                continue;
            ModuleDecl module;
            ModuleAnalysis analysis;
            if (precomputedAnalyses?.TryForName(modules[i].Name) is { } precomputed)
            {
                module = precomputed.Module;
                analysis = precomputed;
            }
            else
            {
                moduleLookup ??= ModuleVisibility.BuildModuleLookup(modules);
                calleeEmits ??= ModuleVisibility.BuildCalleeEmits(modules);
                module = UfcsRewriter.RewriteModule(
                    modules[i], allModules: modules, moduleLookup: moduleLookup, calleeEmits: calleeEmits);
                analysis = ModuleAnalysis.Build(module, modules);
            }
            var sourceFile = modulePaths[i];

            if (Wants(ModuleVcClaim.CheckSatisfiability))
                subjects.AddRange(CheckSatisfiabilityGenerator.CollectSubjects(module, sourceFile, analysis));
            if (Wants(ModuleVcClaim.RejectionCompleteness))
                subjects.AddRange(RejectionCompletenessGenerator.CollectSubjects(module, sourceFile, analysis));
            if (Wants(ModuleVcClaim.MatchExhaustivenessUnderGuards))
                subjects.AddRange(MatchExhaustivenessGenerator.CollectSubjects(module, sourceFile, analysis));
            if (Wants(ModuleVcClaim.InvariantPreservation))
                subjects.AddRange(InvariantPreservationGenerator.CollectSubjects(module, sourceFile, analysis, proveOnly, rootFilter));
            if (Wants(ModuleVcClaim.DecisionTableCoverage) || Wants(ModuleVcClaim.DecisionTableReachability))
                subjects.AddRange(DecisionTableGenerator.CollectSubjects(module, sourceFile, analysis));
            if (Wants(ModuleVcClaim.TransitionArrowReachability) || Wants(ModuleVcClaim.TransitionFallthrough))
                subjects.AddRange(TransitionChainGenerator.CollectSubjects(module, sourceFile, analysis));
            if (Wants(ModuleVcClaim.AliasLanding))
                subjects.AddRange(LandingProofGenerator.CollectSubjects(module, sourceFile, analysis, landingCache, proveOnly, rootFilter, unstrippedModule: modules[i]));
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
            diagSlots[i] = localDiags;
        }, cancellationToken);

        var diagnostics = new List<Diagnostic>();
        foreach (var slot in diagSlots)
        {
            if (slot is { Count: > 0 })
                diagnostics.AddRange(slot);
        }

        return new Output(results, diagnostics);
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
