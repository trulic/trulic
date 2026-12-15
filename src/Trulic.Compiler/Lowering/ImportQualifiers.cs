using Trulic.Compiler.Analysis;

namespace Trulic.Compiler.Lowering;

/// <summary>The import qualifiers a dotted name may start with, and the path the emitter writes once a
/// qualifier that names an imported type is stripped.</summary>
internal static class ImportQualifiers
{
    internal static IReadOnlyDictionary<string, IReadOnlyCollection<string>> BuildImportedTypesByQualifier(
        Syntax.ParsedModule module,
        IReadOnlyDictionary<string, Syntax.ParsedModule>? moduleLookup)
    {
        var map = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
        if (moduleLookup is null || VariantDomains.TryModuleSyntax(module) is not { } syntax) return map;

        var shadowed = Analysis.Binding.BoundNames.OfModule(module, moduleLookup.Values);

        foreach (var import in syntax.Imports)
        {
            if (import.ModulePath is not { } modulePath || !moduleLookup.TryGetValue(modulePath, out var source))
                continue;

            var selected = import.TypeList.Count > 0
                ? new HashSet<string>(import.TypeList, StringComparer.Ordinal)
                : null;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (name, kind, _) in ModuleVisibility.DeclaredNamesIn(source))
                if (kind is not null && (selected is null || selected.Contains(name)))
                    names.Add(name);
            if (names.Count == 0)
                continue;

            foreach (var qualifier in Analysis.ImportBindings.QualifiersOf(import))
            {
                if (shadowed.Contains(qualifier.Split('.')[0]))
                    continue;

                if (map.TryGetValue(qualifier, out var existing))
                {
                    var merged = new HashSet<string>(existing, StringComparer.Ordinal);
                    merged.UnionWith(names);
                    map[qualifier] = merged;
                }
                else
                {
                    map[qualifier] = names;
                }
            }
        }

        return map;
    }

    /// <summary>The written path <paramref name="parts"/> the emitter writes: an example's root path from
    /// its owner on, or the path with an import qualifier stripped.</summary>
    internal static IReadOnlyList<string> EmittedPathParts(
        IReadOnlyList<string> parts,
        ModuleAnalysis? analysis,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>>? importedTypesByQualifier) =>
        analysis?.ExampleRoot(parts) is { } exampleRoot
            ? parts.Skip(exampleRoot.Length - 2).ToList()
            : Strip(parts, importedTypesByQualifier);

    /// <summary><paramref name="parts"/> with the longest import qualifier that names an imported type
    /// stripped; <paramref name="hiddenType"/> spells a type the qualifier reaches but the module does not
    /// import by name.</summary>
    internal static IReadOnlyList<string> Strip(
        IReadOnlyList<string> parts,
        IReadOnlyDictionary<string, IReadOnlyCollection<string>>? importedTypesByQualifier,
        Func<string, string, string?>? hiddenType = null)
    {
        if (importedTypesByQualifier is null || parts.Count < 3)
            return parts;

        for (var take = parts.Count - 2; take >= 1; take--)
        {
            var qualifier = take == 1 ? parts[0] : string.Join(".", parts.Take(take));
            if (importedTypesByQualifier.TryGetValue(qualifier, out var types)
                && types.Contains(parts[take]))
            {
                return parts.Skip(take).ToList();
            }
            if (hiddenType?.Invoke(qualifier, parts[take]) is { } spelled)
                return [spelled, .. parts.Skip(take + 1)];
        }

        return parts;
    }
}
