using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

using Trulic.Verification.VerificationPolicy;

namespace Trulic.Verification;

/// <summary>
/// Builds the <c>claim → status</c> map the documentation emitters consume
/// (#407) from a verification run's result rows. Lives in
/// <c>Trulic.Verification</c> so both the CLI (<c>trulic compile</c>) and the
/// doc-freshness tests share one implementation rather than each re-deriving
/// the claim-to-row matching.
///
/// <para>Proof and conjecture rows carry the block's own location, so they key
/// directly; verify rows are per-assertion, so a verify block's badge is the
/// worst outcome across its assertions
/// (<c>failed &gt; unverified &gt; refused &gt; verified</c>). Keys are computed
/// with the same <see cref="DocVerificationStatus.KeyFor"/> the emitters use.
/// Module-VC rows (<see cref="ModuleVcClaim"/> other than <c>None</c>) are not
/// verify/proof/conjecture claims and are excluded.</para>
///
/// <para><see cref="Build"/> keys every claim owner the verification driver
/// files rows for, which since #787 includes the shape / entity / projection
/// that owns a <c>transitions</c> or projection <c>verify</c> block. The doc
/// emitters read only the function-owned keys today, so those extra entries
/// change no rendered page — they are there for a consumer that renders a
/// badge beside a transition.</para>
/// </summary>
public static class DocClaimStatusMap
{
    public static IReadOnlyDictionary<string, string> Build(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<VerificationResult> results,
        IReadOnlyList<SkippedClaim>? skipped = null)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(results);

