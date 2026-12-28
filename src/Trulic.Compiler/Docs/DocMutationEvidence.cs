using System.ComponentModel;

namespace Trulic.Compiler.Docs;

public enum DocMutationVerdict
{
    DistinguishedByRowFailure, DistinguishedByDefect, DistinguishedByAnalysis, DistinguishedByProof,
    Indistinguishable, NoIndependentOracle, Unassessed, EquivalentProved, EquivalentByExhaustion,
}

public enum DocEquivalenceVerdict { Proved, EquivalentByExhaustion, Disproved, Refused }

public enum DocComparisonEvidence
{
    [Description("The whole subjects differed at an input from a predicate or sampled disproof.")]
    DistinguishedAtInput,
    [Description("Sampling compared whole-subject outcomes and found agreement.")]
    NoDifferenceFound,
    [Description("Whole-subject comparison ran but did not decide equivalence.")]
    Inconclusive,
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
    [property: Description("Canonical executable owner identities. Checked declarations use check: targets. Commands and fact groups use their own targets. The list is empty when no executable owner uses the edited expression.")]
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
    string? VariantRejectionDisplay = null)
{
    internal string? Draft => Row is null || Row.Contains(DocRedaction.Placeholder) ? null : Syntax.RowDraft.Of(Row);

    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    [Description("Examples that passed on the original and failed against this exact variant. A proposed row is never evidence.")]
    public IReadOnlyList<DocEvidenceReference>? CaughtBy { get; init; }
}

public sealed record DocMutationCounts(
    int Variants, int ByRow, int ByDefect, int ByAnalysis, int ByProof, int EquivalentZ3,
    int EquivalentExhaustive, int Survivors, int NoIndependentOracle, int Unassessed)
{
    internal static string Describe(DocMutationCounts? counts)
    {
        if (counts is null) return "Not measured";
        if (counts.Variants == 0) return "No changes tested";
        return (counts.Variants == 1 ? "1 change" : $"{counts.Variants} changes") + " · " +
            DocBuckets.Nonzero((counts.ByRow, "caught by examples"), (counts.ByDefect, "caused runtime errors"),
                (counts.ByAnalysis, "rejected by the compiler"), (counts.ByProof, "affected verified claims"),
                (counts.EquivalentZ3, "proved equivalent"), (counts.EquivalentExhaustive, "equivalent on all inputs"),
                (counts.Survivors, "missed"), (counts.NoIndependentOracle, "without independent examples"),
                (counts.Unassessed, "incomplete"));
    }

    internal static DocMutationCounts? Total(IEnumerable<DocOwnerEvidence> owners)
    {
        var counts = owners.Select(o => o.Mutation).ToArray();
        if (counts.Any(c => c is null)) return null;
        return new(counts.Sum(c => c!.Variants), counts.Sum(c => c!.ByRow), counts.Sum(c => c!.ByDefect),
            counts.Sum(c => c!.ByAnalysis), counts.Sum(c => c!.ByProof), counts.Sum(c => c!.EquivalentZ3),
            counts.Sum(c => c!.EquivalentExhaustive), counts.Sum(c => c!.Survivors),
            counts.Sum(c => c!.NoIndependentOracle), counts.Sum(c => c!.Unassessed));
    }

    public static DocMutationCounts Of(IEnumerable<DocMutationVariant> source)
    {
        var variants = source.ToArray();
        int Count(DocMutationVerdict verdict) => variants.Count(variant => variant.Verdict == verdict);
        return new(variants.Length, Count(DocMutationVerdict.DistinguishedByRowFailure), Count(DocMutationVerdict.DistinguishedByDefect),
            Count(DocMutationVerdict.DistinguishedByAnalysis), Count(DocMutationVerdict.DistinguishedByProof),
            Count(DocMutationVerdict.EquivalentProved), Count(DocMutationVerdict.EquivalentByExhaustion),
            Count(DocMutationVerdict.Indistinguishable), Count(DocMutationVerdict.NoIndependentOracle), Count(DocMutationVerdict.Unassessed));
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public string Summary => Variants == 0 ? "no variants"
        : $"{Variants} variants · " + DocBuckets.Nonzero((ByRow, "by rows"), (ByDefect, "by defect"), (ByAnalysis, "by analysis"),
            (ByProof, "by proof"), (EquivalentZ3, "equivalent (Z3)"), (EquivalentExhaustive, "equivalent (exhaustive)"),
            (Survivors, "survivors"), (NoIndependentOracle, "no independent oracle"), (Unassessed, "unassessed"));
}
