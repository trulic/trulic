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
        var rows = new List<RowOutcomes>();
        foreach (var row in results)
        {
            if (!Ran(row)) continue;
            var taken = new Dictionary<string, HashSet<OutcomeKey>>(StringComparer.Ordinal);
            foreach (var step in row.BranchPath ?? [])
            {
                if (!siteById.TryGetValue(step.BranchId, out var at)) continue;
                if (!taken.TryGetValue(at.Target, out var set))
                    taken[at.Target] = set = new HashSet<OutcomeKey>();
                set.Add(OutcomeKey.At(at.Site.Location, at.Site.Kind, step.OutcomeId));
            }
            var path = row.BranchPath ?? [];
            var callTaken = new List<IReadOnlySet<OutcomeKey>>();
            foreach (var call in row.Calls ?? [])
            {
                var from = Math.Clamp(call.PathFrom, 0, path.Count);
                var to = Math.Clamp(call.PathTo, from, path.Count);
                var own = new HashSet<OutcomeKey>();
                for (var i = from; i < to; i++)
                {
                    // A callee's steps inside the span belong to the callee.
                    if (siteById.TryGetValue(path[i].BranchId, out var at)
                        && string.Equals(at.Target, call.Function, StringComparison.Ordinal))
                        own.Add(OutcomeKey.At(at.Site.Location, at.Site.Kind, path[i].OutcomeId));
                }
                callTaken.Add(own);
            }
            rows.Add(new RowOutcomes(row, taken.ToDictionary(
                kv => kv.Key, kv => (IReadOnlySet<OutcomeKey>)kv.Value, StringComparer.Ordinal))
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
        AnalysisResult? semantic = null)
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
        for (int i = 0; i < modules.Count; i++)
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
                var ends = fn.Body is { } body ? StatementEnds(body) : new Dictionary<int, int>();
                var runs = (rowsByTarget.GetValueOrDefault(target) ?? [])
                    .Select(r => RowRun.Of(r.Row, r.Credited, target, ends, fn.Checks))
                    .OrderBy(r => r.Own ? 0 : 1)
                    .ToList();

                var decisions = sites.GetValueOrDefault(target)
                    ?? Array.Empty<EmittedBranchSite>();
                var dead = new HashSet<OutcomeKey>(deadOutcomes?.GetValueOrDefault(target) ?? noDead);
                dead.UnionWith(FallOffOutcomes.Of(fn.Body, hir, decisions));
                var evidence = new ClaimEvidence([.. claimsByTarget[target]], dead);
                coverage.Add(new FunctionCoverage(
                    target, module.Name, path,
                    CollectLines(fn, decisions, runs, evidence))
                {
                    CyclomaticComplexity = Complexity(target),
                    RowsThatRanBody = runs.Count(r => r.Calls.Any(call => call.BodyEntered)),
                    Runs = [.. runs.Select(r => (r.Row, (IReadOnlyList<(CallRecord, IReadOnlySet<OutcomeKey>)>)
                        [.. r.Calls.Zip(r.CallRuns, (call, ran) => (call, ran.Outcomes))]))],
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
                    foreach (var update in arrow.Updates)
                        values.Add(update.Value);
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

    private sealed record CallRun(int RanThrough, int LeftAt, IReadOnlySet<OutcomeKey> Outcomes, int? Clause, int From, int To)
    {
        public bool Ran(int line, List<Step> chain, (int Line, int Column, BranchSiteKind Kind)? site)
        {
            if (Clause is not null && (line < From || line > To)) return false;
            if (line > RanThrough && !(site is { } recorded && Outcomes.Any(k => k.Line == recorded.Line && k.Column == recorded.Column && k.Kind == recorded.Kind))
                && !chain.Any(s => s.Key.Kind == BranchSiteKind.Check)
                && !(RanThrough == 0 && Outcomes.Any(k => k.Kind == BranchSiteKind.Check) && chain.Any(s => Outcomes.Contains(s.Key)))) return false;
            foreach (var step in chain)
            {
                if (!Outcomes.Contains(step.Key)) return false;
            }
            return site is not { } at || line <= LeftAt
                || Outcomes.Any(k => k.Line == at.Line && k.Column == at.Column && k.Kind == at.Kind);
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
            foreach (var child in HirWalk.Children(node))
            {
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

        private readonly SortedDictionary<int, Entry> _lines = new();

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

        public void AddBranchLine(int line, Reach reach, IReadOnlyList<OutcomeCoverage> outcomes)
        {
            if (Merge(line, reach) is not { } entry) return;
            entry.Covered += outcomes.Count(o => o.Evidence == CoverageEvidence.ByExample);
            entry.Total += outcomes.Count(o => o.Evidence != CoverageEvidence.Dead);
            entry.Outcomes.AddRange(outcomes);
        }

        public List<LineCoverage> ToLines() =>
            _lines.Select(kv => new LineCoverage(kv.Key, kv.Value.Hits, kv.Value.Covered, kv.Value.Total)
            {
                ProofHits = kv.Value.Proofs,
                SampledHits = kv.Value.Samples,
                UnverifiedHits = kv.Value.Unverified,
                Evidence = new Reach(kv.Value.Hits, 0, kv.Value.Unverified, kv.Value.Proofs, kv.Value.Samples, kv.Value.AllDead).Evidence,
                Outcomes = [.. kv.Value.Outcomes],
            }).ToList();
    }

    private readonly record struct Step(OutcomeKey Key);

    private sealed record WalkState(
        IReadOnlyDictionary<(int Line, int Column, BranchSiteKind Kind), EmittedBranchSite> SiteByLocation,
        IReadOnlyList<RowRun> Rows,
        ClaimEvidence Evidence,
        LineAccumulator Lines,
        BoundDecisionSites Decisions);

    private static List<LineCoverage> CollectLines(
        BoundCheckOwner fn,
        IReadOnlyList<EmittedBranchSite> sites,
        IReadOnlyList<RowRun> rows,
        ClaimEvidence evidence)
    {
        var siteByLocation = new Dictionary<(int, int, BranchSiteKind), EmittedBranchSite>();
        foreach (var site in sites)
            siteByLocation[(site.Location.Line, site.Location.Column, site.Kind)] = site;

        var state = new WalkState(siteByLocation, rows, evidence, new LineAccumulator(), BoundDecisionSites.Of(fn));
        var chain = new List<Step>();

        for (var clause = 0; clause < fn.Checks.Length; clause++)
        {
            var entry = ReachOf(state, chain, 0);
            var reached = rows.Where(r => r.ReachedCheck(clause)).ToList();
            WalkDecision(fn.Checks[clause].Condition.Location, BranchSiteKind.Check, state, chain,
                walkOutcomes: (_, ch) => Walk(fn.Checks[clause].Condition, state, ch));
            state.Lines.AddLine(fn.Checks[clause].Condition.Location.Line, entry with
            {
                Rows = reached.Count(r => !r.Unverified),
                Failed = reached.Count(r => r.Failed),
                Unverified = reached.Count(r => r.Unverified),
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
        foreach (var row in Reaching(state, chain, line, site))
        {
            if (row.Unverified) unverified++;
            else rows++;
            if (row.Failed) failed++;
        }
        return (rows, failed, unverified);
    }

    private static IEnumerable<RowRun> Reaching(
        WalkState state, List<Step> chain, int line, (int Line, int Column, BranchSiteKind Kind)? site = null)
    {
        foreach (var row in state.Rows)
        {
            if (row.Ran(line, chain, site)) yield return row;
        }
    }

    private static IReadOnlyList<VerificationResult> ThroughCallers(
        WalkState state, List<Step> chain, int line, CoverageEvidence evidence)
    {
        if (evidence != CoverageEvidence.ByExample) return [];
        var finished = Reaching(state, chain, line).Where(r => !r.Unverified).ToList();
        return finished.Any(r => r.Own) ? [] : [.. finished.Select(r => r.Row)];
    }

    private static int ClaimCount(WalkState state, List<Step> chain, bool sampled) =>
        state.Evidence.Claims.Count(claim =>
            claim.Sampled == sampled
            && claim.Reached is { } reached
            && chain.All(step => reached.Contains(step.Key)));

    private static Reach ReachOf(
        WalkState state, List<Step> chain, int line, (int Line, int Column, BranchSiteKind Kind)? site = null)
    {
        var (rows, failed, unverified) = HitCount(state, chain, line, site);
        return new(
            rows,
            failed,
            unverified,
            ClaimCount(state, chain, sampled: false),
            ClaimCount(state, chain, sampled: true),
            chain.Any(step => state.Evidence.Dead.Contains(step.Key)));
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
                var currentChain = chain;
                foreach (var stmt in block.Statements)
                {
                    AddLine(state, stmt.Location.Line, currentChain);
                    Walk(stmt, state, currentChain);
                    if (stmt is BoundIf guard
                        && state.SiteByLocation.TryGetValue(
                            (guard.Location.Line, guard.Location.Column, BranchSiteKind.If), out var guardSite))
                    {
                        var thenExits = Exits(guard.Then, state);
                        var elseExits = guard.Else is not null && Exits(guard.Else, state);
                        if (thenExits)
                            currentChain = Extend(currentChain, guardSite, 0);
                        if (elseExits)
                            currentChain = Extend(currentChain, guardSite, 1);
                        foreach (var decision in state.Decisions.Ifs.Values)
                            if (decision is BoundIf { Else: null } continuation
                                && !ReferenceEquals(continuation, guard)
                                && ReferenceEquals(state.Decisions.After(continuation, then => Exits((BoundBlock)then, state)).Owner, guard)
                                && state.SiteByLocation.TryGetValue(
                                    (continuation.Location.Line, continuation.Location.Column, BranchSiteKind.If), out var site))
                                currentChain = Extend(currentChain, site, 0);
                    }
                }
                if (block.Result is not null)
                {
                    AddLine(state, block.Result.Location.Line, currentChain);
                    Walk(block.Result, state, currentChain);
                }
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
                        var thenChain = Extend(ch, site, 1);
                        AddLine(state, ife.Then.Location.Line, thenChain);
                        Walk(ife.Then, state, thenChain);
                        var elseChain = Extend(ch, site, 0);
                        AddLine(state, ife.Else.Location.Line, elseChain);
                        Walk(ife.Else, state, elseChain);
                    });
                break;

            case BoundMatch match:
                WalkDecision(match.Location, BranchSiteKind.Match, state, chain,
                    walkOutcomes: (site, ch) =>
                    {
                        Walk(match.Subject, state, ch);
                        for (int i = 0; i < match.Arms.Length; i++)
                        {
                            if (site is not null && !site.Outcomes.Any(outcome => outcome.OutcomeId == i))
                                continue;
                            var arm = match.Arms[i];
                            var armChain = Extend(ch, site, i);
                            AddLine(state, arm.Location.Line, armChain);
                            if (arm.Guard is not null) WalkGuard(arm.Guard, state, ch);
                            Walk(arm.Body, state, armChain);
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
                            if (site is not null && !site.Outcomes.Any(outcome => outcome.OutcomeId == i))
                                continue;
                            var row = table.Rows[i];
                            var rowChain = Extend(ch, site, i);
                            AddLine(state, row.Location.Line, rowChain);
                            Walk(row.Result, state, rowChain);
                        }
                    });
                break;

            default:
                foreach (var child in HirWalk.Children(node))
                    Walk(child, state, chain);
                break;
        }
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
        var outcomeChain = Extend(chain, site, outcomeId);
        Walk(block, state, outcomeChain);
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
            var outcomes = site.Outcomes
                .Select(o =>
                {
                    var outcomeChain = Extend(chain, site, o.OutcomeId);
                    var taken = ReachOf(state, outcomeChain, location.Line);
                    return new OutcomeCoverage(OutcomeKey.At(site.Location, site.Kind, o.OutcomeId), taken.Evidence)
                    {
                        ObligationEvidence = taken.ObligationEvidence,
                        FailedRows = taken.Failed == 0 ? [] :
                            [.. Reaching(state, outcomeChain, location.Line).Where(r => r.Failed).Select(r => r.Row)],
                        ThroughCallers = ThroughCallers(state, outcomeChain, location.Line, taken.Evidence),
                    };
                })
                .ToList();
            state.Lines.AddBranchLine(location.Line, reach, outcomes);
        }
        else
        {
            state.Lines.AddLine(location.Line, reach);
        }
        walkOutcomes(site, chain);
    }

    private static List<Step> Extend(List<Step> chain, EmittedBranchSite? site, int outcomeId)
    {
        if (site is null) return chain;
        return new List<Step>(chain) { new(OutcomeKey.At(site.Location, site.Kind, outcomeId)) };
    }

    private static bool Exits(BoundBlock block, WalkState state) =>
        Coverage.EmittedArms.Exits(block, match => MatchSite(match, state));

    private static EmittedBranchSite? MatchSite(BoundMatch match, WalkState state) =>
        state.SiteByLocation.GetValueOrDefault((match.Location.Line, match.Location.Column, BranchSiteKind.Match));
}
