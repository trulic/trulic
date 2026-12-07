using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;

using Trulic.Verification.VerificationPolicy;
using PolicyBadge = Trulic.Verification.VerificationPolicy.ClaimBadge;

namespace Trulic.Verification;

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

        var uncertified = results
            .Where(r => r.Claim == ModuleVcClaim.TransitionArrowReachability && r.State == VerificationState.Refused)
            .Select(r => DocVerificationStatus.KeyFor(r.TargetFunction, DocVerificationStatus.Arrow, r.Line, r.Column))
            .ToHashSet(StringComparer.Ordinal);

        return new DocClaimRun(map, uncertified);
    }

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

    internal static DocModuleBadge ModuleBadge(PolicyBadge badge) => badge switch
    {
        PolicyBadge.Variants.Verified => DocModuleBadge.Verified,
        PolicyBadge.Variants.Refused => DocModuleBadge.Refused,
        PolicyBadge.Variants.Unverified => DocModuleBadge.Unverified,
        PolicyBadge.Variants.Failed => DocModuleBadge.Failed,
        _ => throw new ArgumentOutOfRangeException(nameof(badge), badge, "not a module badge"),
    };

    public static IReadOnlyDictionary<string, DocModuleBadge> BuildModuleRollup(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyList<VerificationResult> results)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(results);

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
                ? ModuleBadge((unanswered.Contains(e.Key) ? Worse(v, VerificationState.Unverified) : v).ToPolicy().DocBadge())
                : DocModuleBadge.NoResult,
            StringComparer.Ordinal);
    }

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

    private static VerificationState? Fold(IEnumerable<VerificationResult> matches)
    {
        VerificationState? worst = null;
        foreach (var r in matches)
            worst = worst is null ? r.State : Worse(worst.Value, r.State);
        return worst;
    }

    private static VerificationState Worse(VerificationState a, VerificationState b) =>
        VerificationStatePolicy.FromPolicy(a.ToPolicy().WorstOf(b.ToPolicy()));

    public static ClaimResult ForallResult(VerificationState state, int? sampledCases) =>
        Result(state.ToPolicy().ForallDocBadge(sampledCases is not null), sampledCases, assumptions: null);
}
