using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;

using Trulic.Verification.VerificationPolicy;
using PolicyBadge = Trulic.Verification.VerificationPolicy.ClaimBadge;

namespace Trulic.Verification;

/// <summary>
/// Builds the typed <c>claim → result</c> map the doc model reads
/// (#407, #1392) from a verification run's result rows. Lives in
/// <c>Trulic.Verification</c> so both the CLI (<c>trulic compile</c>) and the
/// doc-freshness tests share one implementation rather than each re-deriving
/// the claim-to-row matching.
///
/// <para>Forall rows carry the block's own location, so they key
/// directly, and their result is proven when Z3 proved the claim and
/// sampled, with its N cases, when Z3 refused and the sampler held
/// (#922); verify rows are per-assertion, so a verify block's result is the
/// worst outcome across its assertions
/// (<c>failed &gt; unverified &gt; refused &gt; verified</c>). Keys are computed
/// with the same <see cref="DocVerificationStatus.KeyFor"/> the model builder uses.
/// Module-VC rows (<see cref="ModuleVcClaim"/> other than <c>None</c>) are not
/// function, alias or transition claims and are excluded, save
/// one entry: a refused <see cref="ModuleVcClaim.TransitionArrowReachability"/>
/// row lists its arrow, keyed under <see cref="DocVerificationStatus.Arrow"/>,
/// in <see cref="DocClaimRun.UncertifiedArrows"/>, which the coverage matrix
/// reads (#744). It reaches no badge and no module rollup.</para>
///
/// <para><see cref="Build"/> keys every claim owner the verification driver
/// files rows for, which since #787 includes the shape / entity / union
/// that owns a <c>transitions</c> <c>verify</c> block. The doc
/// emitters read only the function-owned keys today, so those extra entries
/// change no rendered page — they are there for a consumer that renders a
/// badge beside a transition.</para>
/// </summary>
public static class DocClaimStatusMap
{
    public static DocClaimRun Build(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<VerificationResult> results,
        IReadOnlyList<SkippedClaim>? skipped = null)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(results);

        var map = new Dictionary<string, ClaimResult>(StringComparer.Ordinal);

        foreach (var claim in skipped ?? [])
        {
            map[DocVerificationStatus.KeyFor(claim.TargetFunction, DocVerificationStatus.Forall, claim.Line, claim.Column)] =
                new ClaimResult.Skipped();
        }

        // The assumption evidence of a forall row Z3 proved, which only a
        // verified row carries (#1049).
        var evidence = results
            .Where(r => IsKind(r, DocVerificationStatus.Forall) && ProofEvidenceFormatter.HasReportableEvidence(r.ProofEvidence))
            .GroupBy(r => DocVerificationStatus.KeyFor(r.TargetFunction, DocVerificationStatus.Forall, r.Line, r.Column), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last().Message ?? "unsat-core assumption evidence is available", StringComparer.Ordinal);

        foreach (var claim in EnumerateClaims(modules, results))
        {
            if (claim.State is not { } state) continue;
            var key = DocVerificationStatus.KeyFor(claim.Target, claim.Kind, claim.Line, claim.Column);
            map[key] = claim.Kind == DocVerificationStatus.Forall
                ? Result(state.ToPolicy().ForallDocBadge(claim.SampledCases is not null), claim.SampledCases,
                    evidence.GetValueOrDefault(key))
                : Result(state.ToPolicy().DocBadge(), cases: null, assumptions: null);
        }

        // A guarded arrow's reachability row the solver refused (#744): the
        // coverage matrix marks the cells of its chain uncertified. An
        // answered row adds nothing, and no module-VC row is a claim badge.
        var uncertified = results
            .Where(r => r.Claim == ModuleVcClaim.TransitionArrowReachability && r.State == VerificationState.Refused)
            .Select(r => DocVerificationStatus.KeyFor(r.TargetFunction, DocVerificationStatus.Arrow, r.Line, r.Column))
            .ToHashSet(StringComparer.Ordinal);

