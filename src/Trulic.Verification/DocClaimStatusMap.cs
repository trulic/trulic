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
/// <c>Trulic.Verification</c> so both the CLI (<c>compile docs</c>) and the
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
/// </summary>
public static class DocClaimStatusMap
{
    public static IReadOnlyDictionary<string, string> Build(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyList<VerificationResult> results)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(results);

        var map = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var claim in EnumerateClaims(modules, results))
        {
            map[DocVerificationStatus.KeyFor(claim.Target, claim.Kind, claim.Line, claim.Column)] =
                StatusString(claim.State);
        }

        return map;
    }

    /// <summary>
    /// Folds the same claims one altitude up: <c>module name → badge</c>, the
    /// worst outcome across every claim the module declares, by the dogfooded
    /// <c>WorstOf</c> precedence a verify block already uses across its
    /// assertions (#787).
    /// <para>
    /// A module with no claims is <b>absent</b> rather than badged: the
    /// caller renders that as "no claims", which the #407 rule on
    /// <see cref="DocumentationMarkdownEmitter.EmitIndex"/> keeps distinct
    /// from all four outcomes.
    /// </para>
    /// </summary>
    public static IReadOnlyDictionary<string, string> BuildModuleRollup(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyList<VerificationResult> results)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(results);

        var worstByModule = new Dictionary<string, VerificationState>(StringComparer.Ordinal);

        foreach (var claim in EnumerateClaims(modules, results))
        {
            worstByModule[claim.Module] = worstByModule.TryGetValue(claim.Module, out var seen)
                ? Worse(seen, claim.State)
                : claim.State;
        }

        return worstByModule.ToDictionary(e => e.Key, e => StatusString(e.Value), StringComparer.Ordinal);
    }

    /// <summary>
    /// One entry per <c>verify</c> / <c>proof</c> / <c>conjecture</c> block
    /// that at least one result row matched, carrying that block's folded
    /// outcome. Both maps above read this, so the claim-to-row matching has
    /// exactly one implementation.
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
        if (rows.Count == 0) yield break;

        foreach (var p in f.ProofBlocks)
            if (Fold(rows.Where(r => IsKind(r, DocVerificationStatus.Proof) && At(r, p.Location))) is { } state)
                yield return new Claim(module.Name, target, DocVerificationStatus.Proof, p.Location.Line, p.Location.Column, state);

        foreach (var c in f.ConjectureBlocks)
            if (Fold(rows.Where(r => IsKind(r, DocVerificationStatus.Conjecture) && At(r, c.Location))) is { } state)
                yield return new Claim(module.Name, target, DocVerificationStatus.Conjecture, c.Location.Line, c.Location.Column, state);

        foreach (var claim in VerifyClaimsFrom(module, rows, target, f.VerifyBlocks))
            yield return claim;
    }

    private static IEnumerable<Claim> VerifyClaims(
        ModuleDecl module, ILookup<string, VerificationResult> byTarget,
        string declName, IReadOnlyList<VerifyBlock> blocks)
    {
        if (blocks.Count == 0) yield break;

        var target = module.Name + "." + declName;
        var rows = byTarget[target].ToList();
        if (rows.Count == 0) yield break;

        foreach (var claim in VerifyClaimsFrom(module, rows, target, blocks))
            yield return claim;
    }

    private static IEnumerable<Claim> VerifyClaimsFrom(
        ModuleDecl module, List<VerificationResult> rows, string target,
        IReadOnlyList<VerifyBlock> blocks)
    {
        foreach (var v in blocks)
        {
            var lines = v.Assertions.Select(a => (a.Location.Line, a.Location.Column)).ToHashSet();
            if (Fold(rows.Where(r => IsKind(r, DocVerificationStatus.Verify) && lines.Contains((r.Line, r.Column)))) is { } state)
                yield return new Claim(module.Name, target, DocVerificationStatus.Verify, v.Location.Line, v.Location.Column, state);
        }
    }

    private readonly record struct Claim(
        string Module, string Target, string Kind, int Line, int Column, VerificationState State);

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
