using Trulic.Compiler.Analysis;
using Trulic.Runtime.Internal.Verification;
using Trulic.Verification.VerificationPolicy;
using VerificationState = Trulic.Verification.VerificationState;
using RouteVerdict = Trulic.Verification.VerificationPolicy.RouteResult.Variants;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax.Views;
using Trulic.Compiler.Lowering;
using Trulic.Verification.Coverage;
using Trulic.Verification.Mutation;

namespace Trulic.Verification;

internal static class DocEvidenceEntries
{
    internal static DocEvidenceReport From(
        VerifyRun run,
        IReadOnlyDictionary<string, MutationRatchet.Entry>? mutations,
        IReadOnlyList<FunctionCoverage>? precomputedCoverage = null)
    {
        var owners = new SortedDictionary<string, DocOwnerEvidence>(StringComparer.Ordinal);
        var modules = new SortedDictionary<string, DocOwnerEvidence>(StringComparer.Ordinal);
        var coverage = (precomputedCoverage ?? TrulicCoverage.Compute(run)).ToDictionary(owner => owner.Target, StringComparer.Ordinal);
        var claims = TrulicCoverage.ClaimCredits(run);
        var redaction = mutations is null ? null : new DocMutationRedaction(run.Modules, run.Analysis?.Bound);
        var verified = run.Results.Where(RowOutcomes.Ran)
            .GroupBy(row => new DocEvidenceReference(row.TargetFunction, row.EntryName, DocEvidenceReferenceKind.Row))
            .Where(group => group.Count() == 1 && group.First().State == VerificationState.Verified)
            .Select(group => group.Key).ToHashSet();
        var complexities = DocOutcomeOwners.Complexities(run.Analysis ?? SemanticAnalyzer.Analyze(run.Modules, run.Config));
        foreach (var module in run.OwnModules)
        {
            var sourceOwners = DocOutcomeOwners.Of(module, run.Analysis?.Analyses?.TryFor(module) ?? ModuleAnalysis.Build(module, run.Modules))
                .Select(owner => owner with { Cc = DocOutcomeOwners.ComplexityOf(complexities, owner.Target) }).ToArray();
            var variants = mutations?.Values.SelectMany(entry => entry.Variants ?? [])
                .Where(variant => run.Modules.Where(candidate => variant.Subject.StartsWith(candidate.Name + ".", StringComparison.Ordinal))
                    .OrderByDescending(candidate => candidate.Name.Length).First().Name == module.Name)
                .Select(variant => redaction!.Shown(variant, verified)).ToArray();
            foreach (var sourceOwner in sourceOwners)
            {
                var target = sourceOwner.Target;
                coverage.TryGetValue(target, out var measured);
                var outcomes = (measured?.Outcomes ?? []).Select(outcome => new DocOutcomeEvidence(
                    Id(target, outcome.Key), Kind(outcome.Evidence), outcome.RequiresEvidence,
                    References(measured!, outcome, claims))
                {
                    Obligation = Kind(outcome.ObligationEvidence),
                    FailedBy = [.. outcome.FailedRows
                        .Select(row => new DocEvidenceReference(row.TargetFunction, row.EntryName, DocEvidenceReferenceKind.Row))
                        .Distinct().OrderBy(reference => reference.Target, StringComparer.Ordinal)
                        .ThenBy(reference => reference.Entry, StringComparer.Ordinal)],
                }).ToArray();
                var owned = mutations?.ContainsKey(sourceOwner.Declaration) == true
                    ? variants!.Where(variant => variant.Owners.Contains(target, StringComparer.Ordinal)).ToArray() : null;
                owners[target] = new DocOwnerEvidence(sourceOwner.Cc, DocCoverageCounts.Of(outcomes),
                    owned is null ? null : DocMutationCounts.Of(owned), outcomes, owned);
            }
            var moduleOutcomes = sourceOwners.SelectMany(owner => owners[owner.Target].Outcomes).ToArray();
            var complete = mutations is not null
                && module.SyntaxTree is { } tree
                && ModuleSyntax.Of(tree) is { } syntax
                && syntax.Declarations
                    .Where(declaration => declaration is FunctionDeclarationSyntax or ShapeDeclarationSyntax
                        or EntityDeclarationSyntax or UnionDeclarationSyntax or EnumDeclarationSyntax
                        or ErrorDeclarationSyntax or TraitDeclarationSyntax or TypeAliasDeclarationSyntax)
                    .Select(declaration => declaration.Name)
                    .OfType<string>()
                    .All(name => mutations.ContainsKey(module.Name + "." + name));
            modules[module.Name] = new DocOwnerEvidence(sourceOwners.Sum(owner => owner.Cc), DocCoverageCounts.Of(moduleOutcomes),
                !complete || variants is null ? null : DocMutationCounts.Of(variants), moduleOutcomes, variants)
            {
                PartialMutation = !complete && variants is { Length: > 0 } ? DocMutationCounts.Of(variants) : null,
            };
        }
        var routes = new Dictionary<RouteSite, List<DocRouteExample>>();
        var transitionSources = BuildTransitionSources(run, coverage, routes);
        return new DocEvidenceReport(owners, modules)
        {
            Rows = Rows(run),
            TransitionSources = transitionSources,
            Routes = routes,
        };
    }