        return new DocClaimRun(map, uncertified);
    }

    /// <summary>
    /// The doc model's result for a badge of the policy: a sampled badge
    /// carries its case count, a proven one its assumption evidence. The
    /// policy decides the badge; this translates the vocabulary.
    /// </summary>
    internal static ClaimResult Result(PolicyBadge badge, int? cases, string? assumptions) => badge switch
    {
        PolicyBadge.Variants.Verified => new ClaimResult.Verified(),
        PolicyBadge.Variants.Proven => new ClaimResult.Proven(assumptions),
        PolicyBadge.Variants.Sampled => new ClaimResult.Sampled(
            cases ?? throw new ArgumentNullException(nameof(cases), "a sampled badge has a case count")),
        PolicyBadge.Variants.Refused => new ClaimResult.Refused(),
        PolicyBadge.Variants.Unverified => new ClaimResult.Unverified(),
        PolicyBadge.Variants.Failed => new ClaimResult.Failed(),
        _ => throw new ArgumentOutOfRangeException(nameof(badge), badge, "unmapped policy badge"),
    };

    /// <summary>The module badge of a verify block's policy badge; a forall
    /// badge folds into the module as the state it came from.</summary>
    internal static DocModuleBadge ModuleBadge(PolicyBadge badge) => badge switch
    {
        PolicyBadge.Variants.Verified => DocModuleBadge.Verified,
        PolicyBadge.Variants.Refused => DocModuleBadge.Refused,
        PolicyBadge.Variants.Unverified => DocModuleBadge.Unverified,
        PolicyBadge.Variants.Failed => DocModuleBadge.Failed,
        _ => throw new ArgumentOutOfRangeException(nameof(badge), badge, "not a module badge"),
    };

    /// <summary>
    /// Folds the same claims one altitude up: <c>module name → badge</c>, the
    /// worst outcome across every claim the module declares, by the dogfooded
    /// <c>WorstOf</c> precedence a verify block already uses across its
    /// assertions (#787).
    /// <para>
    /// Three states, because two of them are not the same fact. A module
    /// that declares no claim is <b>absent</b>. A module that declares one
    /// and got no outcome for any of them maps to
    /// <see cref="DocModuleBadge.NoResult"/> — verification did not answer,
    /// which is not "nothing was claimed". Only a module with at least one
    /// outcome carries the badge of an outcome. The doc model reads a module
    /// the map leaves out as <see cref="DocModuleBadge.NoClaims"/>.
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
    public static IReadOnlyDictionary<string, DocModuleBadge> BuildModuleRollup(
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
                ? ModuleBadge((unanswered.Contains(e.Key) ? Worse(v, VerificationState.Unverified) : v).ToPolicy().DocBadge())
                : DocModuleBadge.NoResult,
            StringComparer.Ordinal);
    }

    /// <summary>
    /// One entry per <c>verify</c> block, with or without <c>forall</c>,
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
    /// rows for: a function, and the shape / entity / union that a
    /// <c>transitions</c> <c>verify</c> block hangs off, whose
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
                        var aliasTarget = Trulic.Compiler.Analysis.CheckOwners.CheckTarget(module.Name, alias.Name);
                        foreach (var claim in VerifyClaimsFrom(
                            module, byTarget[aliasTarget].ToList(), aliasTarget, alias.VerifyBlocks))
                            yield return claim;
                        break;

                    case ShapeDecl s when s.Transitions is { } st:
                        foreach (var claim in VerifyClaims(module, byTarget, s.Name, st.VerifyBlocks))
                            yield return claim;
                        foreach (var claim in ForallClaims(module, byTarget, s.Name, st.ForallBlocks))
                            yield return claim;
                        break;

                    case EntityDecl e when e.Transitions is { } et:
                        foreach (var claim in VerifyClaims(module, byTarget, e.Name, et.VerifyBlocks))
                            yield return claim;
                        foreach (var claim in ForallClaims(module, byTarget, e.Name, et.ForallBlocks))
                            yield return claim;
                        break;

                    case UnionDecl u when u.Transitions is { } ut:
                        foreach (var claim in VerifyClaims(module, byTarget, u.Name, ut.VerifyBlocks))
                            yield return claim;
                        foreach (var claim in ForallClaims(module, byTarget, u.Name, ut.ForallBlocks))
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

        foreach (var claim in ForallClaimsFrom(module, rows, target, f.ForallBlocks))
            yield return claim;

        foreach (var claim in VerifyClaimsFrom(module, rows, target, f.VerifyBlocks))
            yield return claim;
    }

    /// <summary>A transitions block's claims (#744), filed under the host as
    /// its verify rows are.</summary>
    private static IEnumerable<Claim> ForallClaims(
        ModuleDecl module, ILookup<string, VerificationResult> byTarget,
        string declName, IReadOnlyList<ForallBlock> blocks)
    {
        if (blocks.Count == 0) yield break;

        var target = module.Name + "." + declName;
        foreach (var claim in ForallClaimsFrom(module, byTarget[target].ToList(), target, blocks))
            yield return claim;
    }

    private static IEnumerable<Claim> ForallClaimsFrom(
        ModuleDecl module, List<VerificationResult> rows, string target, IReadOnlyList<ForallBlock> blocks)
    {
        foreach (var b in blocks)
        {
            var matches = rows.Where(r => IsKind(r, DocVerificationStatus.Forall) && At(r, b.Location)).ToList();
            var state = Fold(matches);
            // A forall block files one row. Its sample count is the badge's N
            // only when that row is the sampler's Verified answer.
            var sampled = state == VerificationState.Verified
                ? matches.Select(r => r.SampledCases).FirstOrDefault(n => n is not null)
                : null;
            yield return new Claim(module.Name, target, DocVerificationStatus.Forall, b.Location.Line, b.Location.Column,
                state, sampled);
        }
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
        string Module, string Target, string Kind, int Line, int Column, VerificationState? State,
        int? SampledCases = null);

    private static bool IsKind(VerificationResult r, string kind)
    {
        var name = r.EntryName;
        if (name.StartsWith("forall_", StringComparison.Ordinal)) return kind == DocVerificationStatus.Forall;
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
    // badge (failed > unverified > refused > verified) and the badges both
    // live in VerificationPolicy.trulic (WorstOf / DocBadge / ForallDocBadge).
    private static VerificationState Worse(VerificationState a, VerificationState b) =>
        VerificationStatePolicy.FromPolicy(a.ToPolicy().WorstOf(b.ToPolicy()));

    /// <summary>The result a forall claim's outcome shows in the docs:
    /// proven, sampled with its case count, failed, unverified or refused.
    /// The hover's status line counts the same results.</summary>
    public static ClaimResult ForallResult(VerificationState state, int? sampledCases) =>
        Result(state.ToPolicy().ForallDocBadge(sampledCases is not null), sampledCases, assumptions: null);
}
