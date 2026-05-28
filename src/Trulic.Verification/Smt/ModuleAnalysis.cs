using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Ast;

namespace Trulic.Verification.Smt;

/// <summary>
/// Cached per-module lookups shared across every proof and conjecture in
/// the same module. <see cref="ProofConjectureDispatcher"/> builds one
/// instance per module and passes it into <see cref="ProofDischargeEngine"/>
/// and <see cref="ConjectureSampler"/> so the dictionary construction
/// (linear in the module's declaration count) happens once per module
/// instead of once per block — O(N+K) instead of O(N·K).
/// </summary>
internal sealed class ModuleAnalysis
{
    public IReadOnlyDictionary<string, FunctionDecl> FunctionsByName { get; }
    public IReadOnlyDictionary<string, TypeAliasDecl> AliasesByName { get; }

    private ModuleAnalysis(
        IReadOnlyDictionary<string, FunctionDecl> functions,
        IReadOnlyDictionary<string, TypeAliasDecl> aliases)
    {
        FunctionsByName = functions;
        AliasesByName = aliases;
    }

    public static ModuleAnalysis Build(ModuleDecl module)
    {
        ArgumentNullException.ThrowIfNull(module);
        var functions = module.Declarations
            .OfType<FunctionDecl>()
            .GroupBy(f => f.Name)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var aliases = module.Declarations
            .OfType<TypeAliasDecl>()
            .ToDictionary(a => a.Name, a => a, StringComparer.Ordinal);
        return new ModuleAnalysis(functions, aliases);
    }
}