        var map = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var claim in skipped ?? [])
        {
            var kind = claim.Kind == Trulic.Runtime.Verification.ClaimKind.Proof
                ? DocVerificationStatus.Proof
                : DocVerificationStatus.Conjecture;
            map[DocVerificationStatus.KeyFor(claim.TargetFunction, kind, claim.Line, claim.Column)] =
                DocVerificationStatus.Skipped;
        }

        foreach (var claim in EnumerateClaims(modules, results))
        {
            if (claim.State is not { } state) continue;
            map[DocVerificationStatus.KeyFor(claim.Target, claim.Kind, claim.Line, claim.Column)] =
                StatusString(state);
        }

        foreach (var result in results.Where(r =>
                     IsKind(r, DocVerificationStatus.Proof)
                     && ProofEvidenceFormatter.HasReportableEvidence(r.ProofEvidence)))
        {
            map[DocVerificationStatus.EvidenceKeyFor(
                result.TargetFunction,
                DocVerificationStatus.Proof,
                result.Line,
                result.Column)] = result.Message ?? "unsat-core assumption evidence is available";
        }

        return map;
    }

    /// <summary>
    /// Folds the same claims one altitude up: <c>module name → badge</c>, the
    /// worst outcome across every claim the module declares, by the dogfooded
    /// <c>WorstOf</c> precedence a verify block already uses across its
    /// assertions (#787).
    /// <para>
    /// Three states, because two of them are not the same fact. A module
    /// that declares no claim is <b>absent</b>. A module that declares one
    /// and got no outcome for any of them maps to <c>null</c> — verification
    /// did not answer, which is not "nothing was claimed". Only a module with
    /// at least one outcome carries a badge.
    /// <see cref="DocumentationMarkdownEmitter.EmitIndex"/> spells all three
    /// and owns the #407 rule that keeps them apart.
    /// </para>
    /// <para>
    /// The fold is total over the declared claims, so a badge never says more
    /// than the run established. A module carrying an answered claim AND an
    /// unanswered one folds the missing outcome in as
    /// <see cref="VerificationState.Unverified"/>, the only state in the
    /// four-state model that does not overstate an unanswered claim, so it
    /// cannot read <c>verified</c> while a
    /// <see cref="VerificationState.Failed"/> still outranks it.
    /// </para>
    /// </summary>
    public static IReadOnlyDictionary<string, string?> BuildModuleRollup(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyList<VerificationResult> results)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(results);

        // The fold is TOTAL over the claims a module declares. A module
        // reaches the map as soon as it declares one, and every declared
        // claim contributes — an unanswered claim included. Folding only the
        // answered subset and presenting the result as a statement about the
        // whole module is how a badge outruns its evidence.
        var answered = new Dictionary<string, VerificationState?>(StringComparer.Ordinal);
        var unanswered = new HashSet<string>(StringComparer.Ordinal);

        foreach (var claim in EnumerateClaims(modules, results))
        {
            if (!answered.ContainsKey(claim.Module))
                answered[claim.Module] = null;

            if (claim.State is { } state)
                answered[claim.Module] = answered[claim.Module] is { } s ? Worse(s, state) : state;
            else
                unanswered.Add(claim.Module);
        }

        return answered.ToDictionary(
            e => e.Key,
            e => e.Value is { } v
                // Unverified is the only one of the four states that does not
                // overstate here, and a Failed still outranks it. ADR-0002
                // lists three runner-level causes for it; a claim the runner
                // never received is a fourth, and widening that row is the
                // owner's call rather than this fold's.
                ? StatusString(unanswered.Contains(e.Key) ? Worse(v, VerificationState.Unverified) : v)
                : null,
            StringComparer.Ordinal);
    }

    /// <summary>
    /// One entry per <c>verify</c> / <c>proof</c> / <c>conjecture</c> block
    /// the module DECLARES, carrying that block's folded outcome, or
    /// <c>null</c> when no result row matched it. Both maps above read this,
    /// so the claim-to-row matching has exactly one implementation.
    /// <para>
    /// Declaring and matching are reported separately on purpose. A run whose
    /// verification could not produce rows at all — an emit failure, say —
    /// leaves every block unmatched, and a walk that yielded nothing there
    /// would let the index state that the module claims nothing.
    /// </para>
    /// <para>
    /// The owners are the ones <c>IncrementalDriver.BuildEntries</c> emits
    /// rows for: a function, and the shape / entity / projection that a
    /// <c>transitions</c> or projection <c>verify</c> block hangs off, whose
    /// rows carry <c>TargetFunction = Module.Decl</c>. Reading functions
    /// alone drops those rows, and the module rollup then reports a module
    /// whose transition verification failed as "verified".
    /// </para>
    /// </summary>
    private static IEnumerable<Claim> EnumerateClaims(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyList<VerificationResult> results)
    {
        var byTarget = results
            .Where(r => r.Claim == ModuleVcClaim.None)
            .ToLookup(r => r.TargetFunction, StringComparer.Ordinal);

        foreach (var module in modules)
        {
            foreach (var decl in module.Declarations)
            {
                switch (decl)
                {
                    case FunctionDecl f:
                        foreach (var claim in FunctionClaims(module, byTarget, f))
                            yield return claim;
                        break;

                    case TypeAliasDecl alias:
                        foreach (var claim in VerifyClaims(
                            module, byTarget, alias.Name, alias.VerifyBlocks))
                            yield return claim;
                        break;

                    case ShapeDecl s when s.Transitions is { } st:
                        foreach (var claim in VerifyClaims(module, byTarget, s.Name, st.VerifyBlocks))
                            yield return claim;
                        break;

                    case EntityDecl e when e.Transitions is { } et:
                        foreach (var claim in VerifyClaims(module, byTarget, e.Name, et.VerifyBlocks))
                            yield return claim;
                        break;

                    case ProjectionDecl p:
                        foreach (var claim in VerifyClaims(module, byTarget, p.Name, p.VerifyBlocks))
                            yield return claim;
                        break;
                }
            }
        }
    }

    private static IEnumerable<Claim> FunctionClaims(
        ModuleDecl module, ILookup<string, VerificationResult> byTarget, FunctionDecl f)
    {
        var target = module.Name + "." + f.Name;
        var rows = byTarget[target].ToList();

        foreach (var p in f.ProofBlocks)
            yield return new Claim(module.Name, target, DocVerificationStatus.Proof, p.Location.Line, p.Location.Column,
                Fold(rows.Where(r => IsKind(r, DocVerificationStatus.Proof) && At(r, p.Location))));

        foreach (var c in f.ConjectureBlocks)
            yield return new Claim(module.Name, target, DocVerificationStatus.Conjecture, c.Location.Line, c.Location.Column,
                Fold(rows.Where(r => IsKind(r, DocVerificationStatus.Conjecture) && At(r, c.Location))));

        foreach (var claim in VerifyClaimsFrom(module, rows, target, f.VerifyBlocks))
            yield return claim;
    }

    private static IEnumerable<Claim> VerifyClaims(
        ModuleDecl module, ILookup<string, VerificationResult> byTarget,
        string declName, IReadOnlyList<VerifyBlock> blocks)
    {
        if (blocks.Count == 0) yield break;

        var target = module.Name + "." + declName;
        foreach (var claim in VerifyClaimsFrom(module, byTarget[target].ToList(), target, blocks))
            yield return claim;
    }

    private static IEnumerable<Claim> VerifyClaimsFrom(
        ModuleDecl module, List<VerificationResult> rows, string target,
        IReadOnlyList<VerifyBlock> blocks)
    {
        foreach (var v in blocks)
        {
            var lines = v.Assertions.Select(a => (a.Location.Line, a.Location.Column)).ToHashSet();
            yield return new Claim(module.Name, target, DocVerificationStatus.Verify, v.Location.Line, v.Location.Column,
                Fold(rows.Where(r => IsKind(r, DocVerificationStatus.Verify) && lines.Contains((r.Line, r.Column)))));
        }
    }

    private readonly record struct Claim(
        string Module, string Target, string Kind, int Line, int Column, VerificationState? State);

    private static bool IsKind(VerificationResult r, string kind)
    {
        var name = r.EntryName;
        if (name.StartsWith("proof_", StringComparison.Ordinal)) return kind == DocVerificationStatus.Proof;
        if (name.StartsWith("conjecture_", StringComparison.Ordinal)) return kind == DocVerificationStatus.Conjecture;
        return kind == DocVerificationStatus.Verify;
    }

    private static bool At(VerificationResult r, SourceLocation loc) =>
        r.Line == loc.Line && r.Column == loc.Column;

    /// <summary>
    /// Folds a claim block's matching rows into one outcome, or <c>null</c>
    /// when nothing matched — an unmatched block has no status to report and
    /// must not be given one.
    /// </summary>
    private static VerificationState? Fold(IEnumerable<VerificationResult> matches)
    {
        VerificationState? worst = null;
        foreach (var r in matches)
            worst = worst is null ? r.State : Worse(worst.Value, r.State);
        return worst;
    }

    // Precedence for folding a verify block's per-assertion outcomes into one
    // badge (failed > unverified > refused > verified) and the badge strings
    // both live in VerificationPolicy.trulic (WorstOf / DocBadge).
    private static VerificationState Worse(VerificationState a, VerificationState b) =>
        VerificationStatePolicy.FromPolicy(a.ToPolicy().WorstOf(b.ToPolicy()));

    private static string StatusString(VerificationState s) =>
        s.ToPolicy().DocBadge();
}
