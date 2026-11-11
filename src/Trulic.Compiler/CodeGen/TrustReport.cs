using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.CodeGen;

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

/// <summary>
/// Collects a module's trust entries. The extern and capability-default
/// entries follow from the source alone; the claim and mutation entries come
/// from a build, which passes them in.
/// </summary>
public static class TrustReport
{
    /// <summary>
    /// The trust entries of <paramref name="module"/>, ordered by kind, then
    /// declaration, then subject, so the same source renders the same report.
    /// </summary>
    public static IReadOnlyList<TrustEntry> For(
        ModuleDecl module,
        IReadOnlyList<ModuleDecl> visibleModules,
        ExternTaintAnalyzer externTaint,
        IReadOnlyList<ModuleTrustEntry>? buildEntries)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (visibleModules is null) throw new ArgumentNullException(nameof(visibleModules));
        if (externTaint is null) throw new ArgumentNullException(nameof(externTaint));

        var typed = ModuleAnalysis.Build(module, visibleModules).Typed;
        var entries = new List<TrustEntry>();
        foreach (var function in module.Declarations.OfType<FunctionDecl>())
        {
            var fqn = module.Name + "." + function.Name;
            foreach (var reached in externTaint.ReachedExterns(fqn))
                entries.Add(new TrustEntry(TrustKind.ExternReached, function.Name, reached, externTaint.JustificationOf(reached)));
            if (function.Kind == FunctionKind.Contextual)
                entries.AddRange(ContextualDefaults(function, typed));
        }
        if (buildEntries is not null)
            entries.AddRange(buildEntries.Where(e => e.Module == module.Name).Select(e => e.Entry));

        return entries
            .OrderBy(e => e.Kind)
            .ThenBy(e => e.Declaration, StringComparer.Ordinal)
            .ThenBy(e => e.Subject, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// One entry per verify block of <paramref name="function"/> in which some
    /// row leaves a declared capability to the canonical default the run
    /// context supplies (ADR-0002), naming those capabilities.
    /// </summary>
    private static IEnumerable<TrustEntry> ContextualDefaults(FunctionDecl function, TypedModule typed)
    {
        foreach (var block in function.VerifyBlocks)
        {
            var defaulted = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var assertion in block.Assertions)
            {
                var provided = new HashSet<string>(
                    typed.RowSlotsOf(assertion)
                        .Where(slot => slot.Kind == RowSlotKind.Capability)
                        .Select(slot => slot.Name),
                    StringComparer.Ordinal);
                foreach (var capability in function.Capabilities)
                {
                    if (!provided.Contains(capability) && ManifestEmitter.CapabilityContextAccess(capability) is not null)
                        defaulted.Add(capability);
                }
            }
            if (defaulted.Count > 0)
                yield return new TrustEntry(
                    TrustKind.ContextualDefault,
                    function.Name,
                    block.Name,
                    $"a row observes the canonical {string.Join(", ", defaulted)} default");
        }
    }
}
