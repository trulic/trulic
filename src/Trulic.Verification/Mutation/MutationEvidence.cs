using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Mutation;

internal static class MutationEvidence
{
    internal static DocMutationVariant Of(MutationVariantResult result, (string Op, string Edit, int Occurrence) identity,
        ParsedModule original)
    {
        var assessment = result.EquivalenceAssessment;
        var sampling = assessment?.Sampling;
        var sample = sampling is null ? null : new DocSamplingEvidence(sampling.Seed, sampling.Requested, sampling.Attempted,
            sampling.Compared, sampling.Excluded, sampling.Lost, sampling.RequiredBoundaryCases, sampling.BoundariesComplete,
            sampling.BoundaryInputs ?? [], sampling.InputDigest ?? "", sampling.ParameterDomains ?? [],
            sampling.Limitation, sampling.ProverDiagnosticCode, sampling.ProverCause);
        return new(result.Variant.TargetFqn, Owners(original, result.Variant), identity.Op, identity.Edit, identity.Occurrence,
            Verdict(result.Outcome), assessment?.Verdict switch
            {
                EquivalenceVerdict.Proved => DocEquivalenceVerdict.Proved,
                EquivalenceVerdict.EquivalentBySampling => DocEquivalenceVerdict.EquivalentBySampling,
                EquivalenceVerdict.Disproved => DocEquivalenceVerdict.Disproved,
                EquivalenceVerdict.Refused => DocEquivalenceVerdict.Refused,
                null => null,
                _ => throw new ArgumentOutOfRangeException(nameof(result)),
            }, assessment?.DiagnosticCode, assessment?.Cause, assessment?.Witness, assessment?.Row, sample, result.OracleRowCount, result.DisqualifiedRowCount,
            result.ExecutedRowCount, result.SiteReached, result.CountsInDenominator,
            assessment?.EvidenceKind switch
            {
                EquivalenceEvidenceKind.DistinguishedAtInput => DocComparisonEvidence.DistinguishedAtInput,
                EquivalenceEvidenceKind.SampledEquivalent => DocComparisonEvidence.SampledEquivalent,
                EquivalenceEvidenceKind.Inconclusive => DocComparisonEvidence.Inconclusive,
                EquivalenceEvidenceKind.OperationalLoss => DocComparisonEvidence.OperationalLoss,
                null => null,
                _ => throw new ArgumentOutOfRangeException(nameof(result)),
            },
            Outcome(assessment?.Observation?.Original), Outcome(assessment?.Observation?.Variant),
            assessment?.Observation?.ComparedInput.Select(value => new DocMutationInputValue(value.Name, value.Display)).ToArray(),
            assessment?.Observation?.VariantRejectionDisplay)
        {
            CaughtBy = result.FailedRows.Count == 0 ? null : result.FailedRows
                .Select(row => new DocEvidenceReference(row.Target, row.Entry, DocEvidenceReferenceKind.Row)).ToArray(),
        };
    }

    private static DocMutationOutcomeKind? Outcome(EquivalenceOutcomeKind? outcome) => outcome switch
    {
        EquivalenceOutcomeKind.Returned => DocMutationOutcomeKind.Returned,
        EquivalenceOutcomeKind.Rejected => DocMutationOutcomeKind.Rejected,
        EquivalenceOutcomeKind.Faulted => DocMutationOutcomeKind.Faulted,
        EquivalenceOutcomeKind.Unknown => DocMutationOutcomeKind.Unknown,
        null => null,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
    };

    internal static DocMutationVerdict Verdict(MutationVariantOutcome outcome) => outcome switch
    {
        MutationVariantOutcome.DistinguishedByRowFailure => DocMutationVerdict.DistinguishedByRowFailure,
        MutationVariantOutcome.DistinguishedByDefect => DocMutationVerdict.DistinguishedByDefect,
        MutationVariantOutcome.DistinguishedByAnalysis => DocMutationVerdict.DistinguishedByAnalysis,
        MutationVariantOutcome.DistinguishedByProof => DocMutationVerdict.DistinguishedByProof,
        MutationVariantOutcome.Indistinguishable => DocMutationVerdict.Indistinguishable,
        MutationVariantOutcome.NoIndependentOracle => DocMutationVerdict.NoIndependentOracle,
        MutationVariantOutcome.Unassessed => DocMutationVerdict.Unassessed,
        MutationVariantOutcome.EquivalentProved => DocMutationVerdict.EquivalentProved,
        MutationVariantOutcome.EquivalentBySampling => DocMutationVerdict.EquivalentBySampling,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
    };

    internal static string[] Owners(ParsedModule module, MutationVariant variant)
    {
        if (variant.SubjectKind is MutationSubjectKind.Function or MutationSubjectKind.Unknown) return [variant.TargetFqn];
        var hir = HirBinder.Bind(module, [module]);
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var owner in BoundCheckOwner.Of(hir).Where(owner => owner.IsCheckedType
            && CheckOwners.DeclarationTarget(owner.Target) == variant.TargetFqn))
            if (owner.Checks.SelectMany(check => new BoundNode[] { check.Condition, check.Rejects })
                .Any(root => HirWalk.DescendantsAndSelf(root).Any(node => node.Location == variant.Location)))
                targets.Add(owner.Target);
        foreach (var owner in BoundTransitionOwner.Of(hir).Where(owner => owner.Host == variant.TargetFqn))
        {
            if (owner.Command?.Location == variant.Location || owner.Facts?.Location == variant.Location
                || owner.Arrows.Any(arrow => arrow.Location == variant.Location)
                || (owner.Lent?.Clauses is { } clauses && HirWalk.DescendantsAndSelf(clauses).Any(node => node.Location == variant.Location))
                || (owner.Command is { } command && HirWalk.DescendantsAndSelf(command).Any(node => node.Location == variant.Location))
                || (owner.Facts is { } facts && HirWalk.DescendantsAndSelf(facts).Any(node => node.Location == variant.Location))
                || ((owner.Facts is not null || owner.Command?.Arrows.Any(arrow => arrow.FromInit) == true)
                    && owner.Block.InitRecord is { } initRecord
                    && initRecord.Any(init => HirWalk.DescendantsAndSelf(init).Any(node => node.Location == variant.Location))))
                targets.Add(owner.Target);
        }
        return targets.Count == 0 ? [variant.TargetFqn] : targets.OrderBy(target => target, StringComparer.Ordinal).ToArray();
    }
}
