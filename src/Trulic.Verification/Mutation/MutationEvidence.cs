using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;
using Trulic.Compiler.Docs;

namespace Trulic.Verification.Mutation;

internal static class MutationEvidence
{
    internal static DocMutationVariant Of(MutationVariantResult result, (string Op, string Edit, int Occurrence) identity,
        ModuleDecl original)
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
            result.ExecutedRowCount, result.SiteReached, result.CountsInDenominator, assessment?.RowNote,
            assessment?.EvidenceKind switch
            {
                EquivalenceEvidenceKind.DistinguishedAtInput => DocComparisonEvidence.DistinguishedAtInput,
                EquivalenceEvidenceKind.SampledEquivalent => DocComparisonEvidence.SampledEquivalent,
                EquivalenceEvidenceKind.Inconclusive => DocComparisonEvidence.Inconclusive,
                EquivalenceEvidenceKind.OperationalLoss => DocComparisonEvidence.OperationalLoss,
                null => null,
                _ => throw new ArgumentOutOfRangeException(nameof(result)),
            },
            Outcome(assessment?.Observation?.Original), Outcome(assessment?.Observation?.Candidate),
            assessment?.Observation?.Input.Select(value => new DocMutationInputValue(value.Name, value.Display)).ToArray(),
            assessment?.Observation?.CandidateDisplay);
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

    internal static string[] Owners(ModuleDecl module, MutationVariant variant)
    {
        if (variant.SubjectKind is MutationSubjectKind.Function or MutationSubjectKind.Unknown) return [variant.TargetFqn];
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var function in CheckOwners.Functions(module).Where(function => function.IsCheckOwnerProjection
            && CheckOwners.DeclarationTarget(CheckOwners.Target(module, function)) == variant.TargetFqn))
            if (CodeRootEnumerator.Enumerate(module, function).Any(root => Walk(root.Node).Any(node => node.Location == variant.Location)))
                targets.Add(CheckOwners.Target(module, function));
        foreach (var owner in TransitionOwners.Of(module).Where(owner => owner.Host == variant.TargetFqn))
        {
            var declaration = TransitionClaims.Blocks(module).Single(block => ReferenceEquals(block.Transitions, owner.Block)).Declaration;
            var fields = declaration switch { ShapeDecl shape => shape.Fields, EntityDecl entity => entity.Fields, _ => [] };
            var block = owner.Block with
            {
                Entries = owner.Command is { } command ? [command] : [],
                Handles = owner.Facts is { } facts ? [facts] : [],
                InitRecord = owner.Command?.Arrows.Any(arrow => arrow.FromInit) == true ? owner.Block.InitRecord : null,
            };
            var roots = CodeRootEnumerator.TransitionRoots(module, LogicHasher.DeclName(declaration)!, fields, block);
            if (owner.Command?.Location == variant.Location || owner.Facts?.Location == variant.Location
                || owner.Arrows.Any(arrow => arrow.Location == variant.Location)
                || roots.Any(root => Walk(root.Node).Any(node => node.Location == variant.Location))) targets.Add(owner.Target);
        }
        return targets.Count == 0 ? [variant.TargetFqn] : targets.OrderBy(target => target, StringComparer.Ordinal).ToArray();
    }

    private static IEnumerable<AstNode> Walk(AstNode node)
    {
        yield return node;
        foreach (var child in AstWalk.Children(node))
        foreach (var nested in Walk(child)) yield return nested;
    }
}
