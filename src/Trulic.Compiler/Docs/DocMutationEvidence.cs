using System.ComponentModel;

namespace Trulic.Compiler.Docs;

public enum DocMutationVerdict
{
    DistinguishedByRowFailure, DistinguishedByDefect, DistinguishedByAnalysis, DistinguishedByProof,
    Indistinguishable, NoIndependentOracle, Unassessed, EquivalentProved, EquivalentBySampling,
}

public enum DocEquivalenceVerdict { Proved, EquivalentBySampling, Disproved, Refused }

public sealed record DocSamplingEvidence(
    ulong Seed, int Requested, int Attempted, int Compared, int Excluded, int Lost,
    int RequiredBoundaryCases, bool BoundariesComplete, IReadOnlyList<string> BoundaryInputs,
    [property: DocPattern("^[0-9a-f]{64}$")] string InputDigest, IReadOnlyList<string> ParameterDomains,
    string? Limitation, string? ProverDiagnosticCode, string? ProverCause)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Summary => $"seed {Seed}; {Compared} compared of {Attempted}/{Requested} attempted; {Excluded} excluded; {Lost} lost; "
        + $"{RequiredBoundaryCases} required boundary cases; inputs: {string.Join("; ", BoundaryInputs)}; input SHA-256 {InputDigest}";
}

public sealed record DocMutationVariant(
    string Subject,
    [property: Description("Canonical executable owner identities. Checked declarations use check: targets; legal same-named functions remain separate. Commands and fact groups use their own targets.")]
    IReadOnlyList<string> Owners,
    string Op, string Edit, [property: DocRange(1)] int Occurrence, DocMutationVerdict Verdict,
    DocEquivalenceVerdict? Equivalence, string? DiagnosticCode, string? Cause,
    string? Witness, string? Row, DocSamplingEvidence? Sampling,
    int OracleRows = 0, int DisqualifiedRows = 0, int ExecutedRows = 0, bool SiteReached = false, bool InDenominator = false, string? RowNote = null);

public sealed record DocMutationCounts(
    int Variants, int ByRow, int ByDefect, int ByAnalysis, int ByProof, int EquivalentZ3,
    int EquivalentSampled, int Survivors, int NoIndependentOracle, int Unassessed)
{
    public static DocMutationCounts Of(IEnumerable<DocMutationVariant> source)
    {
        var variants = source.ToArray();
        int Count(DocMutationVerdict verdict) => variants.Count(variant => variant.Verdict == verdict);
        return new(variants.Length, Count(DocMutationVerdict.DistinguishedByRowFailure), Count(DocMutationVerdict.DistinguishedByDefect),
            Count(DocMutationVerdict.DistinguishedByAnalysis), Count(DocMutationVerdict.DistinguishedByProof),
            Count(DocMutationVerdict.EquivalentProved), Count(DocMutationVerdict.EquivalentBySampling),
            Count(DocMutationVerdict.Indistinguishable), Count(DocMutationVerdict.NoIndependentOracle), Count(DocMutationVerdict.Unassessed));
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string Summary => Variants == 0 ? "no variants"
        : $"{Variants} variants · {ByRow} by rows · {ByDefect} by defect · {ByAnalysis} by analysis · {ByProof} by proof · {EquivalentZ3} equivalent (Z3) · {EquivalentSampled} equivalent (Sampled)"
            + (Survivors > 0 ? $" · {Survivors} survivors" : "")
            + (NoIndependentOracle > 0 ? $" · {NoIndependentOracle} no independent oracle" : "")
            + (Unassessed > 0 ? $" · {Unassessed} unassessed" : "");
}
