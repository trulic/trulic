using System;
using System.Collections.Generic;
using System.Threading;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Diagnostics;

namespace Trulic.Verification.Smt;

/// <summary>
/// Walks a parsed module and synthesizes whole-module verification
/// conditions per ADR-0003. One VC per:
/// <list type="bullet">
///   <item>declared rejection variant (rejection completeness),</item>
///   <item>(transformer × check clause) (invariant preservation),</item>
///   <item>shape / entity / refined-type with <c>check</c> (check satisfiability),</item>
///   <item>guarded <c>match</c> expression with no wildcard (match exhaustiveness under guards),</item>
///   <item>decision <c>table</c> with numeric / String / Boolean columns
///   (coverage &amp; per-row reachability, #394).</item>
/// </list>
///
/// <para>The generator is an additional <em>caller</em> of <see cref="SmtEncoder"/>
/// and <see cref="ProofRefusalPredicate"/>, not a parallel encoder
/// (ADR-0003 §Encoder substrate). Refusal flows through the existing
/// predicate; encoder exceptions are caught at the top level and surface
/// as <see cref="VerificationFailureReason.EncoderError"/> with a
/// <c>TRULIC8001</c> diagnostic.</para>
/// </summary>
public static class ModuleVcGenerator
{
    /// <summary>
    /// Bundle of <see cref="VerificationResult"/>s plus
    /// <see cref="Diagnostic"/>s, mirroring <see cref="ProofConjectureDispatcher.Output"/>.
    /// </summary>
    public readonly record struct Output(
        IReadOnlyList<VerificationResult> Results,
        IReadOnlyList<Diagnostic> Diagnostics);

