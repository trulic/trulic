using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Mutation;

/// <summary>
/// The modules a variant of one module can affect, and the modules they need
/// to build: the module itself, every module that imports it directly or
/// through another, and every module those import. A row outside the scope
/// cannot reach the variant, and analysis and emission of a module read only
/// the modules it imports, so a variant is analyzed, compiled and run over its
/// scope alone (ADR-0037). The lists keep the baseline's module order.
/// </summary>
internal sealed record MutationScope(
    IReadOnlyList<int> Indices,
    IReadOnlyList<ModuleDecl> Modules,
    IReadOnlyList<string> ModulePaths,
    IReadOnlyList<string> AbsolutePaths,
    string? ConfigDirectory)
{
    /// <summary>The scope of <paramref name="baseline"/>'s module at
    /// <paramref name="moduleIndex"/>.</summary>
    public static MutationScope Of(MutationBaseline baseline, int moduleIndex)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        var indices = IndicesOf(baseline.Modules, moduleIndex);
        return new MutationScope(
            indices,
            indices.Select(i => baseline.Modules[i]).ToList(),
            indices.Select(i => baseline.ModulePaths[i]).ToList(),
            indices.Select(i => baseline.AbsolutePaths[i]).ToList(),
            baseline.ConfigDirectory);
    }

    /// <summary>The scope's module set with the module at baseline index
    /// <paramref name="moduleIndex"/> replaced by <paramref name="replacement"/>.</summary>
    public List<ModuleDecl> Substitute(int moduleIndex, ModuleDecl replacement) =>
        Indices.Select((index, k) => index == moduleIndex ? replacement : Modules[k]).ToList();

    /// <summary>A key equal for two scopes over the same modules.</summary>
    public string Key => string.Join(",", Indices);

    internal static IReadOnlyList<int> IndicesOf(IReadOnlyList<ModuleDecl> modules, int moduleIndex)
    {
        var byName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < modules.Count; i++)
            byName.TryAdd(modules[i].Name, i);
        IEnumerable<int> ImportsOf(int index) => modules[index].Imports
            .Select(import => byName.TryGetValue(import.ModulePath, out var target) ? target : -1)
            .Where(target => target >= 0);

        var affected = new HashSet<int> { moduleIndex };
        bool added;
        do
        {
            added = false;
            for (var i = 0; i < modules.Count; i++)
                if (!affected.Contains(i) && ImportsOf(i).Any(affected.Contains))
                    added |= affected.Add(i);
        }
        while (added);

        var scope = new HashSet<int>(affected);
        var pending = new Stack<int>(affected);
        while (pending.Count > 0)
            foreach (var target in ImportsOf(pending.Pop()))
                if (scope.Add(target))
                    pending.Push(target);
        return scope.Order().ToList();
    }
}