    private static Dictionary<(string Target, int Line, int Column, string SourceState), IReadOnlyList<DocEvidenceReference>> BuildTransitionSources(
        VerifyRun run,
        IReadOnlyDictionary<string, FunctionCoverage> coverage,
        Dictionary<RouteSite, List<DocRouteExample>> routes)
    {
        // Map each transition host declaration ("Module.Decl") to its governed target field (null for unions).
        var targetFields = new Dictionary<string, string?>(StringComparer.Ordinal);
        var creationTargets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var module in run.Modules)
        {
            if (module.SyntaxTree is not { } tree || ModuleSyntax.Of(tree) is not { } syntax)
                continue;
            foreach (var decl in syntax.Declarations)
            {
                if (decl is RecordDeclarationSyntax { Name: { } rName, Transitions: { } rt })
                {
                    var declKey = module.Name + "." + rName;
                    targetFields[declKey] = rt.TargetField;
                    foreach (var entry in rt.Entries.Where(e => e.IsCreation && e.Name is not null))
                        creationTargets.Add(TransitionOwners.CommandTarget(declKey, rt, entry));
                }
                else if (decl is UnionDeclarationSyntax { Name: { } uName, Transitions: { } ut })
                {
                    var declKey = module.Name + "." + uName;
                    targetFields[declKey] = null;
                    foreach (var entry in ut.Entries.Where(e => e.IsCreation && e.Name is not null))
                        creationTargets.Add(TransitionOwners.CommandTarget(declKey, ut, entry));
                }
            }
        }

        var map = new Dictionary<(string Target, int Line, int Column, string SourceState), HashSet<DocEvidenceReference>>();
        foreach (var (target, owner) in coverage)
        {
            var lastDot = target.LastIndexOf('.');
            if (lastDot <= 0)
                continue;
            var ownerDecl = target.Substring(0, lastDot);
            if (!targetFields.TryGetValue(ownerDecl, out var targetField))
                continue;
            var isCreation = creationTargets.Contains(target);

            foreach (var (row, calls) in owner.Runs)
            {
                var reference = new DocEvidenceReference(row.TargetFunction, row.EntryName, DocEvidenceReferenceKind.Row);
                var subject = DocClaimStatusMap.SubjectCall(row, null);
                foreach (var (call, took) in calls)
                {
                    string? sourceState;
                    if (isCreation || call.AbsentReceiver && target.Contains(".handles:", StringComparison.Ordinal))
                    {
                        sourceState = DocTransitionGraph.Entry;
                    }
                    else if (targetField is null)
                    {
                        sourceState = call.ReceiverCase;
                    }
                    else
                    {
                        sourceState = call.ReceiverFieldCases is not null
                            && call.ReceiverFieldCases.TryGetValue(targetField, out var fieldState)
                                ? fieldState
                                : null;
                    }
                    if (sourceState is null)
                        continue;

                    foreach (var key in took)
                    {
                        if (key.Kind != BranchSiteKind.Arrow)
                            continue;
                        var slot = (target, key.Line, key.Column, sourceState);
                        if (!map.TryGetValue(slot, out var set))
                            map[slot] = set = [];
                        set.Add(reference);
                        var site = new RouteSite(target, key.Line, key.Column, sourceState);
                        if (!routes.TryGetValue(site, out var examples)) routes[site] = examples = [];
                        // The union selects the arrow before the shape checks the command.
                        var command = call.Parent >= 0 && subject?.Function.EndsWith(target[lastDot..], StringComparison.Ordinal) == true
                            ? subject : call;
                        var exit = command.Exit switch
                        {
                            CallExit.Returned when subject?.Exit == CallExit.Rejected && call.Parent < 0
                                && target.Contains(".handles:", StringComparison.Ordinal) => RouteExit.RolledBack,
                            CallExit.Returned => RouteExit.Returned,
                            CallExit.Rejected => RouteExit.Rejected,
                            _ => RouteExit.Unknown,
                        };
                        var kind = row.State.ToPolicy().RouteEvidence(exit) switch
                        {
                            RouteVerdict.Verified => DocRouteResult.Verified,
                            RouteVerdict.VerifiedRejection => DocRouteResult.VerifiedRejection,
                            RouteVerdict.RolledBack => DocRouteResult.RolledBack,
                            RouteVerdict.Failed => DocRouteResult.Failed,
                            RouteVerdict.Unverified => DocRouteResult.Unverified,
                            _ => throw new InvalidOperationException(),
                        };
                        var example = new DocRouteExample(reference, kind);
                        if (!examples.Contains(example)) examples.Add(example);
                    }
                }
            }
        }

