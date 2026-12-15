using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Trulic.Compiler.Hir;
using Trulic.Compiler.Syntax.Views;
using Trulic.Verification.Internal;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification.Mutation;

internal sealed record MutationScope(
    IReadOnlyList<int> Indices,
    IReadOnlyList<ParsedModule> Modules,
    IReadOnlyList<string> ModulePaths,
    IReadOnlyList<string> AbsolutePaths,
    string? ConfigDirectory,
    IReadOnlyList<int> RunIndices,
    IReadOnlyList<string> RunModulePaths,
    IReadOnlySet<string> RunNames,
    IReadOnlySet<string> OutsideNames)
{
    public static MutationScope Of(MutationBaseline baseline, int moduleIndex) =>
        Of(baseline, moduleIndex, HostNamesOf(baseline.Modules, baseline.ModulePaths));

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

    public static MutationScope Of(
        IReadOnlyList<ParsedModule> modules,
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

    public bool Holds(string targetFqn)
    {
        ArgumentNullException.ThrowIfNull(targetFqn);
        var moduleName = ResolveModuleName(targetFqn, name => RunNames.Contains(name) || OutsideNames.Contains(name));
        return moduleName is null || RunNames.Contains(moduleName);
    }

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

    public List<ParsedModule> ForRun(IReadOnlyList<ParsedModule> analyzed, IReadOnlyList<ParsedModule> baselineModules)
    {
        ArgumentNullException.ThrowIfNull(analyzed);
        ArgumentNullException.ThrowIfNull(baselineModules);
        if (RunIndices.Count == Indices.Count) return [.. analyzed];
        var byIndex = Indices.Zip(analyzed).ToDictionary(pair => pair.First, pair => pair.Second);
        return RunIndices.Select(i => byIndex.TryGetValue(i, out var module) ? module : baselineModules[i]).ToList();
    }

    internal static IReadOnlyList<int> RunIndicesOf(IReadOnlyList<ParsedModule> modules, IReadOnlyList<int> indices) =>
        indices.Any(i => modules[i].ImplPaths.Count > 0) ? Enumerable.Range(0, modules.Count).ToList() : indices;

    public List<ParsedModule> Substitute(int moduleIndex, ParsedModule replacement) =>
        Indices.Select((index, k) => index == moduleIndex ? replacement : Modules[k]).ToList();

    public string Key => string.Join(",", Indices);

    public static IReadOnlyList<IReadOnlySet<int>> HostNamesOf(
        IReadOnlyList<ParsedModule> modules, IReadOnlyList<string> modulePaths)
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
        IReadOnlyList<ParsedModule> modules, int moduleIndex, IReadOnlyList<IReadOnlySet<int>>? hostNames = null)
    {
        var byName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < modules.Count; i++)
            byName.TryAdd(modules[i].Name, i);
        IEnumerable<int> ImportsOf(int index) =>
            (modules[index].SyntaxTree is { } tree && ModuleSyntax.Of(tree) is { } syntax ? syntax.Imports : [])
                .Select(import => import.ModulePath is { } path && byName.TryGetValue(path, out var target) ? target : -1)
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

        var boundModules = HirBinder.Bind(modules);
        var injects = Enumerable.Range(0, modules.Count)
            .Select(i => boundModules[i].DeclarationsOf<BoundFunctionDecl>()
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
