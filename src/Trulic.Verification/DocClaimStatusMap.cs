using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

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

        var byTarget = results
            .Where(r => r.Claim == ModuleVcClaim.None)
            .ToLookup(r => r.TargetFunction, StringComparer.Ordinal);

        var map = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var module in modules)
        {
            foreach (var f in module.Declarations.OfType<FunctionDecl>())
            {
                var target = module.Name + "." + f.Name;
                var rows = byTarget[target].ToList();
                if (rows.Count == 0) continue;

                foreach (var p in f.ProofBlocks)
                    Record(map, target, DocVerificationStatus.Proof, p.Location,
                        rows.Where(r => IsKind(r, DocVerificationStatus.Proof) && At(r, p.Location)));
                foreach (var c in f.ConjectureBlocks)
                    Record(map, target, DocVerificationStatus.Conjecture, c.Location,
                        rows.Where(r => IsKind(r, DocVerificationStatus.Conjecture) && At(r, c.Location)));

                foreach (var v in f.VerifyBlocks)
                {
                    var lines = v.Assertions.Select(a => (a.Location.Line, a.Location.Column)).ToHashSet();
                    Record(map, target, DocVerificationStatus.Verify, v.Location,
                        rows.Where(r => IsKind(r, DocVerificationStatus.Verify)
                            && lines.Contains((r.Line, r.Column))));
                }
            }
        }

        return map;
    }

    private static bool IsKind(VerificationResult r, string kind)
    {
        var name = r.EntryName;
        if (name.StartsWith("proof_", StringComparison.Ordinal)) return kind == DocVerificationStatus.Proof;
        if (name.StartsWith("conjecture_", StringComparison.Ordinal)) return kind == DocVerificationStatus.Conjecture;
        return kind == DocVerificationStatus.Verify;
    }

    private static bool At(VerificationResult r, SourceLocation loc) =>
        r.Line == loc.Line && r.Column == loc.Column;

    private static void Record(
        Dictionary<string, string> map, string target, string kind, SourceLocation loc,
        IEnumerable<VerificationResult> matches)
    {
        VerificationState? worst = null;
        foreach (var r in matches)
            worst = worst is null ? r.State : Worse(worst.Value, r.State);
        if (worst is null) return;
        map[DocVerificationStatus.KeyFor(target, kind, loc.Line, loc.Column)] = StatusString(worst.Value);
    }

    // Precedence for folding a verify block's per-assertion outcomes into one
    // badge: a single failed assertion makes the block failed, and so on down.
    private static VerificationState Worse(VerificationState a, VerificationState b)
    {
        static int Rank(VerificationState s) => s switch
        {
            VerificationState.Failed => 3,
            VerificationState.Unverified => 2,
            VerificationState.Refused => 1,
            _ => 0,
        };
        return Rank(a) >= Rank(b) ? a : b;
    }

    private static string StatusString(VerificationState s) => s switch
    {
        VerificationState.Verified => "verified",
        VerificationState.Failed => "failed",
        VerificationState.Refused => "refused",
        _ => "unverified",
    };
}
