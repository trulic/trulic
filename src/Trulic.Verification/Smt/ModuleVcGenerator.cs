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
///   <item>guarded <c>match</c> expression with no wildcard (match exhaustiveness under guards).</item>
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
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(modulePaths);
        if (modules.Count != modulePaths.Count)
        {
            throw new ArgumentException(
                "modules and modulePaths must have identical length.", nameof(modulePaths));
        }

        // Empty index keeps the per-claim Run signatures uniform — they
        // each receive a real dictionary they can read from once their
        // discharge path is wired (the proofs-as-axioms slice).
        verifiedProofs ??= EmptyVerifiedProofs;

        var results = new List<VerificationResult>();
        var diagnostics = new List<Diagnostic>();

        for (int i = 0; i < modules.Count; i++)
        {
            // Observe cancellation between modules so a superseded background
            // cycle stops synthesising/discharging VCs and releases the driver
            // lock instead of blocking the next edit for the whole batch.
            cancellationToken.ThrowIfCancellationRequested();
            // Skip generation for modules outside the requested subset. The
            // analysis below is still built over the full `modules` set, so an
            // imported alias field on a generated module resolves correctly;
            // only the synthesis/discharge cost is narrowed to the subset.
            if (limitToModules is not null && !limitToModules.Contains(modules[i].Name))
                continue;
            var module = UfcsRewriter.RewriteModule(modules[i]);
            var sourceFile = modulePaths[i];
            // Full module set for cross-module context: a field whose declared
            // type is an alias imported from a sibling module must resolve to
            // its base sort, or the check-satisfiability / match-exhaustiveness
            // encoders fall back to an uninterpreted sort and refuse.
            var analysis = ModuleAnalysis.Build(module, modules);

            CheckSatisfiabilityGenerator.Run(module, sourceFile, analysis, verifiedProofs, results, diagnostics);
            RejectionCompletenessGenerator.Run(module, sourceFile, analysis, verifiedProofs, results, diagnostics, witnessedVariants);
            MatchExhaustivenessGenerator.Run(module, sourceFile, analysis, verifiedProofs, results, diagnostics);
            InvariantPreservationGenerator.Run(module, sourceFile, analysis, verifiedProofs, results, diagnostics);
        }

        return new Output(results, diagnostics);
    }

    private static readonly IReadOnlyDictionary<string, VerificationResult> EmptyVerifiedProofs
        = new Dictionary<string, VerificationResult>(0);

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
}
