using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Trulic.Compiler.Docs;

/// <summary>The kinds of <see cref="TrustEntry"/>, in the order a report lists them (#1047).</summary>
[JsonConverter(typeof(DocEnumConverter<TrustKind>))]
public enum TrustKind
{
    /// <summary>An <c>extern</c> a function's call graph reaches, one entry per extern; the reason is the extern's <c>because</c> text.</summary>
    ExternReached,

    /// <summary>A forall claim that Z3 and the sampler both refused; the reason is the refusal.</summary>
    Refused,

    /// <summary>A forall claim that Z3 refused and the sampler held: evidence, not proof.</summary>
    Sampled,

    /// <summary>A verify block of a contextual function whose rows observe a canonical capability default.</summary>
    ContextualDefault,

    /// <summary>A mutation equivalence supported by deterministic sampling.</summary>
    SampledEquivalence,
}

/// <summary>What a page shows of a <see cref="TrustKind"/>.</summary>
public static class TrustKinds
{
    /// <summary>The words a page shows for <paramref name="kind"/>.</summary>
    public static string Label(this TrustKind kind) => kind switch
    {
        TrustKind.ExternReached => "extern reached",
        TrustKind.Refused => "refused",
        TrustKind.Sampled => "sampled",
        TrustKind.ContextualDefault => "contextual default",
        TrustKind.SampledEquivalence => "sampled equivalence",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "not a trust kind"),
    };

    /// <summary>The name <c>docs.json</c> and the page's filter use for <paramref name="kind"/>: <c>externReached</c>.</summary>
    public static string Name(this TrustKind kind) =>
        JsonNamingPolicy.CamelCase.ConvertName(kind.ToString());
}

/// <summary>
/// One thing a module's claims rest on (#1047): what a reader trusts when the
/// module reads as green.
/// </summary>
/// <param name="Kind">What the entry rests on.</param>
/// <param name="Declaration">The declaration in the module the entry is about.</param>
/// <param name="Subject">What it rests on: the extern reached, the claim or verify block, or the sampled mutation edit.</param>
/// <param name="Reason">Why it is trusted, or <c>null</c> when nothing states it (an extern with no <c>because</c>, or a blank reason).</param>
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
    /// <summary>The sampled mutation variant a <see cref="TrustKind.SampledEquivalence"/> entry rests on.</summary>
    [JsonPropertyOrder(4)]
    [DocOptional]
    public DocMutationVariant? Mutation { get; init; }

    /// <summary>A blank reason states nothing, so it is <c>null</c>.</summary>
    [JsonPropertyOrder(3)]
    [DocOptional]
    [Description("The trust basis, including sample counts, seed, boundary inputs and input digest for sampled equivalence.")]
    public string? Reason { get; init; } = string.IsNullOrWhiteSpace(Reason) ? null : Reason;
}

/// <summary>A <see cref="TrustEntry"/> that only a build can know, with the module it belongs to.</summary>
public sealed record ModuleTrustEntry(string Module, TrustEntry Entry);
