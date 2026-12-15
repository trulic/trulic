using Trulic.Compiler.Analysis;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Syntax.Views;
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
        var redaction = new DocMutationRedaction(run.Modules);
        var complexities = DocOutcomeOwners.Complexities(run.Analysis ?? SemanticAnalyzer.Analyze(run.Modules, run.Config));
        foreach (var module in run.OwnModules)
        {
            var sourceOwners = DocOutcomeOwners.Of(module, ModuleAnalysis.Build(module, run.Modules))
                .Select(owner => owner with { Cc = DocOutcomeOwners.ComplexityOf(complexities, owner.Target) }).ToArray();
            var variants = mutations?.Values.SelectMany(entry => entry.Variants ?? [])
                .Where(variant => run.Modules.Where(candidate => variant.Subject.StartsWith(candidate.Name + ".", StringComparison.Ordinal))
                    .OrderByDescending(candidate => candidate.Name.Length).First().Name == module.Name)
                .Select(redaction.Shown).ToArray();
            foreach (var sourceOwner in sourceOwners)
            {
                var target = sourceOwner.Target;
                coverage.TryGetValue(target, out var measured);
                var outcomes = (measured?.Outcomes ?? []).Select(outcome => new DocOutcomeEvidence(
                    Id(target, outcome.Key), Kind(outcome.Evidence), outcome.RequiresEvidence,
                    References(measured!, outcome, claims))).ToArray();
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
                !complete || variants is null ? null : DocMutationCounts.Of(variants), moduleOutcomes, variants);
        }
        return new DocEvidenceReport(owners, modules) { Rows = Rows(run) };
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
