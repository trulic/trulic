using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Docs;

namespace Trulic.Compiler.CodeGen;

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
    /// row, in its leading inputs or in a subject application, leaves a
    /// declared capability to the canonical default the run context supplies
    /// (ADR-0002), naming those capabilities.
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
                foreach (var capability in function.Capabilities
                             .Where(capability => !provided.Contains(capability))
                             .Concat(SubjectApplicationLowerer.CapabilitiesLeftOut(assertion, function)))
                {
                    if (ManifestEmitter.CapabilityContextAccess(capability) is not null)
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
