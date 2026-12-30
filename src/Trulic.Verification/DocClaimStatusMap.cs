using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

using Trulic.Verification.VerificationPolicy;
using CallExit = Trulic.Runtime.Internal.Verification.CallExit;
using PolicyBadge = Trulic.Verification.VerificationPolicy.ClaimBadge;

namespace Trulic.Verification;

public static class DocClaimStatusMap
{
    public static DocClaimRun Build(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<VerificationResult> results,
        IReadOnlyList<SkippedClaim>? skipped = null) =>
        Build(modules, results, skipped, prebound: null);

    internal static DocClaimRun Build(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<VerificationResult> results,
        IReadOnlyList<SkippedClaim>? skipped,
        IReadOnlyList<BoundModule>? prebound)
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

        var bound = HirBinder.ReuseOrBind(modules, prebound);
        foreach (var claim in EnumerateClaims(bound, results))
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

        var rows = new Dictionary<(DocEvidenceReference, int, int), DocRowRun>();
        foreach (var row in results)
        {
            if (row.Claim != ModuleVcClaim.None
                || VerificationStatePolicy.ClaimKindOf(row) != VerificationPolicy.ClaimKind.Verify)
                continue;
            var reference = new DocEvidenceReference(row.TargetFunction, row.EntryName, DocEvidenceReferenceKind.Row);
            var key = (reference, row.Line, row.Column);
            if (!rows.TryAdd(key, Example(row, bound) with
                {
                    Observation = row.Step is { } step ? HistoryObservations.Document(step) : null,
                    FlowTrace = row.FlowTrace,
                    Deliveries = [.. row.Deliveries.Select(d => new DocDelivery(d.Sender, d.Event, d.Recipient, d.Key))],
                }))
                rows[key] = new DocRowRun(new ClaimResult.NoResult(), DocExecution.Unknown, null);
        }
        return new DocClaimRun(map, uncertified, rows);
    }

    internal static ClaimResult RowResult(VerificationState state) => Result(state.ToPolicy().DocBadge(), cases: null, assumptions: null);

    private static DocRowRun Example(VerificationResult row, IReadOnlyList<BoundModule> bound)
    {
        var result = RowResult(row.State);
        return SubjectCall(row, bound) switch
        {
            { Exit: CallExit.Returned } call => new(result, DocExecution.Returned, call.Capabilities.Count == 0 ? call.Result : null),
            { Exit: CallExit.Rejected } => new(result, DocExecution.Rejected, null),
            { Exit: CallExit.Threw } => new(result, DocExecution.Threw, null),
            _ => new(result, DocExecution.Unknown, null),
        };
    }

    internal static bool SubjectRejected(VerificationResult row, IReadOnlyList<BoundModule> bound) => SubjectCall(row, bound)?.Exit == CallExit.Rejected;

    internal static CallRecord? SubjectCall(VerificationResult row, IReadOnlyList<BoundModule>? bound)
    {
        if (row.Subject is not { } span || row.Calls is not { } calls
            || span.From < 0 || span.From >= span.To || span.To > calls.Count)
            return null;
        // A replay can have a root for each fact. The final fact determines its outcome.
        var root = calls[span.From];
        for (var i = span.From + 1; row.FlowTrace is null && i < span.To; i++)
        {
            if (calls[i].Parent >= span.From && calls[i].Parent < i) continue;
            if (calls[i].Parent >= 0 || calls[i].Function != root.Function
                || !root.Function.StartsWith(row.TargetFunction + ".handles:", StringComparison.Ordinal))
                return null;
            root = calls[i];
        }
        // A check returns a Boolean even when the alias conversion rejects.
        if (root.CheckClause is not null || root.Parent >= 0) return null;
        // Transition rows name the host, while the call names the command on that host.
        var matches = root.Function == row.TargetFunction
            || root.Function.StartsWith(row.TargetFunction + ".", StringComparison.Ordinal);
        if (!matches && bound is not null && Coverage.CallerRows.Locate(bound, row) is { } at && at.Row.Query is { } query)
            matches = root.Function == $"{at.Module.Name}.{query}";
        return matches ? root : null;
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
        IReadOnlyList<ParsedModule> modules, IReadOnlyList<VerificationResult> results) =>
        BuildModuleRollup(modules, results, prebound: null);

    internal static IReadOnlyDictionary<string, DocModuleBadge> BuildModuleRollup(
        IReadOnlyList<ParsedModule> modules, IReadOnlyList<VerificationResult> results,
        IReadOnlyList<BoundModule>? prebound)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(results);

        var answered = new Dictionary<string, VerificationState?>(StringComparer.Ordinal);
        var unanswered = new HashSet<string>(StringComparer.Ordinal);

        var bound = HirBinder.ReuseOrBind(modules, prebound);
        foreach (var claim in EnumerateClaims(bound, results))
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
                ? ModuleBadge(v.ToPolicy().FoldWithUnanswered(unanswered.Contains(e.Key)).DocBadge())
                : DocModuleBadge.NoResult,
            StringComparer.Ordinal);
    }

    private static IEnumerable<Claim> EnumerateClaims(
        IReadOnlyList<BoundModule> modules, IReadOnlyList<VerificationResult> results)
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
                    case BoundFunctionDecl f:
                        foreach (var claim in FunctionClaims(module.Name, byTarget, f))
                            yield return claim;
                        break;

                    case BoundTypeAliasDecl alias:
                        var aliasTarget = Trulic.Compiler.Analysis.CheckOwners.CheckTarget(module.Name, alias.Name);
                        foreach (var claim in VerifyClaimsFrom(
                            module.Name, byTarget[aliasTarget].ToList(), aliasTarget, alias.Verify, alias.Name, VerifyEntryNaming.AliasEntryName))
                            yield return claim;
                        break;

                    case BoundRecordDecl r when r.Transitions is { } rt:
                        foreach (var claim in VerifyClaims(module.Name, byTarget, r.Name, rt.Verify))
                            yield return claim;
                        foreach (var claim in ForallClaims(module.Name, byTarget, r.Name, rt.Forall))
                            yield return claim;
                        break;

                    case BoundUnionDecl u when u.Transitions is { } ut:
                        foreach (var claim in VerifyClaims(module.Name, byTarget, u.Name, ut.Verify))
                            yield return claim;
                        foreach (var claim in ForallClaims(module.Name, byTarget, u.Name, ut.Forall))
                            yield return claim;
                        break;
                }
            }
        }
    }

    private static IEnumerable<Claim> FunctionClaims(
        string moduleName, ILookup<string, VerificationResult> byTarget, BoundFunctionDecl f)
    {
        var target = moduleName + "." + f.Name;
        var rows = byTarget[target].ToList();

        foreach (var claim in ForallClaimsFrom(moduleName, rows, target, f.Forall))
            yield return claim;

        foreach (var claim in VerifyClaimsFrom(moduleName, rows, target, f.Verify, f.Name, VerifyEntryNaming.EntryName))
            yield return claim;
    }

    private static IEnumerable<Claim> ForallClaims(
        string moduleName, ILookup<string, VerificationResult> byTarget,
        string declName, ImmutableArray<BoundForall> blocks)
    {
        if (blocks.IsEmpty) yield break;

        var target = moduleName + "." + declName;
        foreach (var claim in ForallClaimsFrom(moduleName, byTarget[target].ToList(), target, blocks))
            yield return claim;
    }

    private static IEnumerable<Claim> ForallClaimsFrom(
        string moduleName, List<VerificationResult> rows, string target, ImmutableArray<BoundForall> blocks)
    {
        foreach (var b in blocks)
        {
            var matches = rows.Where(r => IsKind(r, DocVerificationStatus.Forall) && At(r, b.Location)).ToList();
            var state = Fold(matches);
            var sampled = state == VerificationState.Verified
                ? matches.Select(r => r.SampledCases).FirstOrDefault(n => n is not null)
                : null;
            yield return new Claim(moduleName, target, DocVerificationStatus.Forall, b.Location.Line, b.Location.Column,
                state, sampled);
        }
    }

    private static IEnumerable<Claim> VerifyClaims(
        string moduleName, ILookup<string, VerificationResult> byTarget,
        string declName, ImmutableArray<BoundVerify> blocks)
    {
        if (blocks.IsEmpty) yield break;

        var target = moduleName + "." + declName;
        foreach (var claim in VerifyClaimsFrom(moduleName, byTarget[target].ToList(), target, blocks, declName, VerifyEntryNaming.EntryName))
            yield return claim;
    }

    private static IEnumerable<Claim> VerifyClaimsFrom(
        string moduleName, List<VerificationResult> rows, string target,
        ImmutableArray<BoundVerify> blocks, string owner, Func<string, string, int, int, string> entryName)
    {
        if (blocks.IsEmpty) yield break;
        var entries = rows.Where(r => VerificationStatePolicy.ClaimKindOf(r) == VerificationPolicy.ClaimKind.Verify)
            .ToLookup(r => (r.EntryName, r.Line, r.Column));
        foreach (var block in blocks)
        {
            VerificationState? state = null;
            var missing = false;
            for (var i = 0; i < block.Rows.Length; i++)
            {
                var location = block.Rows[i].Location;
                var entry = entryName(owner, block.Name, i, block.Rows.Length);
                var matches = entries[(entry, location.Line, location.Column)];
                var row = Fold(matches);
                missing |= matches.Count() != 1;
                if (row is { } answered)
                    state = state is null ? answered : Worse(state.Value, answered);
            }
            if (state is { } worst && missing)
                state = VerificationStatePolicy.FromPolicy(worst.ToPolicy().FoldWithUnanswered(true));
            yield return new Claim(moduleName, target, DocVerificationStatus.Verify,
                block.Location.Line, block.Location.Column, state);
        }
    }

    private readonly record struct Claim(
        string Module, string Target, string Kind, int Line, int Column, VerificationState? State,
        int? SampledCases = null);

    private static bool IsKind(VerificationResult r, string kind) =>
        VerificationStatePolicy.IsForall(r)
            ? kind == DocVerificationStatus.Forall
            : kind == DocVerificationStatus.Verify;

    private static bool At(VerificationResult r, SourceLocation loc) =>
        r.Line == loc.Line && r.Column == loc.Column;

    private static VerificationState? Fold(IEnumerable<VerificationResult> matches)
    {
        VerificationState? worst = null;
        foreach (var r in matches)
            worst = worst is null ? r.State : Worse(worst.Value, r.State);
        return worst;
    }

    internal static VerificationState Worse(VerificationState a, VerificationState b) =>
        VerificationStatePolicy.FromPolicy(a.ToPolicy().WorstOf(b.ToPolicy()));

    public static ClaimResult ForallResult(VerificationState state, int? sampledCases) =>
        Result(state.ToPolicy().ForallDocBadge(sampledCases is not null), sampledCases, assumptions: null);
}
