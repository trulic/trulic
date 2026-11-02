using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Mutation;

/// <summary>
/// The modules a variant of one module can affect, and the modules they need
/// to build: the module itself, every module that imports it directly or
/// through another, and every module those import. Analysis reads one more
/// kind of module: an extern that returns <c>Result&lt;T, E&gt;</c> gives
/// every error named <c>E</c> its <c>Unexpected</c> case, matched by name in
/// every module analyzed (<see cref="ExternContracts.HasUnexpectedVariant"/>),
/// so the scope holds each such extern's module too. A variant is analyzed
/// over these modules alone (ADR-0037). The lists keep the baseline's module
/// order.
/// </summary>
/// <remarks>
/// The variant compiles and runs over <see cref="RunIndices"/>. That is the
/// scope, except where the scope holds host C#: host C# can name any emitted
/// module, not only the ones its module imports, so then it is the whole
/// system, and a module outside the scope keeps its baseline analysis, which
/// the variant cannot change. Only the rows of the run set judge the variant.
/// </remarks>
internal sealed record MutationScope(
    IReadOnlyList<int> Indices,
    IReadOnlyList<ModuleDecl> Modules,
    IReadOnlyList<string> ModulePaths,
    IReadOnlyList<string> AbsolutePaths,
    string? ConfigDirectory,
    IReadOnlyList<int> RunIndices,
    IReadOnlyList<string> RunModulePaths,
    IReadOnlySet<string> RunNames,
    IReadOnlySet<string> OutsideNames)
{
    /// <summary>The scope of <paramref name="baseline"/>'s module at
    /// <paramref name="moduleIndex"/>.</summary>
    public static MutationScope Of(MutationBaseline baseline, int moduleIndex)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        var indices = IndicesOf(baseline.Modules, moduleIndex);
        var run = RunIndicesOf(baseline.Modules, indices);
        var runSet = run.ToHashSet();
        return new MutationScope(
            indices,
            indices.Select(i => baseline.Modules[i]).ToList(),
            indices.Select(i => baseline.ModulePaths[i]).ToList(),
            indices.Select(i => baseline.AbsolutePaths[i]).ToList(),
            baseline.ConfigDirectory,
            run,
            run.Select(i => baseline.ModulePaths[i]).ToList(),
            run.Select(i => baseline.Modules[i].Name).ToHashSet(StringComparer.Ordinal),
            baseline.Modules.Where((_, i) => !runSet.Contains(i)).Select(m => m.Name).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>
    /// Whether the declaration <paramref name="targetFqn"/> (<c>Module.Name</c>,
    /// or deeper) lives in the run set. The longest prefix that names a module
    /// decides; a name no module of the system declares stays in.
    /// </summary>
    public bool Holds(string targetFqn)
    {
        ArgumentNullException.ThrowIfNull(targetFqn);
        for (var dot = targetFqn.LastIndexOf('.'); dot > 0; dot = targetFqn.LastIndexOf('.', dot - 1))
        {
            var name = targetFqn[..dot];
            if (RunNames.Contains(name)) return true;
            if (OutsideNames.Contains(name)) return false;
        }
        return true;
    }

    /// <summary>
    /// The modules the variant compiles and runs over, in run order: the
    /// scope's <paramref name="analyzed"/> modules, and the baseline's analysis
    /// of every other module of the run set.
    /// </summary>
    public List<ModuleDecl> ForRun(IReadOnlyList<ModuleDecl> analyzed, IReadOnlyList<ModuleDecl> baselineModules)
    {
        ArgumentNullException.ThrowIfNull(analyzed);
        ArgumentNullException.ThrowIfNull(baselineModules);
        if (RunIndices.Count == Indices.Count) return [.. analyzed];
        var byIndex = Indices.Zip(analyzed).ToDictionary(pair => pair.First, pair => pair.Second);
        return RunIndices.Select(i => byIndex.TryGetValue(i, out var module) ? module : baselineModules[i]).ToList();
    }

    /// <summary>The whole system when the scope <paramref name="indices"/> holds host C#; otherwise the scope.</summary>
    internal static IReadOnlyList<int> RunIndicesOf(IReadOnlyList<ModuleDecl> modules, IReadOnlyList<int> indices) =>
        indices.Any(i => modules[i].ImplPaths.Count > 0) ? Enumerable.Range(0, modules.Count).ToList() : indices;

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
        void AddImports()
        {
            while (pending.Count > 0)
                foreach (var target in ImportsOf(pending.Pop()))
                    if (scope.Add(target))
                        pending.Push(target);
        }
        AddImports();

        // An extern's Result error type gives every error of that name its Unexpected case.
        bool grew;
        do
        {
            var errors = scope.SelectMany(i => modules[i].Declarations.OfType<ErrorDecl>())
                .Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
            grew = false;
            for (var i = 0; i < modules.Count; i++)
            {
                if (scope.Contains(i)
                    || !modules[i].Declarations.OfType<FunctionDecl>()
                        .Any(f => errors.Any(e => ExternContracts.InjectsUnexpectedVariant(f, e))))
                    continue;
                scope.Add(i);
                pending.Push(i);
                AddImports();
                grew = true;
            }
        }
        while (grew);

        return scope.Order().ToList();
    }
}
