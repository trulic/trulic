using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis.Binding;

/// <summary>
/// The typed tables already built, so a compile types a module once for each
/// set of inputs (#1241). A compile builds a <see cref="ModuleAnalysis"/> for
/// one module in many places (the analyzers, the rewrites, the emitters, the
/// verification tier), and each typed its own
/// <see cref="ModuleAnalysis.Typed"/>: 759 typings for the repository's 33
/// modules. A table is a function of what the typing pass reads, so two
/// analyses that read the same things share one, and the same compile types
/// 419 times. The rest are other inputs: a rewrite builds a new tree, which
/// the table, keyed by node, cannot answer for.
/// </summary>
/// <remarks>
/// <para>
/// What the pass reads is the analysis, and an analysis is built from the
/// module, the modules it is built over (in their order, by reference), and
/// whether it indexes what calls return; the emitter adds the handling forms
/// of its rewrite (<see cref="ModuleAnalysis.HandlingForms"/>). Those four
/// are the key. The module and every module in the set are compared by
/// reference: the AST is immutable, so a rewrite or an edit is a new node and
/// a new key, never a stale table.
/// </para>
/// <para>
/// A table is shared as built: only <see cref="Typer"/> writes one, and it
/// writes before the table is published. The entries hang off the module
/// weakly, so an editor's discarded versions go with their nodes, and each
/// module keeps its last <see cref="PerModule"/> keys, so a long editor
/// session that sees one module beside many versions of another stays
/// bounded.
/// </para>
/// </remarks>
internal static class TypedTables
{
    /// <summary>The keys kept per module, the most recently used first.</summary>
    internal const int PerModule = 8;

    private static readonly ConditionalWeakTable<ModuleDecl, List<Entry>> ByModule = new();

    private sealed record Entry(
        IReadOnlyList<ModuleDecl> Modules,
        bool WithCallReturnTypes,
        IReadOnlyDictionary<SourceLocation, RejectionHandling>? HandlingForms,
        Shared Table);

    /// <summary>A table with the types its pass bound
    /// (<see cref="ModuleAnalysis.BoundTypesSnapshot"/>): the pass binds the
    /// types it builds (an instantiation, a map's entry) in the analysis it
    /// runs on, and a reader binds a type the table gives back by that
    /// reference, so an analysis that takes the table takes them too.</summary>
    internal sealed record Shared(TypedModule Table, IReadOnlyCollection<BoundType> BoundTypes);

    /// <summary>The table typed for an analysis built from the same inputs
    /// as <paramref name="analysis"/>, or null.</summary>
    internal static Shared? Find(ModuleAnalysis analysis)
    {
        if (!ByModule.TryGetValue(analysis.Module, out var entries)) return null;
        lock (entries)
        {
            var at = entries.FindIndex(entry => Matches(entry, analysis));
            if (at < 0) return null;
            var hit = entries[at];
            entries.RemoveAt(at);
            entries.Insert(0, hit);
            return hit.Table;
        }
    }

    /// <summary>Keeps <paramref name="table"/> for the inputs of
    /// <paramref name="analysis"/> and returns the table those inputs share:
    /// the one kept first when another thread typed them too.</summary>
    internal static Shared Keep(ModuleAnalysis analysis, Shared table)
    {
        var entries = ByModule.GetValue(analysis.Module, static _ => []);
        lock (entries)
        {
            if (entries.Find(entry => Matches(entry, analysis)) is { } kept) return kept.Table;
            entries.Insert(0, new Entry(analysis.BuiltOver, analysis.WithCallReturnTypes, analysis.HandlingForms, table));
            if (entries.Count > PerModule) entries.RemoveRange(PerModule, entries.Count - PerModule);
            return table;
        }
    }

    private static bool Matches(Entry entry, ModuleAnalysis analysis) =>
        entry.WithCallReturnTypes == analysis.WithCallReturnTypes
        && SameModules(entry.Modules, analysis.BuiltOver)
        && SameForms(entry.HandlingForms, analysis.HandlingForms);

    private static bool SameModules(IReadOnlyList<ModuleDecl> a, IReadOnlyList<ModuleDecl> b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Count != b.Count) return false;
        for (var i = 0; i < a.Count; i++)
            if (!ReferenceEquals(a[i], b[i])) return false;
        return true;
    }

    /// <summary>The same forms at the same places: the emitter reads them
    /// from its rewrite each time, so two reads are two dictionaries. No
    /// forms known (the source as written) and no forms in a rewrite are two
    /// keys: the pass reads a tree with no forms known as unmarked.</summary>
    private static bool SameForms(
        IReadOnlyDictionary<SourceLocation, RejectionHandling>? a,
        IReadOnlyDictionary<SourceLocation, RejectionHandling>? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Count != b.Count) return false;
        return a.All(form => b.TryGetValue(form.Key, out var other) && form.Value.Equals(other));
    }
}