    /// <summary>
    /// Generate module VCs for every parsed module in the supplied set.
    /// <para>
    /// <paramref name="limitToModules"/> restricts which modules VCs are
    /// synthesised and reported for, without narrowing the context used to
    /// build them: each module's <see cref="ModuleAnalysis"/> is always built
    /// over the full <paramref name="modules"/> set, so a field whose type is
    /// an alias imported from a sibling module resolves to its base sort.
    /// Supplying <c>null</c> generates VCs for every module. The incremental
    /// LSP path passes the requested module subset so it pays only their
    /// discharge cost while still typing imported members correctly.
    /// </para>
    /// </summary>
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
        // Enumerate every requested subject then discharge them all — the two
        // halves compose to the original whole-module behaviour, so callers of
        // Run see byte-identical results (#311).
        var output = Discharge(
            CollectSubjects(modules, modulePaths, limitToModules, landingCache, cancellationToken: cancellationToken),
            verifiedProofs, witnessedVariants, maxParallelSmt, cancellationToken);
        landingCache?.Commit();
        return output;
    }

    /// <summary>
    /// Enumerate the whole-module VC obligations for every requested module
    /// <b>without invoking Z3</b>. Walks the same subjects the four generators'
    /// discharge does — one per rejection variant, (transformer × check),
    /// checkable type, and guarded match — and yields each subject's identity
    /// (entry name, source file, location), target FQN, claim family, and
    /// scheduling tier. The heavy SMT work stays behind each
    /// <see cref="ModuleVcSubject.Discharge"/> closure, so a caller can list a
    /// VC's identity (or filter to a subset) before paying any discharge cost.
    /// <para>
    /// <paramref name="limitToModules"/> restricts which modules subjects are
    /// enumerated for, without narrowing the context used to build them: each
    /// module's <see cref="ModuleAnalysis"/> is always built over the full
    /// <paramref name="modules"/> set, so a field whose type is an alias
    /// imported from a sibling module resolves to its base sort. Supplying
    /// <c>null</c> enumerates every module.
    /// </para>
    /// </summary>
    internal static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        IReadOnlySet<string>? limitToModules = null,
        LandingProofCache? landingCache = null,
        CancellationToken cancellationToken = default) =>
        CollectSubjects(modules, modulePaths, limitToModules, landingCache, claimFilter: null, cancellationToken);

    internal static IReadOnlyList<ModuleVcSubject> CollectSubjects(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        IReadOnlySet<string>? limitToModules,
        LandingProofCache? landingCache,
        IReadOnlySet<ModuleVcClaim>? claimFilter,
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
        // Build the first-wins module-name lookup ONCE and reuse it across every
        // per-module rewrite, instead of letting RewriteModule rebuild it each
        // call. Same semantics RewriteModule builds internally.
        var moduleLookup = UfcsRewriter.BuildModuleLookup(modules);
        // Once per project, not once per module: this is a WHOLE-PROJECT
        // inference, and running it per rewrite is quadratic in the module
        // count.
        var calleeEmits = UfcsRewriter.BuildCalleeEmits(modules);
        for (int i = 0; i < modules.Count; i++)
        {
            // Enumeration runs under the driver lock, so observe cancellation
            // between modules — a superseded background cycle bails here instead
            // of building every module's analysis before the discharge loop can
            // see the token.
            cancellationToken.ThrowIfCancellationRequested();
            // Skip enumeration for modules outside the requested subset. The
            // analysis below is still built over the full `modules` set, so an
            // imported alias field on an enumerated module resolves correctly;
            // only the synthesis/discharge cost is narrowed to the subset.
            if (limitToModules is not null && !limitToModules.Contains(modules[i].Name))
                continue;
            // Rewrite WITH the full module set so imported variant patterns are
            // owner-qualified (`Union.Variants.Variant`) — without cross-module
            // context an imported `Bumped` pattern stays bare, hits the poisoned
            // bare-name payload index, and a nested `table(payload)` Refuses
            // instead of typing against the importing union's field.
            var module = UfcsRewriter.RewriteModule(
                modules[i], allModules: modules, moduleLookup: moduleLookup, calleeEmits: calleeEmits);
            var sourceFile = modulePaths[i];
            // Full module set for cross-module context: a field whose declared
            // type is an alias imported from a sibling module must resolve to
            // its base sort, or the check-satisfiability / match-exhaustiveness
            // encoders fall back to an uninterpreted sort and refuse.
            var analysis = ModuleAnalysis.Build(module, modules);

            // Order preserved from the original per-module Run so composed
            // output stays byte-identical: check-sat, rejection, match,
            // invariant, then decision tables (#394).
            if (Wants(ModuleVcClaim.CheckSatisfiability))
                subjects.AddRange(CheckSatisfiabilityGenerator.CollectSubjects(module, sourceFile, analysis));
            if (Wants(ModuleVcClaim.RejectionCompleteness))
                subjects.AddRange(RejectionCompletenessGenerator.CollectSubjects(module, sourceFile, analysis));
            if (Wants(ModuleVcClaim.MatchExhaustivenessUnderGuards))
                subjects.AddRange(MatchExhaustivenessGenerator.CollectSubjects(module, sourceFile, analysis));
            if (Wants(ModuleVcClaim.InvariantPreservation))
                subjects.AddRange(InvariantPreservationGenerator.CollectSubjects(module, sourceFile, analysis));
            if (Wants(ModuleVcClaim.DecisionTableCoverage) || Wants(ModuleVcClaim.DecisionTableReachability))
                subjects.AddRange(DecisionTableGenerator.CollectSubjects(module, sourceFile, analysis));
            if (Wants(ModuleVcClaim.TransitionArrowReachability) || Wants(ModuleVcClaim.TransitionFallthrough))
                subjects.AddRange(TransitionChainGenerator.CollectSubjects(module, sourceFile, analysis));
            // The landing proof gate (#751): last, so the families before it
            // keep their order.
            if (Wants(ModuleVcClaim.AliasLanding))
                subjects.AddRange(LandingProofGenerator.CollectSubjects(module, sourceFile, analysis, landingCache));
        }
        return subjects;
    }

    /// <summary>
    /// Discharge the given (already-filtered) <paramref name="subjects"/>,
    /// producing one <see cref="VerificationResult"/> per subject plus any
    /// encoder-failure diagnostics. This is the moved SMT logic — each
    /// subject's <see cref="ModuleVcSubject.Discharge"/> closure runs the
    /// claim family's original discharge verbatim.
    /// </summary>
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

        // Per-subject diagnostic lists merge in subject order after the
        // bounded loop, so encoder-failure diagnostics stay slot-ordered
        // even when discharges overlap. See ModuleVcParallelTests.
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

    /// <summary>
    /// Build the standard <c>TRULIC8001</c> diagnostic for an encoder
    /// exception. Every claim-family generator routes through this so the
    /// message format stays uniform.
    /// </summary>
    internal static Diagnostic EncoderInternalDiagnostic(
        string claim, string subject, string detail, SourceLocation location)
        => new(
            DiagnosticCodes.EncoderInternalFailure,
            $"Encoder failure while discharging {claim} VC for `{subject}`: {detail}",
            DiagnosticSeverity.Warning,
            location);

    /// <summary>
    /// Why a claim-family discharge refused, from the exception that stopped
    /// it. An <see cref="EncoderRefusalException"/> is a deliberate decline the
    /// encoder cannot express — an equality position's declared semantics
    /// (#367), an operand it cannot state, a tier boundary; everything else the
    /// encoder could not translate keeps the widenable operator refusal. Both are <c>Refused</c> — this only decides
    /// which reason the row carries, so the outcome names its own cause.
    /// <para>
    /// An ordering the tier cannot state is the widenable case, not the equality
    /// one, and it is tested FIRST because it derives from the equality refusal
    /// (#908). A <c>check</c> clause ordering two <c>String</c> fields threw an
    /// untranslatable-construct exception before that refusal existed, so it
    /// already reported <c>RefusedOperator</c> here; routing it through the
    /// equality reason would move a claim-family row that never asked about
    /// equality.
    /// </para>
    /// </summary>
    internal static VerificationFailureReason RefusalReasonFor(EncoderUnknownException ex)
        => ex switch
        {
            EncoderRefusalException refusal => refusal.Reason,
            _ => VerificationFailureReason.RefusedOperator,
        };
}
