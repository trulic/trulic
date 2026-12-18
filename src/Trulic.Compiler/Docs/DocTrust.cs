using System.ComponentModel;
using System.Text.Json.Serialization;
using Trulic.Compiler.Analysis;

namespace Trulic.Compiler.Docs;

[JsonConverter(typeof(DocEnumConverter<TrustKind>))]
public enum TrustKind
{
    ExternReached,

    Refused,

    Sampled,

    ContextualDefault,

    UnresolvedComparison,
}

public static class TrustKinds
{
    public static string Label(this TrustKind kind) => kind switch
    {
        TrustKind.ExternReached => "extern reached",
        TrustKind.Refused => "refused",
        TrustKind.Sampled => "sampled",
        TrustKind.ContextualDefault => "contextual default",
        TrustKind.UnresolvedComparison => "unresolved comparison",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "not a trust kind"),
    };
}

public sealed record TrustEntry(
    [property: JsonPropertyOrder(0)]
    [property: Description("The source or measured evidence on which a green build rests. An unresolved comparison leaves a survivor.")]
    TrustKind Kind,
    [property: JsonPropertyOrder(1)]
    [property: Description("The declaration in this module the entry is about.")]
    string Declaration,
    [property: JsonPropertyOrder(2)]
    [property: Description("The extern, claim, verify block or sampled mutation edit.")]
    string Subject,
    string? Reason)
{
    internal bool IsTypeCheck(string module) => Mutation?.Owners.Contains(CheckOwners.CheckTarget(module, Declaration)) == true;

    [JsonPropertyOrder(4)]
    [DocOptional]
    public DocMutationVariant? Mutation { get; init; }

    [JsonPropertyOrder(3)]
    [DocOptional]
    [Description("The trust basis, including sample counts, seed, boundary inputs and input digest for unresolved comparison.")]
    public string? Reason { get; init; } = string.IsNullOrWhiteSpace(Reason) ? null : Reason;
}

public sealed record ModuleTrustEntry(string Module, TrustEntry Entry);
