using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Trulic.Compiler.Ast;

namespace Trulic.Compiler.Analysis;

/// <summary>
/// Owns the full analysis for each rewritten module in one semantic-analysis run.
/// </summary>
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

    public static ModuleAnalysisSet Build(IReadOnlyList<ModuleDecl> modules)
    {
        if (modules is null) throw new ArgumentNullException(nameof(modules));

        var snapshot = Array.AsReadOnly(modules.ToArray());
        var byModule = new Dictionary<ModuleDecl, ModuleAnalysis>(ModuleIdentityComparer.Instance);
        foreach (var module in snapshot)
            byModule.Add(module, ModuleAnalysis.Build(module, snapshot));
        return new ModuleAnalysisSet(snapshot, byModule);
    }

    public ModuleAnalysis For(ModuleDecl module)
    {
        if (module is null) throw new ArgumentNullException(nameof(module));
        if (_byModule.TryGetValue(module, out var analysis)) return analysis;
        throw new ArgumentException("The module does not belong to this analysis run.", nameof(module));
    }

    private sealed class ModuleIdentityComparer : IEqualityComparer<ModuleDecl>
    {
        public static ModuleIdentityComparer Instance { get; } = new();

        public bool Equals(ModuleDecl? x, ModuleDecl? y) => ReferenceEquals(x, y);

        public int GetHashCode(ModuleDecl obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
