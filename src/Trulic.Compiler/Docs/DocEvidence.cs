using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Trulic.Compiler.Docs;

public enum DocCoverageKind { ByExample, ByProofOnly, SampledOnly, UnverifiedOnly, Dead, None }
public sealed record DocEvidenceReference(
    [property: Description("The original recorded row or claim host, paired with entry and kind; a transition claim names its host declaration, not the command that receives coverage credit.")]
    string Target,
    string Entry,
    DocEvidenceReferenceKind Kind);

/// <summary>What an evidence reference names: a claim Z3 proved, a verify
/// row, or a claim the sampler held. The members sort as their names do.</summary>
[JsonConverter(typeof(DocEnumConverter<DocEvidenceReferenceKind>))]
public enum DocEvidenceReferenceKind { Proof, Row, Sampled }
public sealed record DocOutcomeEvidence(DocOutcomeId Id,
    DocCoverageKind Evidence, bool RequiresEvidence, IReadOnlyList<DocEvidenceReference> References);
public sealed record DocCoverageCounts(int ByExample, int ByProofOnly, int SampledOnly, int UnverifiedOnly, int Dead, int None)
{
    public static DocCoverageCounts Of(IEnumerable<DocOutcomeEvidence> source)
    {
        var items = source.ToArray();
        int Count(DocCoverageKind kind) => items.Count(item => item.Evidence == kind);
        return new(Count(DocCoverageKind.ByExample), Count(DocCoverageKind.ByProofOnly), Count(DocCoverageKind.SampledOnly),
            Count(DocCoverageKind.UnverifiedOnly), Count(DocCoverageKind.Dead), Count(DocCoverageKind.None));
    }
    /// <summary>The buckets that hold an outcome, in this order; <c>docs.json</c> keeps every counter (#1382).</summary>
    [JsonIgnore] public string Summary => DocBuckets.Nonzero((ByExample, "by rows"), (ByProofOnly, "by proof"), (SampledOnly, "sampled"),
        (UnverifiedOnly, "unverified"), (Dead, "dead"), (None, "without evidence"));
}

/// <summary>How a page prints counts: a bucket with no member is not printed (#1382, #1280).</summary>
internal static class DocBuckets
{
    internal static string Nonzero(params (int Count, string Name)[] buckets) =>
        string.Join(" · ", buckets.Where(bucket => bucket.Count != 0).Select(bucket => $"{bucket.Count} {bucket.Name}"));
}

public sealed record DocOwnerEvidence(int Cc, DocCoverageCounts Coverage, DocMutationCounts? Mutation,
    IReadOnlyList<DocOutcomeEvidence> Outcomes, IReadOnlyList<DocMutationVariant>? Variants)
{
    [JsonIgnore] public int PlainWithoutEvidence => Outcomes.Count(outcome => !outcome.RequiresEvidence && outcome.Evidence == DocCoverageKind.None);

    /// <summary>The outcome count and its buckets, or "no decision" for an
    /// owner without an outcome, then CC. A plain outcome counts as without
    /// evidence, the last bucket, so its note follows that bucket.</summary>
    [JsonIgnore] public string CoverageSummary => (Outcomes.Count == 0 ? "no decision"
        : $"{Outcomes.Count} outcomes · {Coverage.Summary}" + (PlainWithoutEvidence == 0 ? "" : $" ({PlainWithoutEvidence} plain; no row owed)"))
        + $" · CC {Cc}";
    [JsonIgnore] public string Summary => $"{CoverageSummary}; mutation: {Mutation?.Summary ?? "not measured"}";
}
public sealed record DocEvidenceReport(IReadOnlyDictionary<string, DocOwnerEvidence> Owners,
    IReadOnlyDictionary<string, DocOwnerEvidence> Modules)
{
    /// <summary>The outcomes each verify row's subject took, sorted, under the
    /// row's recorded host and entry as a <see cref="DocEvidenceReferenceKind.Row"/>
    /// reference. A row the run did not run is not here.</summary>
    public IReadOnlyDictionary<DocEvidenceReference, IReadOnlyList<DocOutcomeId>> Rows { get; init; } =
        new Dictionary<DocEvidenceReference, IReadOnlyList<DocOutcomeId>>();

    public DocOwnerEvidence Total()
    {
        var outcomes = Modules.Values.SelectMany(module => module.Outcomes).ToArray();
        var variants = Modules.Values.SelectMany(module => module.Variants ?? []).ToArray();
        return new(Modules.Values.Sum(module => module.Cc), DocCoverageCounts.Of(outcomes),
            Modules.Values.Any(module => module.Mutation is null) ? null : DocMutationCounts.Of(variants), outcomes, variants);
    }
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    internal static void Write<T>(Utf8JsonWriter writer, string name, T value)
    {
        writer.WritePropertyName(name);
        JsonSerializer.Serialize(writer, value, JsonOptions);
    }
    internal IReadOnlyList<DocEvidenceReference> At(string target, int line, int column) =>
        Owners.TryGetValue(target, out var owner)
            ? owner.Outcomes.Where(outcome => outcome.Id.Line == line && outcome.Id.Column == column)
                .SelectMany(outcome => outcome.References).Distinct().ToArray() : [];
}
