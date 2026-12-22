using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Verification.Mutation;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Naming;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Coverage;

public enum CoverageEvidence
{
    ByExample,

    ByProofOnly,

    SampledOnly,

    UnverifiedOnly,

    Dead,

    None,
}

public sealed record OutcomeCoverage(OutcomeKey Key, CoverageEvidence Evidence)
{
    public bool RequiresEvidence { get; init; } = true;
    public CoverageEvidence ObligationEvidence { get; init; } = Evidence;

    public bool CountsInReport => CoverageEvidencePolicy.CountsInReport(Evidence);

    public bool MeetsObligation => CoverageEvidencePolicy.MeetsObligation(ObligationEvidence);

    public IReadOnlyList<VerificationResult> FailedRows { get; init; } = [];

    public IReadOnlyList<VerificationResult> ThroughCallers { get; init; } = [];
}

public sealed record LineCoverage(int Line, int Hits, int ExampleOutcomes, int TotalOutcomes)
{
    public bool IsBranchLine => TotalOutcomes > 0;

    public int ProofHits { get; init; }

    public int SampledHits { get; init; }

    public int UnverifiedHits { get; init; }

    public CoverageEvidence Evidence { get; init; } = CoverageEvidence.None;

    public IReadOnlyList<OutcomeCoverage> Outcomes { get; init; } = Array.Empty<OutcomeCoverage>();

    public int ReportedOutcomes => Outcomes.Count(o => o.CountsInReport);

    public int ObligedOutcomes => Outcomes.Count(o => o.MeetsObligation);

    public bool CountsInReport => CoverageEvidencePolicy.CountsInReport(Evidence);

    public bool MeetsObligation => CoverageEvidencePolicy.MeetsObligation(Evidence);
}

public sealed record EvidenceMix(int ByExample, int ByProofOnly, int SampledOnly, int UnverifiedOnly, int Dead, int None)
{
    public int ThroughCallers { get; init; }

    public static EvidenceMix Empty { get; } = new(0, 0, 0, 0, 0, 0);

    public int Outcomes => ByExample + ByProofOnly + SampledOnly + UnverifiedOnly + Dead + None;

    public static EvidenceMix Of(IEnumerable<OutcomeCoverage> outcomes)
    {
        ArgumentNullException.ThrowIfNull(outcomes);
        int example = 0, proof = 0, sampled = 0, unverified = 0, dead = 0, none = 0, callers = 0;
        foreach (var outcome in outcomes)
        {
            if (outcome.ThroughCallers.Count > 0) callers++;
            switch (outcome.Evidence)
            {
                case CoverageEvidence.ByExample: example++; break;
                case CoverageEvidence.ByProofOnly: proof++; break;
                case CoverageEvidence.SampledOnly: sampled++; break;
                case CoverageEvidence.UnverifiedOnly: unverified++; break;
                case CoverageEvidence.Dead: dead++; break;
                case CoverageEvidence.None: none++; break;
                default: throw new ArgumentOutOfRangeException(nameof(outcomes), outcome.Evidence, "unclassified evidence kind");
            }
        }
        return new EvidenceMix(example, proof, sampled, unverified, dead, none) { ThroughCallers = callers };
    }

    public EvidenceMix Add(EvidenceMix other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return new EvidenceMix(
            ByExample + other.ByExample, ByProofOnly + other.ByProofOnly,
            SampledOnly + other.SampledOnly, UnverifiedOnly + other.UnverifiedOnly,
            Dead + other.Dead, None + other.None)
        {
            ThroughCallers = ThroughCallers + other.ThroughCallers,
        };
    }
}

public sealed record FunctionCoverage(
    string Target, string ModuleName, string SourceFile, IReadOnlyList<LineCoverage> Lines)
{
    public int? CyclomaticComplexity { get; init; }

    public bool IsMetadataOnly { get; init; }

    public IEnumerable<OutcomeCoverage> Outcomes => Lines.SelectMany(l => l.Outcomes);

    public EvidenceMix Mix => EvidenceMix.Of(Outcomes);

    public int RowsThatRanBody { get; init; }

    public IReadOnlyList<(VerificationResult Row, IReadOnlyList<(CallRecord Call, IReadOnlySet<OutcomeKey> Took)> Calls)> Runs { get; init; } = [];

    public IEnumerable<OutcomeCoverage> UnmetObligations() =>
        Outcomes.Where(o => o.RequiresEvidence && o.Evidence != CoverageEvidence.Dead && !o.MeetsObligation);
}

public sealed record ClaimCredit(string Target, IReadOnlySet<OutcomeKey>? Reached, bool Sampled)
{
    public string Name { get; init; } = "";
    public string ClaimTarget { get; init; } = Target;
}

public sealed record RowOutcomes(VerificationResult Row, IReadOnlyDictionary<string, IReadOnlySet<OutcomeKey>> Taken)
{
    public IReadOnlyList<IReadOnlySet<OutcomeKey>> CallTaken { get; init; } = [];

    public static bool Ran(VerificationResult row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.Claim == ModuleVcClaim.None
            && !VerificationStatePolicy.IsForall(row)
            && row.State is VerificationState.Verified or VerificationState.Failed or VerificationState.Unverified;
    }

