using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.CodeGen;

/// <summary>The kinds of <see cref="TrustEntry"/>, in the order a report lists them (#1047).</summary>
public static class TrustKind
{
    /// <summary>An <c>extern</c> a function's call graph reaches, one entry per extern; the reason is the extern's <c>because</c> text.</summary>
    public const string ExternReached = "externReached";

    /// <summary>A forall claim that Z3 and the sampler both refused; the reason is the refusal.</summary>
    public const string Refused = "refused";

    /// <summary>A forall claim that Z3 refused and the sampler held: evidence, not proof.</summary>
    public const string Sampled = "sampled";

    /// <summary>A verify block of a contextual function whose rows observe a canonical capability default.</summary>
    public const string ContextualDefault = "contextualDefault";

    /// <summary>A mutation equivalence supported by deterministic sampling.</summary>
    public const string SampledEquivalence = "sampledEquivalence";

    /// <summary>Every kind, in report order.</summary>
    public static IReadOnlyList<string> All { get; } =
        [ExternReached, Refused, Sampled, ContextualDefault, SampledEquivalence];

    /// <summary>The words a page shows for <paramref name="kind"/>.</summary>
    public static string Label(string kind) => kind switch
    {
        ExternReached => "extern reached",
        Refused => "refused",
        Sampled => "sampled",
        ContextualDefault => "contextual default",
        SampledEquivalence => "sampled equivalence",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "not a trust kind"),
    };
}

/// <summary>
/// One thing a module's claims rest on (#1047): what a reader trusts when the
/// module reads as green.
/// </summary>
/// <param name="Kind">One of <see cref="TrustKind"/>.</param>
/// <param name="Declaration">The declaration in the module the entry is about.</param>
/// <param name="Subject">What it rests on: the extern reached, the claim or verify block, or the sampled mutation edit.</param>
/// <param name="Reason">Why it is trusted, or <c>null</c> when nothing states it (an extern with no <c>because</c>, or a blank reason).</param>
public sealed record TrustEntry(string Kind, string Declaration, string Subject, string? Reason)
{
    public DocMutationVariant? Mutation { get; init; }
    /// <summary>A blank reason states nothing, so it is <c>null</c>.</summary>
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
            .OrderBy(e => IndexOfKind(e.Kind))
            .ThenBy(e => e.Declaration, StringComparer.Ordinal)
            .ThenBy(e => e.Subject, StringComparer.Ordinal)
            .ToList();
    }

    private static int IndexOfKind(string kind)
    {
        var index = TrustKind.All.ToList().IndexOf(kind);
        return index >= 0 ? index : throw new ArgumentOutOfRangeException(nameof(kind), kind, "not a trust kind");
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
