using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Trulic.Compiler.Docs;

public enum DocCoverageKind { ByExample, ByProofOnly, SampledOnly, UnverifiedOnly, Dead, None }
public sealed record DocEvidenceReference(
    [property: Description("The original recorded row or claim host, paired with entry and kind; a transition claim names its host declaration, not the command that receives coverage credit.")]
    string Target,
    string Entry,
    DocEvidenceReferenceKind Kind)
{
    [DocOptional]
    [Description("A protected example or claim reached this outcome. The guide withholds its host and entry.")]
    public bool? Protected { get; init; }

    [JsonIgnore]
    internal string ProtectedLabel => Kind switch
    {
        DocEvidenceReferenceKind.Row => "Protected example",
        DocEvidenceReferenceKind.Proof => "Protected proof",
        _ => "Protected sample",
    };
}

[JsonConverter(typeof(DocEnumConverter<DocEvidenceReferenceKind>))]
public enum DocEvidenceReferenceKind { Proof, Row, Sampled }
public sealed record DocOutcomeEvidence(DocOutcomeId Id,
    [property: Description("The strongest evidence that reached the outcome. A row that ran counts, whatever its result.")]
    DocCoverageKind Evidence, bool RequiresEvidence, IReadOnlyList<DocEvidenceReference> References)
{
    [Description("The evidence that meets the outcome obligation (`TRULIC3005`). A failed or unverified row meets none, so an outcome that only such rows reached is `UnverifiedOnly` here.")]
    public DocCoverageKind Obligation { get; init; } = Evidence;

    [DocOptional]
    [Description("The failed rows that reached the outcome. With an `Obligation` of `None` or `UnverifiedOnly`, a reference here means an example reached the outcome and failed.")]
    public IReadOnlyList<DocEvidenceReference> FailedBy { get; init; } = [];

    [JsonIgnore] internal bool Owed => RequiresEvidence && Obligation is DocCoverageKind.UnverifiedOnly or DocCoverageKind.None;
}
public sealed record DocCoverageCounts(int ByExample, int ByProofOnly, int SampledOnly, int UnverifiedOnly, int Dead, int None)
{
    public static DocCoverageCounts Of(IEnumerable<DocOutcomeEvidence> source)
    {
        var items = source.ToArray();
        int Count(DocCoverageKind kind) => items.Count(item => item.Evidence == kind);
        return new(Count(DocCoverageKind.ByExample), Count(DocCoverageKind.ByProofOnly), Count(DocCoverageKind.SampledOnly),
            Count(DocCoverageKind.UnverifiedOnly), Count(DocCoverageKind.Dead), Count(DocCoverageKind.None));
    }
    [JsonIgnore] public string Summary => DocBuckets.Nonzero((ByExample, "by rows"), (ByProofOnly, "by proof"), (SampledOnly, "sampled"),
        (UnverifiedOnly, "unverified"), (Dead, "dead"), (None, "without evidence"));
}

internal static class DocBuckets
{
    internal static string Nonzero(params (int Count, string Name)[] buckets) =>
        string.Join(" · ", buckets.Where(bucket => bucket.Count != 0).Select(bucket => $"{bucket.Count} {bucket.Name}"));
}

public sealed record DocOwnerEvidence(int Cc, DocCoverageCounts Coverage, DocMutationCounts? Mutation,
    IReadOnlyList<DocOutcomeEvidence> Outcomes, IReadOnlyList<DocMutationVariant>? Variants)
{
    [DocOptional]
    [Description("Counts for the measured declarations when the build skipped mutation analysis for other declarations.")]
    public DocMutationCounts? PartialMutation { get; init; }

    [JsonIgnore] public int PlainWithoutEvidence => Outcomes.Count(outcome => !outcome.RequiresEvidence && outcome.Evidence == DocCoverageKind.None);

    internal const string NoOutcomes = "no branch outcomes to cover";

    [JsonIgnore] public string CoverageSummary => (Outcomes.Count == 0 ? NoOutcomes
        : $"{Outcomes.Count} {(Outcomes.Count == 1 ? "outcome" : "outcomes")} · {Coverage.Summary}" + (PlainWithoutEvidence == 0 ? "" : $" ({PlainWithoutEvidence} plain; no row owed)"))
        + $" · CC {Cc}";
    [JsonIgnore] public string Summary => $"{CoverageSummary}; mutation: {DocMutationCounts.Describe(Mutation)}";
}
public sealed record DocEvidenceReport(IReadOnlyDictionary<string, DocOwnerEvidence> Owners,
    IReadOnlyDictionary<string, DocOwnerEvidence> Modules)
{
    public IReadOnlyDictionary<DocEvidenceReference, IReadOnlyList<DocOutcomeId>> Rows { get; init; } =
        new Dictionary<DocEvidenceReference, IReadOnlyList<DocOutcomeId>>();

    /// <summary>Per-source-state row citations for transition arrows (#1740), keyed by
    /// (target, arrow line, arrow column, source state).</summary>
    [JsonIgnore]
    public IReadOnlyDictionary<(string Target, int Line, int Column, string SourceState), IReadOnlyList<DocEvidenceReference>>? TransitionSources { get; init; }

    internal IReadOnlyDictionary<RouteSite, List<DocRouteExample>> Routes { get; init; } =
        new Dictionary<RouteSite, List<DocRouteExample>>();

    public DocOwnerEvidence Total()
    {
        var outcomes = Modules.Values.SelectMany(module => module.Outcomes).ToArray();
        var variants = Modules.Values.SelectMany(module => module.Variants ?? []).ToArray();
        return new(Modules.Values.Sum(module => module.Cc), DocCoverageCounts.Of(outcomes),
            DocMutationCounts.Total(Modules.Values), outcomes, variants);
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
    internal IReadOnlyList<DocEvidenceReference> At(string target, int line, int column, string? sourceState = null)
    {
        if (!Owners.TryGetValue(target, out var owner))
            return [];
        var all = owner.Outcomes.Where(outcome => outcome.Id.Line == line && outcome.Id.Column == column)
            .SelectMany(outcome => outcome.References).Distinct().ToArray();
        if (sourceState is null || TransitionSources is null)
            return all;
        var nonRow = all.Where(reference => reference.Kind != DocEvidenceReferenceKind.Row);
        var byState = TransitionSources.TryGetValue((target, line, column, sourceState), out var found)
            ? found
            : [];
        return nonRow.Concat(byState)
            .Distinct()
            .OrderBy(reference => reference.Target, StringComparer.Ordinal)
            .ThenBy(reference => reference.Entry, StringComparer.Ordinal)
            .ThenBy(reference => reference.Kind)
            .ToArray();
    }
}
