using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Lowering;
using Trulic.Compiler.Syntax;

namespace Trulic.Compiler.Docs;

internal static class TrustReport
{
    internal static IReadOnlyList<TrustEntry> For(
        BoundModule module,
        ExternTaintAnalyzer externTaint,
        IReadOnlyList<ModuleTrustEntry>? buildEntries)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (externTaint is null) throw new ArgumentNullException(nameof(externTaint));

        var entries = new List<TrustEntry>();
        foreach (var function in module.DeclarationsOf<BoundFunctionDecl>())
        {
            var fqn = module.Name + "." + function.Name;
            foreach (var reached in externTaint.ReachedExterns(fqn))
                entries.Add(new TrustEntry(TrustKind.ExternReached, function.Name, reached, externTaint.JustificationOf(reached)));
            if (function.Kind == FunctionKind.Contextual)
                entries.AddRange(ContextualDefaults(function));
        }
        if (buildEntries is not null)
            entries.AddRange(buildEntries.Where(e => e.Module == module.Name).Select(e => e.Entry));

        return entries
            .OrderBy(e => e.Kind)
            .ThenBy(e => e.Declaration, StringComparer.Ordinal)
            .ThenBy(e => e.Subject, StringComparer.Ordinal)
            .ToList();
    }

    private static IEnumerable<TrustEntry> ContextualDefaults(BoundFunctionDecl function)
    {
        foreach (var block in function.Verify)
        {
            var defaulted = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var row in block.Rows)
            {
                var provided = new HashSet<string>(
                    row.Slots.Where(slot => slot.Kind == BoundRowSlotKind.Capability).Select(slot => slot.Name),
                    StringComparer.Ordinal);
                foreach (var capability in function.Capabilities
                             .Where(capability => !provided.Contains(capability))
                             .Concat(Analysis.Binding.SubjectApplications.CapabilitiesLeftOut(row.Written, function.Written)))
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
