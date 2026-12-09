using Trulic.Compiler.Analysis;
using Trulic.Compiler.Analysis.Binding;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Docs;
using Trulic.Compiler.Lowering;

namespace Trulic.Compiler.Docs;

public static class TrustReport
{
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
                    if (ManifestSurface.CapabilityContextAccess(capability) is not null)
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