        return map.ToDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<DocEvidenceReference>)kv.Value
                .OrderBy(r => r.Target, StringComparer.Ordinal)
                .ThenBy(r => r.Entry, StringComparer.Ordinal)
                .ThenBy(r => r.Kind)
                .ToArray());
    }

    private static Dictionary<DocEvidenceReference, IReadOnlyList<DocOutcomeId>> Rows(VerifyRun run)
    {
        var rows = new Dictionary<DocEvidenceReference, IReadOnlyList<DocOutcomeId>>();
        var repeated = new HashSet<DocEvidenceReference>();
        foreach (var row in RowOutcomes.Of(run.Results, run.BranchTables))
        {
            var key = new DocEvidenceReference(row.Row.TargetFunction, row.Row.EntryName, DocEvidenceReferenceKind.Row);
            var credited = TrulicCoverage.SubjectCalls(row.Row);
            var calls = row.Row.Calls ?? [];
            var taken = DocOutcomeId.Sorted(Enumerable.Range(0, Math.Min(calls.Count, row.CallTaken.Count))
                .Where(call => credited[call])
                .SelectMany(call => row.CallTaken[call].Select(outcome => Id(calls[call].Function, outcome)))
                .Distinct());
            if (!rows.TryAdd(key, taken))
                repeated.Add(key);
        }
        foreach (var key in repeated)
            rows.Remove(key);
        return rows;
    }

    private static DocOutcomeId Id(string owner, OutcomeKey key) => new(owner, key.Line, key.Column, key.Kind, key.OutcomeId);

    private static DocEvidenceReference[] References(FunctionCoverage owner, OutcomeCoverage outcome,
        IReadOnlyList<ClaimCredit> claims)
    {
        var rows = owner.Runs.Where(run => run.Calls.Any(call => call.Took.Contains(outcome.Key)))
            .Select(run => new DocEvidenceReference(run.Row.TargetFunction, run.Row.EntryName, DocEvidenceReferenceKind.Row));
        var proven = claims.Where(claim => claim.Target == owner.Target && claim.Reached?.Contains(outcome.Key) == true)
            .Select(claim => new DocEvidenceReference(claim.ClaimTarget, claim.Name, claim.Sampled ? DocEvidenceReferenceKind.Sampled : DocEvidenceReferenceKind.Proof));
        return rows.Concat(proven).Distinct().OrderBy(reference => reference.Target, StringComparer.Ordinal)
            .ThenBy(reference => reference.Entry, StringComparer.Ordinal).ThenBy(reference => reference.Kind).ToArray();
    }

    internal static DocCoverageKind Kind(CoverageEvidence evidence) => evidence switch
    {
        CoverageEvidence.ByExample => DocCoverageKind.ByExample,
        CoverageEvidence.ByProofOnly => DocCoverageKind.ByProofOnly,
        CoverageEvidence.SampledOnly => DocCoverageKind.SampledOnly,
        CoverageEvidence.UnverifiedOnly => DocCoverageKind.UnverifiedOnly,
        CoverageEvidence.Dead => DocCoverageKind.Dead,
        CoverageEvidence.None => DocCoverageKind.None,
        _ => throw new ArgumentOutOfRangeException(nameof(evidence)),
    };
}