    public static IReadOnlyList<RowOutcomes> Of(
        IReadOnlyList<VerificationResult> results,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(branchTables);
        var siteById = new Dictionary<int, (string Target, EmittedBranchSite Site)>();
        foreach (var (target, sites) in branchTables)
            foreach (var site in sites)
                siteById[site.BranchId] = (target, site);
        var rows = new List<RowOutcomes>(results.Count);
        foreach (var row in results)
        {
            if (!Ran(row)) continue;
            var taken = new Dictionary<string, IReadOnlySet<OutcomeKey>>(StringComparer.Ordinal);
            var path = row.BranchPath;
            if (path is { Count: > 0 })
            {
                for (var p = 0; p < path.Count; p++)
                {
                    var step = path[p];
                    if (!siteById.TryGetValue(step.BranchId, out var at)) continue;
                    if (!taken.TryGetValue(at.Target, out var existing))
                    {
                        var set = new HashSet<OutcomeKey>();
                        taken[at.Target] = set;
                        set.Add(OutcomeKey.At(at.Site.Location, at.Site.Kind, step.OutcomeId));
                    }
                    else
                    {
                        ((HashSet<OutcomeKey>)existing).Add(OutcomeKey.At(at.Site.Location, at.Site.Kind, step.OutcomeId));
                    }
                }
            }
            var calls = row.Calls;
            var callTaken = calls is { Count: > 0 } ? new List<IReadOnlySet<OutcomeKey>>(calls.Count) : [];
            if (calls is { Count: > 0 })
            {
                var pathCount = path?.Count ?? 0;
                for (var c = 0; c < calls.Count; c++)
                {
                    var call = calls[c];
                    var from = Math.Clamp(call.PathFrom, 0, pathCount);
                    var to = Math.Clamp(call.PathTo, from, pathCount);
                    var own = new HashSet<OutcomeKey>();
                    for (var i = from; i < to; i++)
                    {
                        // A callee's steps inside the span belong to the callee.
                        var step = path![i];
                        if (siteById.TryGetValue(step.BranchId, out var at)
                            && string.Equals(at.Target, call.Function, StringComparison.Ordinal))
                            own.Add(OutcomeKey.At(at.Site.Location, at.Site.Kind, step.OutcomeId));
                    }
                    callTaken.Add(own);
                }
            }
            rows.Add(new RowOutcomes(row, taken)
            {
                CallTaken = callTaken,
            });
        }
        return rows;
    }
}

public static class TrulicCoverage
{
    public static IReadOnlyList<FunctionCoverage> Compute(VerifyRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var coverage = Compute(run.Modules, run.ModulePaths, run.Results, run.BranchTables,
            ClaimCredits(run), run.DeadOutcomes, run.Analysis);
        return run.ReferenceModules.Count == 0
            ? coverage
            : [.. coverage.Where(function => !run.ReferenceModules.Contains(function.ModuleName))];
    }

    public static IReadOnlyList<ClaimCredit> ClaimCredits(VerifyRun run)
    {
        ArgumentNullException.ThrowIfNull(run);
        var credits = new List<ClaimCredit>();
        List<BoundTransitionOwner>? transitions = null;
        foreach (var result in run.Results)
        {
            if (!VerificationStatePolicy.IsForall(result) || result.State != VerificationState.Verified) continue;
            var reached = run.ClaimOutcomes.GetValueOrDefault(VerifyRun.ClaimKey(result.TargetFunction, result.EntryName));
            if (transitions is null && run.Modules.Count > 0)
            {
                var semantic = run.Analysis;
                var bound = semantic is not null
                    && (semantic.Inputs ?? semantic.Modules) is { } semanticInputs
                    && semanticInputs.Count == run.Modules.Count
                    && semanticInputs.Select((m, idx) => ReferenceEquals(m, run.Modules[idx])).All(same => same)
                        ? semantic.Hir
                        : HirBinder.Bind(run.Modules);
                transitions = bound.SelectMany(BoundTransitionOwner.Of).ToList();
            }
            var transition = transitions?.FirstOrDefault(owner =>
                owner.Command is not null && owner.Host == result.TargetFunction
                && owner.Block.Forall.Any(block =>
                    VerifyEntryNaming.ClaimEntryName(Trulic.Runtime.Internal.Verification.ClaimKind.Forall,
                        owner.Host.Substring(owner.Host.LastIndexOf('.') + 1), block.Name) == result.EntryName
                    && ReferenceEquals(Smt.TransitionClaimFunctions.EntryOf(block, owner.Block), owner.Command)));
            if (transition is null)
            {
                credits.Add(new ClaimCredit(result.TargetFunction, reached?.ToHashSet(), Sampled: !VerificationStatePolicy.IsProven(result)) { Name = result.EntryName });
                continue;
            }
            var mapped = new HashSet<OutcomeKey>();
            foreach (var key in reached ?? [])
                foreach (var arrow in transition.Arrows)
                {
                    var arrowSite = transition.SiteOf(arrow).Location;
                    if (key.Kind == BranchSiteKind.If && key.OutcomeId == 1
                        && arrowSite == new SourceLocation(key.Line, key.Column))
                        mapped.Add(OutcomeKey.At(arrowSite, BranchSiteKind.Arrow, 0));
                    if (arrow.Guard is { } guard) Map(guard, BranchSiteKind.Guard);
                    foreach (var check in arrow.Checks) Map(check.Condition, BranchSiteKind.Check);
                    void Map(BoundExpr condition, BranchSiteKind kind)
                    {
                        var compound = HirBinder.Unwrap(condition) is BoundBinary { Operator: "&&" or "||" };
                        var location = compound ? condition.Location : Smt.TransitionClaimFunctions.ConditionSite(condition);
                        if (location != new SourceLocation(key.Line, key.Column)) return;
                        if (key.Kind == (compound ? BranchSiteKind.Condition : BranchSiteKind.If))
                            mapped.Add(OutcomeKey.At(condition.Location, kind, key.OutcomeId));
                    }
                }
            var emitted = (run.BranchTables.GetValueOrDefault(transition.Target) ?? [])
                .SelectMany(site => site.Outcomes.Select(outcome => OutcomeKey.At(site.Location, site.Kind, outcome.OutcomeId))).ToHashSet();
            mapped.UnionWith((reached ?? []).Where(emitted.Contains));
            credits.Add(new ClaimCredit(transition.Target, reached is null ? null : mapped,
                Sampled: !VerificationStatePolicy.IsProven(result)) { Name = result.EntryName, ClaimTarget = result.TargetFunction });
        }
        return credits;
    }

    public static IReadOnlyDictionary<string, EvidenceMix> MixByModule(IEnumerable<FunctionCoverage> functions)
    {
        ArgumentNullException.ThrowIfNull(functions);
        var mixes = new SortedDictionary<string, EvidenceMix>(StringComparer.Ordinal);
        foreach (var fn in functions)
            mixes[fn.ModuleName] = mixes.GetValueOrDefault(fn.ModuleName, EvidenceMix.Empty).Add(fn.Mix);
        return mixes;
    }

