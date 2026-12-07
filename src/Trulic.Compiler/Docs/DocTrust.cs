using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Trulic.Compiler.Docs;

[JsonConverter(typeof(DocEnumConverter<TrustKind>))]
public enum TrustKind
{
    ExternReached,

    Refused,

    Sampled,

    ContextualDefault,

    SampledEquivalence,
}

public static class TrustKinds
{
    public static string Label(this TrustKind kind) => kind switch
    {
        TrustKind.ExternReached => "extern reached",
        TrustKind.Refused => "refused",
        TrustKind.Sampled => "sampled",
        TrustKind.ContextualDefault => "contextual default",
        TrustKind.SampledEquivalence => "sampled equivalence",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "not a trust kind"),
    };
}

public sealed record TrustEntry(
    [property: JsonPropertyOrder(0)]
    [property: Description("The source or measured evidence on which a green build rests. Sampled equivalence is evidence, not proof.")]
    TrustKind Kind,
    [property: JsonPropertyOrder(1)]
    [property: Description("The declaration in this module the entry is about.")]
    string Declaration,
    [property: JsonPropertyOrder(2)]
    [property: Description("The extern, claim, verify block or sampled mutation edit.")]
    string Subject,
    string? Reason)
{
    [JsonPropertyOrder(4)]
    [DocOptional]
    public DocMutationVariant? Mutation { get; init; }

    [JsonPropertyOrder(3)]
    [DocOptional]
    [Description("The trust basis, including sample counts, seed, boundary inputs and input digest for sampled equivalence.")]
    public string? Reason { get; init; } = string.IsNullOrWhiteSpace(Reason) ? null : Reason;
}

public sealed record ModuleTrustEntry(string Module, TrustEntry Entry);
