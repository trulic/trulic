using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;

namespace Trulic.Compiler.Analysis.Binding;

internal static class TypedTables
{
    internal const int PerModule = 8;

    private static readonly ConditionalWeakTable<ModuleDecl, List<Entry>> ByModule = new();

    private sealed record Entry(
        IReadOnlyList<ModuleDecl> Modules,
        ModuleDecl[] VisibleModules,
        bool HasHoles,
        bool WithCallReturnTypes,
        IReadOnlyDictionary<SourceLocation, RejectionHandling>? HandlingForms,
        Shared Table);

    internal sealed record Shared(BoundFacts Table, IReadOnlyCollection<BoundType> BoundTypes);

    internal static Shared? Find(ModuleAnalysis analysis)
    {
        if (!ByModule.TryGetValue(analysis.Module, out var entries)) return null;
        var visible = VisibleKey(analysis);
        lock (entries)
        {
            var at = entries.FindIndex(entry => Matches(entry, analysis, visible));
            if (at < 0) return null;
            var hit = entries[at];
            entries.RemoveAt(at);
            entries.Insert(0, hit);
            return hit.Table;
        }
    }

    internal static Shared Keep(ModuleAnalysis analysis, Shared table)
    {
        var entries = ByModule.GetValue(analysis.Module, static _ => []);
        var visible = VisibleKey(analysis);
        var hasHoles = table.Table.Diagnostics.Any();
        lock (entries)
        {
            if (entries.Find(entry => Matches(entry, analysis, visible)) is { } kept) return kept.Table;
            entries.Insert(0, new Entry(analysis.BuiltOver, visible, hasHoles, analysis.WithCallReturnTypes, analysis.HandlingForms, table));
            if (entries.Count > PerModule) entries.RemoveRange(PerModule, entries.Count - PerModule);
            return table;
        }
    }

    private static ModuleDecl[] VisibleKey(ModuleAnalysis analysis)
    {
        var visible = analysis.VisibleModules.ToArray();
        if (visible.Length > 1)
            System.Array.Sort(visible, static (a, b) => System.StringComparer.Ordinal.Compare(a.Name, b.Name));
        return visible;
    }

    private static bool Matches(Entry entry, ModuleAnalysis analysis, ModuleDecl[] visible) =>
        entry.WithCallReturnTypes == analysis.WithCallReturnTypes
        && (entry.HasHoles
            ? SameModules(entry.Modules, analysis.BuiltOver)
            : SameModules(entry.VisibleModules, visible))
        && SameForms(entry.HandlingForms, analysis.HandlingForms);

    private static bool SameModules(IReadOnlyList<ModuleDecl> a, IReadOnlyList<ModuleDecl> b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
            if (!ReferenceEquals(a[i], b[i])) return false;
        return true;
    }

    private static bool SameForms(
        IReadOnlyDictionary<SourceLocation, RejectionHandling>? a,
        IReadOnlyDictionary<SourceLocation, RejectionHandling>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Count != b.Count) return false;
        return a.All(form => b.TryGetValue(form.Key, out var other) && form.Value.Equals(other));
    }
}