    public static IReadOnlyList<FunctionCoverage> Compute(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        IReadOnlyList<VerificationResult> results,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> branchTables,
        IReadOnlyList<ClaimCredit>? claims = null,
        IReadOnlyDictionary<string, IReadOnlySet<OutcomeKey>>? deadOutcomes = null,
        AnalysisResult? semantic = null)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(branchTables);
        return Compute(modules, modulePaths, RowOutcomes.Of(results, branchTables), branchTables, claims, deadOutcomes, semantic);
    }

    public static IReadOnlyList<FunctionCoverage> Compute(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        IReadOnlyList<RowOutcomes> rows,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> sites,
        IReadOnlyList<ClaimCredit>? claims = null,
        IReadOnlyDictionary<string, IReadOnlySet<OutcomeKey>>? deadOutcomes = null,
        AnalysisResult? semantic = null) =>
        ComputeCore(modules, modulePaths, rows, sites, claims, deadOutcomes, semantic, maxModuleCount: null);

    internal static IReadOnlyList<FunctionCoverage> ComputeForPrefix(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        IReadOnlyList<RowOutcomes> rows,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> sites,
        int maxModuleCount,
        IReadOnlyList<ClaimCredit>? claims = null,
        IReadOnlyDictionary<string, IReadOnlySet<OutcomeKey>>? deadOutcomes = null) =>
        ComputeCore(modules, modulePaths, rows, sites, claims, deadOutcomes, semantic: null, maxModuleCount: maxModuleCount);

    private static List<FunctionCoverage> ComputeCore(
        IReadOnlyList<ParsedModule> modules,
        IReadOnlyList<string> modulePaths,
        IReadOnlyList<RowOutcomes> rows,
        IReadOnlyDictionary<string, IReadOnlyList<EmittedBranchSite>> sites,
        IReadOnlyList<ClaimCredit>? claims,
        IReadOnlyDictionary<string, IReadOnlySet<OutcomeKey>>? deadOutcomes,
        AnalysisResult? semantic,
        int? maxModuleCount)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(modulePaths);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(sites);
        if (modules.Count != modulePaths.Count)
            throw new ArgumentException(
                $"modules ({modules.Count}) and modulePaths ({modulePaths.Count}) must have the same length.",
                nameof(modulePaths));

        var rowsByTarget = new Dictionary<string, List<(RowOutcomes Row, bool[] Credited)>>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (!RowOutcomes.Ran(row.Row)) continue;
            var credited = SubjectCalls(row.Row);
            var ran = new HashSet<string>(StringComparer.Ordinal) { row.Row.TargetFunction };
            var calls = row.Row.Calls ?? [];
            for (var i = 0; i < calls.Count; i++)
                if (credited[i]) ran.Add(calls[i].Function);
            foreach (var target in ran)
            {
                if (!rowsByTarget.TryGetValue(target, out var list))
                    rowsByTarget[target] = list = [];
                list.Add((row, credited));
            }
        }
        var claimsByTarget = (claims ?? Array.Empty<ClaimCredit>())
            .ToLookup(c => c.Target, StringComparer.Ordinal);
        var noDead = new HashSet<OutcomeKey>();
        var measured = semantic is null ? null : DocOutcomeOwners.Complexities(semantic);
        int? Complexity(string target) => measured is null ? null : DocOutcomeOwners.ComplexityOf(measured, target);

        var coverage = new List<FunctionCoverage>();
        var reuseSemanticHir = semantic is not null
            && (semantic.Inputs ?? semantic.Modules) is { } semanticInputs
            && semanticInputs.Count == modules.Count
            && semanticInputs.Select((m, idx) => ReferenceEquals(m, modules[idx])).All(same => same);
        var semanticHir = reuseSemanticHir ? semantic!.Hir : null;
        var precomputedAnalyses = semantic?.Analyses;
        var boundModules = semanticHir is null && precomputedAnalyses is null && modules.Count > 0
            ? Trulic.Compiler.Hir.HirBinder.Bind(modules)
            : null;
        var moduleLimit = maxModuleCount is { } limit ? Math.Min(limit, modules.Count) : modules.Count;
        for (int i = 0; i < moduleLimit; i++)
        {
            var module = modules[i];
            var hir = semanticHir is not null
                ? semanticHir[i]
                : boundModules is not null
                    ? boundModules[i]
                    : precomputedAnalyses!.TryFor(module) is { } precomputed
                        ? Trulic.Compiler.Hir.HirBinder.BindOver(module, precomputed)
                        : Trulic.Compiler.Hir.HirBinder.Bind(module, modules);
            var analysis = hir.Analysis;
            var path = modulePaths[i];
            foreach (var fn in BoundCheckOwner.Of(hir))
            {
                var target = fn.Target;
                if (!fn.Evaluates)
                {
                    if (fn.Checks.Length > 0)
                        coverage.Add(new FunctionCoverage(target, module.Name, path, [])
                        {
                            CyclomaticComplexity = Complexity(target),
                            IsMetadataOnly = true,
                        });
                    continue;
                }
                var ends = fn.Body is { } body ? StatementEnds(body) : EmptyEnds;
                var targetRows = rowsByTarget.GetValueOrDefault(target);
                List<RowRun> runs;
                if (targetRows is null || targetRows.Count == 0)
                {
                    runs = EmptyRowRuns;
                }
                else
                {
                    runs = new List<RowRun>(targetRows.Count);
                    for (var r = 0; r < targetRows.Count; r++)
                        runs.Add(RowRun.Of(targetRows[r].Row, targetRows[r].Credited, target, ends, fn.Checks));
                    if (runs.Count > 1)
                        runs.Sort(static (a, b) => (a.Own ? 0 : 1).CompareTo(b.Own ? 0 : 1));
                }

                var decisions = sites.GetValueOrDefault(target)
                    ?? Array.Empty<EmittedBranchSite>();
                var decisionSites = BoundDecisionSites.Of(fn);
                var baseDead = deadOutcomes?.GetValueOrDefault(target);
                IReadOnlySet<OutcomeKey> dead;
                if (decisionSites.Matches.Count == 0)
                {
                    dead = baseDead ?? noDead;
                }
                else
                {
                    var deadSet = baseDead is { Count: > 0 } ? new HashSet<OutcomeKey>(baseDead) : new HashSet<OutcomeKey>();
                    FallOffOutcomes.AddFromMatches(decisionSites.Matches.Values, deadSet, hir, decisions);
                    dead = deadSet;
                }
                var targetClaims = claims is { Count: > 0 } ? claimsByTarget[target].ToArray() : Array.Empty<ClaimCredit>();
                var evidence = new ClaimEvidence(targetClaims, dead);
                var rowsRanBody = 0;
                var runSummaries = runs.Count == 0
                    ? Array.Empty<(VerificationResult, IReadOnlyList<(CallRecord, IReadOnlySet<OutcomeKey>)>)>()
                    : new (VerificationResult, IReadOnlyList<(CallRecord, IReadOnlySet<OutcomeKey>)>)[runs.Count];
                for (var r = 0; r < runs.Count; r++)
                {
                    var run = runs[r];
                    var calls = run.Calls;
                    var callRuns = run.CallRuns;
                    var entered = false;
                    var callPairs = new (CallRecord, IReadOnlySet<OutcomeKey>)[calls.Count];
                    for (var c = 0; c < calls.Count; c++)
                    {
                        if (calls[c].BodyEntered) entered = true;
                        callPairs[c] = (calls[c], callRuns[c].Outcomes);
                    }
                    if (entered) rowsRanBody++;
                    runSummaries[r] = (run.Row, callPairs);
                }
                coverage.Add(new FunctionCoverage(
                    target, module.Name, path,
                    CollectLines(fn, decisions, runs, evidence, decisionSites))
                {
                    CyclomaticComplexity = Complexity(target),
                    RowsThatRanBody = rowsRanBody,
                    Runs = runSummaries,
                });
            }
            TransitionTargets.EnteredCases? enteredCases = null;
            foreach (var owner in BoundTransitionOwner.Of(hir))
            {
                var decisions = sites.GetValueOrDefault(owner.Target) ?? [];
                var ownerRows = rows.Select(row =>
                {
                    var credited = SubjectCalls(row.Row);
                    var took = new HashSet<OutcomeKey>();
                    for (var call = 0; call < (row.Row.Calls?.Count ?? 0); call++)
                        if (credited[call] && row.Row.Calls![call].Function == owner.Target)
                            took.UnionWith(row.CallTaken[call]);
                    var calls = (row.Row.Calls ?? []).Select((call, index) => (Call: call, Index: index))
                        .Where(item => credited[item.Index] && item.Call.Function == owner.Target).ToArray();
                    return (row.Row, Took: took, Calls: calls.Select(item => item.Call).ToList(),
                        CallRuns: (IReadOnlyList<(CallRecord, IReadOnlySet<OutcomeKey>)>)calls
                            .Select(item => (item.Call, row.CallTaken[item.Index])).ToArray());
                }).Where(r => r.Calls.Count > 0).ToList();
                var cases = enteredCases ??= TransitionTargets.EnteredCasesOf(analysis);
                var plain = owner.Arrows.Where(arrow => BoundTransitionOwner.IsPlain(arrow, cases)).Select(a => owner.SiteOf(a).Location).ToHashSet();
                var lines = new LineAccumulator();
                foreach (var site in decisions)
                    foreach (var outcome in site.Outcomes)
                    {
                        var key = OutcomeKey.At(site.Location, site.Kind, outcome.OutcomeId);
                        var taken = ownerRows.Where(r => r.Took.Contains(key)).ToList();
                        var proof = claimsByTarget[owner.Target].Count(c => !c.Sampled && c.Reached?.Contains(key) == true);
                        var sampled = claimsByTarget[owner.Target].Count(c => c.Sampled && c.Reached?.Contains(key) == true);
                        var reach = new Reach(taken.Count(r => r.Row.State != VerificationState.Unverified),
                            taken.Count(r => r.Row.State == VerificationState.Failed),
                            taken.Count(r => r.Row.State == VerificationState.Unverified), proof, sampled,
                            deadOutcomes?.GetValueOrDefault(owner.Target)?.Contains(key) == true);
                        var covered = new OutcomeCoverage(key, reach.Evidence)
                        {
                            ObligationEvidence = reach.ObligationEvidence,
                            FailedRows = reach.Failed == 0 ? [] : [.. taken.Where(r => r.Row.State == VerificationState.Failed).Select(r => r.Row)],
                            RequiresEvidence = site.Kind != BranchSiteKind.Arrow || !plain.Contains(site.Location),
                            ThroughCallers = reach.Evidence == CoverageEvidence.ByExample
                                && !taken.Any(row => row.Row.TargetFunction == owner.Host && row.Row.State != VerificationState.Unverified)
                                    ? taken.Where(row => row.Row.State != VerificationState.Unverified).Select(row => row.Row).ToList() : [],
                        };
                        lines.AddBranchLine(outcome.Location.Line, reach, [covered]);
                    }
                foreach (var site in decisions)
                {
                    var entered = ownerRows.Where(r => r.Calls.Any(c => c.LastLine == site.Location.Line)).ToList();
                    if (entered.Count == 0) continue;
                    lines.AddLine(site.Location.Line, new Reach(
                        entered.Count(r => r.Row.State != VerificationState.Unverified),
                        entered.Count(r => r.Row.State == VerificationState.Failed),
                        entered.Count(r => r.Row.State == VerificationState.Unverified), 0, 0, false));
                }
                foreach (var arrow in owner.Arrows)
                {
                    var values = new List<BoundExpr>();
                    if (!arrow.Inherited && arrow.Target is { } targetValue)
                        values.Add(targetValue);
                    values.AddRange(arrow.WrittenValues);
                    var positions = values.Select(value => value.Location.Line).ToHashSet();
                    var selected = OutcomeKey.At(owner.SiteOf(arrow).Location, BranchSiteKind.Arrow, 0);
                    foreach (var value in values)
                    {
                        var entered = ownerRows.Where(row => row.Took.Contains(selected)
                            && row.Calls.Any(call => positions.Contains(call.LastLine) && call.LastLine >= value.Location.Line)).ToList();
                        var proof = claimsByTarget[owner.Target].Count(c => !c.Sampled && c.Reached?.Contains(selected) == true);
                        var samples = claimsByTarget[owner.Target].Count(c => c.Sampled && c.Reached?.Contains(selected) == true);
                        lines.AddLine(value.Location.Line, new Reach(
                            entered.Count(r => r.Row.State != VerificationState.Unverified),
                            entered.Count(r => r.Row.State == VerificationState.Failed),
                            entered.Count(r => r.Row.State == VerificationState.Unverified), proof, samples,
                            deadOutcomes?.GetValueOrDefault(owner.Target)?.Contains(selected) == true));
                    }
                }
                coverage.Add(new FunctionCoverage(owner.Target, module.Name, path, lines.ToLines())
                {
                    CyclomaticComplexity = Complexity(owner.Target),
                    RowsThatRanBody = ownerRows.Count(r => r.Calls.Any(call => call.BodyEntered)),
                    Runs = ownerRows.Select(row => (row.Row, row.CallRuns)).ToArray(),
                });
            }
        }
        return coverage;
    }

    private static readonly Dictionary<int, int> EmptyEnds = new();
    private static readonly List<RowRun> EmptyRowRuns = new();

    private sealed record CallRun(int RanThrough, int LeftAt, IReadOnlySet<OutcomeKey> Outcomes, int? Clause, int From, int To)
    {
        public bool Ran(int line, List<Step> chain, (int Line, int Column, BranchSiteKind Kind)? site)
        {
            if (Clause is not null && (line < From || line > To)) return false;
            if (line > RanThrough
                && !(site is { } recorded && HasSiteOutcome(Outcomes, recorded.Line, recorded.Column, recorded.Kind))
                && !ChainHasCheck(chain)
                && !(RanThrough == 0 && HasCheckOutcome(Outcomes) && ChainHitsOutcome(chain, Outcomes)))
                return false;
            for (var i = 0; i < chain.Count; i++)
            {
                if (!Outcomes.Contains(chain[i].Key)) return false;
            }
            return site is not { } at || line <= LeftAt
                || HasSiteOutcome(Outcomes, at.Line, at.Column, at.Kind);
        }

        private static bool HasSiteOutcome(IReadOnlySet<OutcomeKey> outcomes, int line, int column, BranchSiteKind kind)
        {
            foreach (var k in outcomes)
                if (k.Line == line && k.Column == column && k.Kind == kind)
                    return true;
            return false;
        }

        private static bool HasCheckOutcome(IReadOnlySet<OutcomeKey> outcomes)
        {
            foreach (var k in outcomes)
                if (k.Kind == BranchSiteKind.Check)
                    return true;
            return false;
        }

        private static bool ChainHasCheck(List<Step> chain)
        {
            for (var i = 0; i < chain.Count; i++)
                if (chain[i].Key.Kind == BranchSiteKind.Check)
                    return true;
            return false;
        }

        private static bool ChainHitsOutcome(List<Step> chain, IReadOnlySet<OutcomeKey> outcomes)
        {
            for (var i = 0; i < chain.Count; i++)
                if (outcomes.Contains(chain[i].Key))
                    return true;
            return false;
        }
    }

    internal static bool[] SubjectCalls(VerificationResult row)
    {
        var calls = row.Calls ?? [];
        var credited = new bool[calls.Count];
        if (row.Subject is { } span)
            for (var i = Math.Max(span.From, 0); i < Math.Min(span.To, calls.Count); i++)
                credited[i] = true;
        return credited;
    }

    private sealed record RowRun(
        bool Unverified, bool Failed,
        VerificationResult Row, bool Own, IReadOnlyList<CallRecord> Calls, IReadOnlyList<CallRun> CallRuns)
    {
        private static readonly IReadOnlySet<OutcomeKey> NoOutcomes = new HashSet<OutcomeKey>();

        public static RowRun Of(
            RowOutcomes outcomes, bool[] credited, string target, IReadOnlyDictionary<int, int> statementEnds, IReadOnlyList<BoundCheck> clauses)
        {
            var row = outcomes.Row;
            var calls = new List<CallRecord>();
            var runs = new List<CallRun>();
            var recorded = row.Calls ?? [];
            for (var i = 0; i < recorded.Count; i++)
            {
                var call = recorded[i];
                if (!credited[i] || !string.Equals(call.Function, target, StringComparison.Ordinal)) continue;
                calls.Add(call);
                var clause = call.CheckClause is { } index && index >= 0 && index < clauses.Count ? clauses[index] : null;
                var from = clause?.Condition.Location.Line ?? -1;
                var to = clause?.Condition.End?.Line ?? from;
                // A call that did not begin the body records LastLine 0.
                runs.Add(new CallRun(
                    call.CheckClause is not null ? call.Exit == Runtime.Internal.Verification.CallExit.Returned ? to : call.Exit is null ? 0 : from
                        : statementEnds.GetValueOrDefault(call.LastLine, call.LastLine),
                    call.CheckClause is not null ? from : call.LastLine,
                    i < outcomes.CallTaken.Count ? outcomes.CallTaken[i] : NoOutcomes,
                    call.CheckClause, from, to));
            }
            return new RowRun(
                row.State == VerificationState.Unverified, row.State == VerificationState.Failed,
                row, string.Equals(row.TargetFunction, target, StringComparison.Ordinal), calls, runs);
        }

        public bool Ran(int line, List<Step> chain, (int Line, int Column, BranchSiteKind Kind)? site)
        {
            foreach (var call in CallRuns)
            {
                if (call.Ran(line, chain, site)) return true;
            }
            return false;
        }

        public bool ReachedCheck(int clause) => Calls.Any(call => call.CheckClause is { } own
            ? own == clause && call.Exit is not null : call.ChecksReached > clause);
    }

    internal static Dictionary<int, int> StatementEnds(BoundBlock body)
    {
        var ends = new Dictionary<int, int>();
        var statementMatches = new HashSet<BoundMatch>(ReferenceEqualityComparer.Instance);
        var scratch = new List<BoundNode>(32);
        Visit(body, statementArm: false);
        return ends;

        // The largest line a node inside `node` starts on.
        int Visit(BoundNode node, bool statementArm)
        {
            if (node is BoundExpr expr)
                node = HirBinder.Unwrap(expr);
            var last = node.Location.Line;
            var block = node as BoundBlock;
            var isBlock = block is { Form: BoundBlockForm.Block };
            var match = node as BoundMatch;
            var armsAreStatements = match is not null && statementMatches.Contains(match);
            var arm = node as BoundMatchArm;
            var start = scratch.Count;
            HirWalk.AppendChildren(node, scratch);
            var childEnd = scratch.Count;
            for (var i = start; i < childEnd; i++)
            {
                var child = scratch[i];
                var unwrapped = child is BoundExpr childExpr ? HirBinder.Unwrap(childExpr) : child;
                var statement = isBlock
                    || (statementArm && arm is not null && ReferenceEquals(arm.Body, child)
                        && unwrapped is not BoundBlock { Form: BoundBlockForm.Block });
                if (statement)
                    MarkStatementMatch(unwrapped, trailing: isBlock && ReferenceEquals(child, block!.Result));
                var end = Visit(child, statementArm: armsAreStatements && child is BoundMatchArm);
                if (statement)
                    ends[child.Location.Line] = Math.Max(ends.GetValueOrDefault(child.Location.Line), end);
                last = Math.Max(last, end);
            }
            scratch.RemoveRange(start, childEnd - start);
            return last;
        }

        void MarkStatementMatch(BoundNode statement, bool trailing)
        {
            switch (statement)
            {
                case BoundMatch m when !trailing || BodyFlow.IsStatementShaped(m):
                    statementMatches.Add(m);
                    break;
                case BoundExpressionStatement { Expression: var expr } when !trailing && HirBinder.Unwrap(expr) is BoundMatch m:
                    statementMatches.Add(m);
                    break;
                case BoundBlock { Form: BoundBlockForm.ExpressionStatement, Result: { } expr }
                    when !trailing && HirBinder.Unwrap(expr) is BoundMatch m:
                    statementMatches.Add(m);
                    break;
            }
        }
    }

    private sealed record ClaimEvidence(ClaimCredit[] Claims, IReadOnlySet<OutcomeKey> Dead);

    private readonly record struct Reach(int Rows, int Failed, int Unverified, int Proofs, int Samples, bool Dead)
    {
        // The ranking is CoveragePolicy.trulic's; this only passes it what reaches.
        public CoverageEvidence Evidence =>
            CoverageEvidencePolicy.EvidenceOf(Rows > 0, Proofs > 0, Samples > 0, Unverified > 0, Dead);

        public CoverageEvidence ObligationEvidence =>
            CoverageEvidencePolicy.EvidenceOf(Rows - Failed > 0, Proofs > 0, Samples > 0, Unverified + Failed > 0, Dead);
    }

    private sealed class LineAccumulator
    {
        private sealed class Entry
        {
            public int Hits, Unverified, Proofs, Samples, Covered, Total;
            public bool AllDead = true;
            public readonly List<OutcomeCoverage> Outcomes = new();
        }

        private readonly Dictionary<int, Entry> _lines = new();

        private Entry? Merge(int line, Reach reach)
        {
            if (line <= 0) return null; // synthesized node without a real location
            if (!_lines.TryGetValue(line, out var entry))
                _lines[line] = entry = new Entry();
            entry.Hits = Math.Max(entry.Hits, reach.Rows);
            entry.Unverified = Math.Max(entry.Unverified, reach.Unverified);
            entry.Proofs = Math.Max(entry.Proofs, reach.Proofs);
            entry.Samples = Math.Max(entry.Samples, reach.Samples);
            entry.AllDead &= reach.Dead;
            return entry;
        }

        public void AddLine(int line, Reach reach) => Merge(line, reach);

        public void AddBranchLine(int line, Reach reach, OutcomeCoverage[] outcomes)
        {
            if (Merge(line, reach) is not { } entry) return;
            for (var i = 0; i < outcomes.Length; i++)
            {
                var evidence = outcomes[i].Evidence;
                if (evidence == CoverageEvidence.ByExample) entry.Covered++;
                if (evidence != CoverageEvidence.Dead) entry.Total++;
            }
            entry.Outcomes.AddRange(outcomes);
        }

        public List<LineCoverage> ToLines()
        {
            var result = new List<LineCoverage>(_lines.Count);
            foreach (var kv in _lines)
            {
                var v = kv.Value;
                result.Add(new LineCoverage(kv.Key, v.Hits, v.Covered, v.Total)
                {
                    ProofHits = v.Proofs,
                    SampledHits = v.Samples,
                    UnverifiedHits = v.Unverified,
                    Evidence = new Reach(v.Hits, 0, v.Unverified, v.Proofs, v.Samples, v.AllDead).Evidence,
                    Outcomes = v.Outcomes.Count == 0 ? Array.Empty<OutcomeCoverage>() : v.Outcomes.ToArray(),
                });
            }
            result.Sort(static (a, b) => a.Line.CompareTo(b.Line));
            return result;
        }
    }

    private readonly record struct Step(OutcomeKey Key);

    private sealed record WalkState(
        IReadOnlyDictionary<(int Line, int Column, BranchSiteKind Kind), EmittedBranchSite> SiteByLocation,
        IReadOnlyList<RowRun> Rows,
        ClaimEvidence Evidence,
        LineAccumulator Lines,
        BoundDecisionSites Decisions,
        List<BoundNode> Scratch);

    private static List<LineCoverage> CollectLines(
        BoundCheckOwner fn,
        IReadOnlyList<EmittedBranchSite> sites,
        IReadOnlyList<RowRun> rows,
        ClaimEvidence evidence,
        BoundDecisionSites decisionSites)
    {
        var siteByLocation = new Dictionary<(int, int, BranchSiteKind), EmittedBranchSite>(sites.Count);
        for (var i = 0; i < sites.Count; i++)
        {
            var site = sites[i];
            siteByLocation[(site.Location.Line, site.Location.Column, site.Kind)] = site;
        }

        var state = new WalkState(siteByLocation, rows, evidence, new LineAccumulator(), decisionSites, new List<BoundNode>(32));
        var chain = new List<Step>(16);

        for (var clause = 0; clause < fn.Checks.Length; clause++)
        {
            var entry = ReachOf(state, chain, 0);
            int reachedRows = 0, reachedFailed = 0, reachedUnverified = 0;
            for (var r = 0; r < rows.Count; r++)
            {
                var row = rows[r];
                if (!row.ReachedCheck(clause)) continue;
                if (row.Unverified) reachedUnverified++;
                else reachedRows++;
                if (row.Failed) reachedFailed++;
            }
            WalkDecision(fn.Checks[clause].Condition.Location, BranchSiteKind.Check, state, chain,
                walkOutcomes: (_, ch) => Walk(fn.Checks[clause].Condition, state, ch));
            state.Lines.AddLine(fn.Checks[clause].Condition.Location.Line, entry with
            {
                Rows = reachedRows,
                Failed = reachedFailed,
                Unverified = reachedUnverified,
            });
            if (state.Evidence.Claims.Length > 0)
            {
                var condition = fn.Checks[clause].Condition;
                var passing = new List<int>();
                GuardLeaves.Of(condition, passing);
                var onward = state.Evidence.Claims.Where(c => c.Reached is { } reached
                    && passing.Any(id => reached.Contains(OutcomeKey.At(condition.Location, BranchSiteKind.Check, id)))).ToArray();
                state = state with { Evidence = state.Evidence with { Claims = onward } };
            }
        }

        if (fn.Body is { } body) Walk(body, state, chain);
        return state.Lines.ToLines();
    }

    private static (int Rows, int Failed, int Unverified) HitCount(
        WalkState state, List<Step> chain, int line, (int Line, int Column, BranchSiteKind Kind)? site)
    {
        int rows = 0, failed = 0, unverified = 0;
        var all = state.Rows;
        for (var i = 0; i < all.Count; i++)
        {
            var row = all[i];
            if (!row.Ran(line, chain, site)) continue;
            if (row.Unverified) unverified++;
            else rows++;
            if (row.Failed) failed++;
        }
        return (rows, failed, unverified);
    }

    private static IReadOnlyList<VerificationResult> ThroughCallers(
        WalkState state, List<Step> chain, int line, CoverageEvidence evidence)
    {
        if (evidence != CoverageEvidence.ByExample) return Array.Empty<VerificationResult>();
        var all = state.Rows;
        List<VerificationResult>? callers = null;
        for (var i = 0; i < all.Count; i++)
        {
            var row = all[i];
            if (row.Unverified || !row.Ran(line, chain, null)) continue;
            if (row.Own) return Array.Empty<VerificationResult>();
            callers ??= new List<VerificationResult>();
            callers.Add(row.Row);
        }
        return callers is null ? Array.Empty<VerificationResult>() : callers;
    }

    private static int ClaimCount(WalkState state, List<Step> chain, bool sampled)
    {
        var claims = state.Evidence.Claims;
        if (claims.Length == 0) return 0;
        var count = 0;
        for (var i = 0; i < claims.Length; i++)
        {
            var claim = claims[i];
            if (claim.Sampled != sampled || claim.Reached is not { } reached) continue;
            var allIn = true;
            for (var s = 0; s < chain.Count; s++)
            {
                if (!reached.Contains(chain[s].Key))
                {
                    allIn = false;
                    break;
                }
            }
            if (allIn) count++;
        }
        return count;
    }

    private static Reach ReachOf(
        WalkState state, List<Step> chain, int line, (int Line, int Column, BranchSiteKind Kind)? site = null)
    {
        var (rows, failed, unverified) = HitCount(state, chain, line, site);
        var dead = false;
        var deadSet = state.Evidence.Dead;
        if (deadSet.Count > 0)
        {
            for (var i = 0; i < chain.Count; i++)
            {
                if (deadSet.Contains(chain[i].Key))
                {
                    dead = true;
                    break;
                }
            }
        }
        return new(
            rows,
            failed,
            unverified,
            ClaimCount(state, chain, sampled: false),
            ClaimCount(state, chain, sampled: true),
            dead);
    }

    private static void AddLine(WalkState state, int line, List<Step> chain) =>
        state.Lines.AddLine(line, ReachOf(state, chain, line));

    private static void Walk(BoundNode node, WalkState state, List<Step> chain)
    {
        if (node is BoundExpr value)
            node = HirBinder.Unwrap(value);
        switch (node)
        {
            case BoundBlock { Form: BoundBlockForm.Block } block:
                var savedChainCount = chain.Count;
                foreach (var stmt in block.Statements)
                {
                    AddLine(state, stmt.Location.Line, chain);
                    Walk(stmt, state, chain);
                    if (stmt is BoundIf guard
                        && state.SiteByLocation.TryGetValue(
                            (guard.Location.Line, guard.Location.Column, BranchSiteKind.If), out var guardSite))
                    {
                        var thenExits = Exits(guard.Then, state);
                        var elseExits = guard.Else is not null && Exits(guard.Else, state);
                        if (thenExits)
                            chain.Add(new Step(OutcomeKey.At(guardSite.Location, guardSite.Kind, 0)));
                        if (elseExits)
                            chain.Add(new Step(OutcomeKey.At(guardSite.Location, guardSite.Kind, 1)));
                        foreach (var decision in state.Decisions.Ifs.Values)
                            if (decision is BoundIf { Else: null } continuation
                                && !ReferenceEquals(continuation, guard)
                                && ReferenceEquals(state.Decisions.After(continuation, then => Exits((BoundBlock)then, state)).Owner, guard)
                                && state.SiteByLocation.TryGetValue(
                                    (continuation.Location.Line, continuation.Location.Column, BranchSiteKind.If), out var site))
                                chain.Add(new Step(OutcomeKey.At(site.Location, site.Kind, 0)));
                    }
                }
                if (block.Result is not null)
                {
                    AddLine(state, block.Result.Location.Line, chain);
                    Walk(block.Result, state, chain);
                }
                if (chain.Count > savedChainCount)
                    chain.RemoveRange(savedChainCount, chain.Count - savedChainCount);
                break;

            case BoundIf ifs:
                WalkDecision(ifs.Location, BranchSiteKind.If, state, chain,
                    walkOutcomes: (site, ch) =>
                    {
                        WalkCondition(ifs.Condition, state, ch);
                        WalkOutcome(ifs.Then, site, 1, state, ch);
                        if (ifs.Else is not null)
                            WalkOutcome(ifs.Else, site, 0, state, ch);
                    });
                break;

            case BoundConditional ife:
                WalkDecision(ife.DecisionLocation, BranchSiteKind.If, state, chain,
                    walkOutcomes: (site, ch) =>
                    {
                        WalkCondition(ife.Condition, state, ch);
                        PushStep(ch, site, 1);
                        AddLine(state, ife.Then.Location.Line, ch);
                        Walk(ife.Then, state, ch);
                        PopStep(ch, site);
                        PushStep(ch, site, 0);
                        AddLine(state, ife.Else.Location.Line, ch);
                        Walk(ife.Else, state, ch);
                        PopStep(ch, site);
                    });
                break;

            case BoundMatch match:
                WalkDecision(match.Location, BranchSiteKind.Match, state, chain,
                    walkOutcomes: (site, ch) =>
                    {
                        Walk(match.Subject, state, ch);
                        for (int i = 0; i < match.Arms.Length; i++)
                        {
                            if (site is not null && !HasOutcomeId(site.Outcomes, i))
                                continue;
                            var arm = match.Arms[i];
                            if (arm.Guard is not null) WalkGuard(arm.Guard, state, ch);
                            PushStep(ch, site, i);
                            AddLine(state, arm.Location.Line, ch);
                            Walk(arm.Body, state, ch);
                            PopStep(ch, site);
                        }
                    });
                break;

            case BoundTable table:
                WalkDecision(table.Location, BranchSiteKind.Table, state, chain,
                    walkOutcomes: (site, ch) =>
                    {
                        foreach (var input in table.Inputs) Walk(input, state, ch);
                        for (int i = 0; i < table.Rows.Length; i++)
                        {
                            if (site is not null && !HasOutcomeId(site.Outcomes, i))
                                continue;
                            var row = table.Rows[i];
                            PushStep(ch, site, i);
                            AddLine(state, row.Location.Line, ch);
                            Walk(row.Result, state, ch);
                            PopStep(ch, site);
                        }
                    });
                break;

            default:
                var scratch = state.Scratch;
                var start = scratch.Count;
                HirWalk.AppendChildren(node, scratch);
                var end = scratch.Count;
                for (var i = start; i < end; i++)
                    Walk(scratch[i], state, chain);
                scratch.RemoveRange(start, end - start);
                break;
        }
    }

    private static bool HasOutcomeId(IReadOnlyList<BranchOutcome> outcomes, int outcomeId)
    {
        for (var i = 0; i < outcomes.Count; i++)
            if (outcomes[i].OutcomeId == outcomeId)
                return true;
        return false;
    }

    private static void PushStep(List<Step> chain, EmittedBranchSite? site, int outcomeId)
    {
        if (site is not null)
            chain.Add(new Step(OutcomeKey.At(site.Location, site.Kind, outcomeId)));
    }

    private static void PopStep(List<Step> chain, EmittedBranchSite? site)
    {
        if (site is not null)
            chain.RemoveAt(chain.Count - 1);
    }

    private static void WalkCondition(BoundExpr condition, WalkState state, List<Step> chain)
    {
        if (HirBinder.Unwrap(condition) is BoundBinary { Operator: "&&" or "||" })
            WalkDecision(condition.Location, BranchSiteKind.Condition, state, chain,
                walkOutcomes: (_, ch) => Walk(condition, state, ch));
        else Walk(condition, state, chain);
    }

    private static void WalkGuard(BoundExpr guard, WalkState state, List<Step> chain) =>
        WalkDecision(guard.Location, BranchSiteKind.Guard, state, chain,
            walkOutcomes: (_, ch) => Walk(guard, state, ch));

    private static void WalkOutcome(
        BoundBlock block, EmittedBranchSite? site, int outcomeId, WalkState state, List<Step> chain)
    {
        PushStep(chain, site, outcomeId);
        Walk(block, state, chain);
        PopStep(chain, site);
    }

    private static void WalkDecision(
        SourceLocation location, BranchSiteKind kind, WalkState state, List<Step> chain,
        Action<EmittedBranchSite?, List<Step>> walkOutcomes)
    {
        state.SiteByLocation.TryGetValue((location.Line, location.Column, kind), out var site);
        var reach = ReachOf(
            state, chain, location.Line, site is null ? null : (site.Location.Line, site.Location.Column, site.Kind));
        if (site is not null)
        {
            var siteOutcomes = site.Outcomes;
            var outcomes = new OutcomeCoverage[siteOutcomes.Count];
            for (var i = 0; i < siteOutcomes.Count; i++)
            {
                var o = siteOutcomes[i];
                var key = OutcomeKey.At(site.Location, site.Kind, o.OutcomeId);
                chain.Add(new Step(key));
                var taken = ReachOf(state, chain, location.Line);
                IReadOnlyList<VerificationResult> failedRows;
                if (taken.Failed == 0)
                {
                    failedRows = Array.Empty<VerificationResult>();
                }
                else
                {
                    var failed = new List<VerificationResult>(taken.Failed);
                    var all = state.Rows;
                    for (var r = 0; r < all.Count; r++)
                        if (all[r].Failed && all[r].Ran(location.Line, chain, null))
                            failed.Add(all[r].Row);
                    failedRows = failed;
                }
                var throughCallers = ThroughCallers(state, chain, location.Line, taken.Evidence);
                chain.RemoveAt(chain.Count - 1);
                outcomes[i] = new OutcomeCoverage(key, taken.Evidence)
                {
                    ObligationEvidence = taken.ObligationEvidence,
                    FailedRows = failedRows,
                    ThroughCallers = throughCallers,
                };
            }
            state.Lines.AddBranchLine(location.Line, reach, outcomes);
        }
        else
        {
            state.Lines.AddLine(location.Line, reach);
        }
        walkOutcomes(site, chain);
    }

    private static bool Exits(BoundBlock block, WalkState state) =>
        Coverage.EmittedArms.Exits(block, match => MatchSite(match, state));

    private static EmittedBranchSite? MatchSite(BoundMatch match, WalkState state) =>
        state.SiteByLocation.GetValueOrDefault((match.Location.Line, match.Location.Column, BranchSiteKind.Match));
}
