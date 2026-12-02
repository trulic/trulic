using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Ast;
using Trulic.Verification.Internal;

namespace Trulic.Verification.Mutation;

/// <summary>
/// The modules a variant of one module can affect, and the modules they need
/// to build: the module itself, every module that imports it directly or
/// through another, and every module those import. Analysis reads one more
/// kind of module: an extern that returns <c>Result&lt;T, E&gt;</c> gives the
/// error <c>E</c> resolves to its <c>Unexpected</c> case
/// (<see cref="ExternContracts.InjectedError"/>), so the scope holds the
/// module of each extern that injects into an error of the scope. A variant is analyzed
/// over these modules alone (ADR-0037). The lists keep the baseline's module
/// order.
/// </summary>
/// <remarks>
/// Host C# needs no Trulic import to call a module: an impl file that names a
/// module's last name segment as an identifier (a <c>using</c>, a qualified
/// name, or its own namespace) can reach it, so the scope counts that host
/// module as an importer (<see cref="HostNamesOf"/>). C# reaches a namespace
/// only through such a token, because emitted code declares no global using.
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
    public static MutationScope Of(MutationBaseline baseline, int moduleIndex) =>
        Of(baseline, moduleIndex, HostNamesOf(baseline.Modules, baseline.ModulePaths));

    /// <summary>The scope of <paramref name="baseline"/>'s module at
    /// <paramref name="moduleIndex"/>, given <see cref="HostNamesOf"/>.</summary>
    public static MutationScope Of(
        MutationBaseline baseline, int moduleIndex, IReadOnlyList<IReadOnlySet<int>> hostNames)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        return Of(
            baseline.Modules,
            baseline.ModulePaths,
            baseline.AbsolutePaths,
            baseline.ConfigDirectory,
            moduleIndex,
            hostNames);
    }

    /// <summary>The scope of <paramref name="modules"/>'s module at
    /// <paramref name="moduleIndex"/>, given <see cref="HostNamesOf"/>.</summary>
    public static MutationScope Of(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths,
        IReadOnlyList<string> absolutePaths,
        string? configDirectory,
        int moduleIndex,
        IReadOnlyList<IReadOnlySet<int>> hostNames)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(modulePaths);
        ArgumentNullException.ThrowIfNull(absolutePaths);
        var indices = IndicesOf(modules, moduleIndex, hostNames);
        var run = RunIndicesOf(modules, indices);
        var runSet = run.ToHashSet();
        return new MutationScope(
            indices,
            indices.Select(i => modules[i]).ToList(),
            indices.Select(i => modulePaths[i]).ToList(),
            indices.Select(i => absolutePaths[i]).ToList(),
            configDirectory,
            run,
            run.Select(i => modulePaths[i]).ToList(),
            run.Select(i => modules[i].Name).ToHashSet(StringComparer.Ordinal),
            modules.Where((_, i) => !runSet.Contains(i)).Select(m => m.Name).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>
    /// Whether the declaration <paramref name="targetFqn"/> (<c>Module.Name</c>,
    /// or deeper) lives in the run set. The longest prefix that names a module
    /// decides; a name no module of the system declares stays in.
    /// </summary>
    public bool Holds(string targetFqn)
    {
        ArgumentNullException.ThrowIfNull(targetFqn);
        var moduleName = ResolveModuleName(targetFqn, name => RunNames.Contains(name) || OutsideNames.Contains(name));
        return moduleName is null || RunNames.Contains(moduleName);
    }

    /// <summary>
    /// Resolve the longest module-name prefix of <paramref name="targetFqn"/>
    /// that <paramref name="isKnownModule"/> accepts, or null if none matches.
    /// </summary>
    public static string? ResolveModuleName(string targetFqn, Func<string, bool> isKnownModule)
    {
        ArgumentNullException.ThrowIfNull(targetFqn);
        ArgumentNullException.ThrowIfNull(isKnownModule);
        var declTarget = Trulic.Compiler.Analysis.CheckOwners.DeclarationTarget(targetFqn);
        for (var dot = declTarget.LastIndexOf('.'); dot > 0; dot = declTarget.LastIndexOf('.', dot - 1))
        {
            var candidate = declTarget[..dot];
            if (isKnownModule(candidate)) return candidate;
        }
        return null;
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

    /// <summary>
    /// For each module, the other modules its host C# can name: those whose
    /// last name segment is an identifier token of one of its impl files.
    /// Empty for a module without host code.
    /// </summary>
    public static IReadOnlyList<IReadOnlySet<int>> HostNamesOf(
        IReadOnlyList<ModuleDecl> modules, IReadOnlyList<string> modulePaths)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(modulePaths);
        var names = new IReadOnlySet<int>[modules.Count];
        for (var i = 0; i < modules.Count; i++)
        {
            if (modules[i].ImplPaths.Count == 0)
            {
                names[i] = new HashSet<int>();
                continue;
            }
            var identifiers = VerificationPipeline
                .CollectExternImplSources([modules[i]], [modulePaths[i]], out _, out _)
                .SelectMany(source => CSharpSyntaxTree.ParseText(source.SourceText).GetRoot().DescendantTokens())
                .Where(token => token.IsKind(SyntaxKind.IdentifierToken))
                .Select(token => token.ValueText)
                .ToHashSet(StringComparer.Ordinal);
            var index = i;
            names[i] = Enumerable.Range(0, modules.Count)
                .Where(j => j != index && identifiers.Contains(LastSegment(modules[j].Name)))
                .ToHashSet();
        }
        return names;
    }

    private static string LastSegment(string moduleName) => moduleName[(moduleName.LastIndexOf('.') + 1)..];

    internal static IReadOnlyList<int> IndicesOf(
        IReadOnlyList<ModuleDecl> modules, int moduleIndex, IReadOnlyList<IReadOnlySet<int>>? hostNames = null)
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
                if (!affected.Contains(i)
                    && (ImportsOf(i).Any(affected.Contains) || hostNames?[i].Any(affected.Contains) == true))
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

        // An extern gives the error its Result names its Unexpected case, so a
        // module whose extern injects into an error of the scope joins it.
        var injects = Enumerable.Range(0, modules.Count)
            .Select(i => modules[i].Declarations.OfType<FunctionDecl>()
                .Select(f => ExternContracts.InjectedError(
                    modules[i], f, name => byName.TryGetValue(name, out var target) ? modules[target] : null))
                .OfType<(string Module, string Name)>()
                .Select(target => target.Module)
                .ToHashSet(StringComparer.Ordinal))
            .ToList();
        bool grew;
        do
        {
            var names = scope.Select(i => modules[i].Name).ToHashSet(StringComparer.Ordinal);
            grew = false;
            for (var i = 0; i < modules.Count; i++)
            {
                if (scope.Contains(i) || !injects[i].Overlaps(names))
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
