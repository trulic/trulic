using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using ModuleDecl = Trulic.Compiler.Ast.ModuleDecl;

namespace Trulic.Compiler.Analysis;

internal sealed class ModuleAnalysisSet
{
    private readonly Dictionary<ModuleDecl, ModuleAnalysis> _byModule;

    private ModuleAnalysisSet(
        IReadOnlyList<ModuleDecl> modules, Dictionary<ModuleDecl, ModuleAnalysis> byModule)
    {
        Modules = modules;
        _byModule = byModule;
    }

    internal IReadOnlyList<ModuleDecl> Modules { get; }

    internal TransitionFold TransitionFold { get; private init; } = TransitionFold.Empty;

    public static ModuleAnalysisSet Build(IReadOnlyList<ModuleDecl> modules)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));

        var snapshot = Array.AsReadOnly(modules.ToArray());
        var fold = TransitionDecoration.Fold(snapshot);
        var byModule = new Dictionary<ModuleDecl, ModuleAnalysis>(ModuleIdentityComparer.Instance);
        foreach (var module in snapshot)
            byModule.Add(module, ModuleAnalysis.Build(module, snapshot, fold));
        return new ModuleAnalysisSet(snapshot, byModule) { TransitionFold = fold };
    }

    internal static ModuleAnalysisSet BuildSingle(
        IReadOnlyList<ModuleDecl> modules, ModuleDecl single, ModuleAnalysis analysis, ModuleDecl? alias = null)
    {
        var byModule = new Dictionary<ModuleDecl, ModuleAnalysis>(alias is null ? 1 : 2, ModuleIdentityComparer.Instance)
        {
            [single] = analysis,
        };
        if (alias is not null && !ReferenceEquals(alias, single))
            byModule[alias] = analysis;
        return new ModuleAnalysisSet(modules, byModule);
    }

    /// <summary>A set over <paramref name="modules"/> that holds the analyses <paramref name="analyses"/> pairs with
    /// their modules, such as ones another set built.</summary>
    internal static ModuleAnalysisSet Compose(
        IReadOnlyList<ModuleDecl> modules, IEnumerable<(ModuleDecl Module, ModuleAnalysis Analysis)> analyses)
    {
        var byModule = new Dictionary<ModuleDecl, ModuleAnalysis>(ModuleIdentityComparer.Instance);
        foreach (var (module, analysis) in analyses)
            byModule[module] = analysis;
        return new ModuleAnalysisSet(modules, byModule);
    }

    /// <summary>This set, also answering for each of <paramref name="written"/> with the analysis of the module at its
    /// index: the modules a caller passed, before the expansion this set analysed.</summary>
    internal ModuleAnalysisSet AnsweringFor(IReadOnlyList<ModuleDecl> written)
    {
        var byModule = new Dictionary<ModuleDecl, ModuleAnalysis>(_byModule, ModuleIdentityComparer.Instance);
        for (var i = 0; i < written.Count && i < Modules.Count; i++)
            if (_byModule.TryGetValue(Modules[i], out var analysis) && !byModule.ContainsKey(written[i]))
                byModule[written[i]] = analysis;
        return new ModuleAnalysisSet(Modules, byModule) { TransitionFold = TransitionFold };
    }

    public ModuleAnalysis For(ModuleDecl module)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (_byModule.TryGetValue(module, out var analysis)) return analysis;
        throw new ArgumentException("The module does not belong to this analysis run.", nameof(module));
    }

    /// <summary>The analysis of <paramref name="module"/>, the same instance, if this run analyzed it.</summary>
    internal ModuleAnalysis? TryFor(ModuleDecl module) => _byModule.TryGetValue(module, out var analysis) ? analysis : null;

    internal ModuleAnalysis? TryForName(string moduleName)
    {
        foreach (var kv in _byModule)
            if (string.Equals(kv.Key.Name, moduleName, StringComparison.Ordinal))
                return kv.Value;
        return null;
    }

    private sealed class ModuleIdentityComparer : IEqualityComparer<ModuleDecl>
    {
        public static ModuleIdentityComparer Instance { get; } = new();

        public bool Equals(ModuleDecl? x, ModuleDecl? y) => ReferenceEquals(x, y);

        public int GetHashCode(ModuleDecl obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
