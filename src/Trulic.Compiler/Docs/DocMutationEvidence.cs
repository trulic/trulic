using System.ComponentModel;

namespace Trulic.Compiler.Docs;

public enum DocMutationVerdict
{
    DistinguishedByRowFailure, DistinguishedByDefect, DistinguishedByAnalysis, DistinguishedByProof,
    Indistinguishable, NoIndependentOracle, Unassessed, EquivalentProved, EquivalentBySampling,
}

public enum DocEquivalenceVerdict { Proved, EquivalentBySampling, Disproved, Refused }

/// <summary>Omitted when the run stored no comparison evidence kind.</summary>
public enum DocComparisonEvidence
{
    /// <summary>The whole subjects differed at an input from a predicate or sampled disproof.</summary>
    [Description("The whole subjects differed at an input from a predicate or sampled disproof.")]
    DistinguishedAtInput,
    /// <summary>Sampling compared whole-subject outcomes and found agreement.</summary>
    [Description("Sampling compared whole-subject outcomes and found agreement.")]
    SampledEquivalent,
    /// <summary>Whole-subject comparison ran but did not decide equivalence.</summary>
    [Description("Whole-subject comparison ran but did not decide equivalence.")]
    Inconclusive,
    /// <summary>A resource failure stopped comparison, possibly before any input was compared.</summary>
    [Description("A resource failure stopped comparison, possibly before any input was compared.")]
    OperationalLoss,
}

public enum DocMutationOutcomeKind { Returned, Rejected, Faulted, Unknown }

public sealed record DocMutationInputValue(string Name, [property: DocNonEmptyText] string Display);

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
    int OracleRows = 0, int DisqualifiedRows = 0, int ExecutedRows = 0, bool SiteReached = false, bool InDenominator = false,
    [property: Description("Omitted when the run stored no comparison evidence kind.")]
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    DocComparisonEvidence? Comparison = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    [property: Description("The outcome kind observed from the original subject at the compared input.")]
    DocMutationOutcomeKind? OriginalOutcome = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    [property: Description("The outcome kind observed from the variant at the compared input.")]
    DocMutationOutcomeKind? VariantOutcome = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    [property: Description("The input values used for the stored whole-subject comparison.")]
    IReadOnlyList<DocMutationInputValue>? ComparedInput = null,
    [property: DocNonEmptyText]
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    [property: Description("Display text for the variant rejection; omitted for another outcome kind.")]
    string? VariantRejectionDisplay = null);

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

    /// <summary>The variant count and the verdicts that hold a variant, or
    /// "no variants" (#1280, #1382). The editor's hover reads it too.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Summary => Variants == 0 ? "no variants"
        : $"{Variants} variants · " + DocBuckets.Nonzero((ByRow, "by rows"), (ByDefect, "by defect"), (ByAnalysis, "by analysis"),
            (ByProof, "by proof"), (EquivalentZ3, "equivalent (Z3)"), (EquivalentSampled, "equivalent (Sampled)"),
            (Survivors, "survivors"), (NoIndependentOracle, "no independent oracle"), (Unassessed, "unassessed"));
}
