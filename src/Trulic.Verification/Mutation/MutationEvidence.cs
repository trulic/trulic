using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Mutation;
using Trulic.Compiler.Ast;
using Trulic.Compiler.CodeGen;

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
            result.ExecutedRowCount, result.SiteReached, result.CountsInDenominator, assessment?.RowNote);
    }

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

    private static string[] Owners(ModuleDecl module, MutationVariant variant)
    {
        if (variant.SubjectKind is MutationSubjectKind.Function or MutationSubjectKind.Unknown) return [variant.TargetFqn];
        var targets = new HashSet<string>(StringComparer.Ordinal);
        foreach (var function in CheckOwners.Functions(module).Where(function => function.IsCheckOwnerProjection))
            if (function.Checks.Any(check => Walk(check).Any(node => node.Location == variant.Location)))
                targets.Add(CheckOwners.Target(module, function));
        foreach (var owner in TransitionOwners.Of(module).Where(owner => owner.Host == variant.TargetFqn))
        {
            var nodes = owner.Command is { } command ? Walk(command) : Walk(owner.Facts!);
            if (nodes.Any(node => node.Location == variant.Location)
                || owner.Arrows.Any(arrow => Walk(arrow).Any(node => node.Location == variant.Location))) targets.Add(owner.Target);
            if (owner.Command?.Arrows.Any(arrow => arrow.FromInit) == true && owner.Block.InitRecord is { } init
                && init.Any(field => Walk(field).Any(node => node.Location == variant.Location))) targets.Add(owner.Target);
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
