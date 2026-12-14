using System;
using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Hir;
using Trulic.Verification.Smt;

namespace Trulic.Verification;

public static class ProofClaimKeys
{
    public static ulong For(
        string moduleName,
        string functionName,
        AstNode block,
        IReadOnlyDictionary<string, ulong>? targetHashes)
    {
        var targetFunction = $"{moduleName}.{functionName}";
        var contextHash = ContextHash(targetFunction, targetHashes);

        contextHash = LogicHasher.FoldReferencedDependencies(
            contextHash, block, targetFunction, targetHashes);

        return LogicHasher.Combine(contextHash, LogicHasher.HirNodeHash(block, targetFunction, targetHashes));
    }

    /// <summary>The key of the claim <paramref name="block"/> of the function <paramref name="subject"/>, which reads
    /// each application of <c>it</c> in its rows as a call of <paramref name="subject"/>
    /// (<see cref="LogicHasher.ClaimHash(ulong, ForallBlock, FunctionDecl, string, IReadOnlyDictionary{string, ulong}?)"/>).</summary>
    public static ulong For(
        string moduleName,
        FunctionDecl subject,
        ForallBlock block,
        IReadOnlyDictionary<string, ulong>? targetHashes)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var targetFunction = $"{moduleName}.{subject.Name}";
        return LogicHasher.ClaimHash(ContextHash(targetFunction, targetHashes), block, subject, targetFunction, targetHashes);
    }

    internal static ulong For(
        string moduleName,
        string functionName,
        BoundNode block,
        IReadOnlyDictionary<string, ulong>? targetHashes)
    {
        var targetFunction = $"{moduleName}.{functionName}";
        var contextHash = ContextHash(targetFunction, targetHashes);

        contextHash = LogicHasher.FoldReferencedDependencies(
            contextHash, block, targetFunction, targetHashes);

        return LogicHasher.Combine(contextHash, LogicHasher.HirNodeHash(block));
    }

    internal static ulong For(
        string moduleName,
        BoundFunctionDecl subject,
        BoundForall block,
        IReadOnlyDictionary<string, ulong>? targetHashes)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var targetFunction = $"{moduleName}.{subject.Name}";
        return LogicHasher.ClaimHash(ContextHash(targetFunction, targetHashes), block, subject, targetFunction, targetHashes);
    }

    private static ulong ContextHash(string targetFunction, IReadOnlyDictionary<string, ulong>? targetHashes) =>
        targetHashes is not null && targetHashes.TryGetValue(targetFunction, out var h) ? h : 0UL;

    /// <summary>The typed IR of <c>modules[index]</c> as the property tiers read it, analyzed against
    /// <paramref name="modules"/>.</summary>
    internal static BoundModule Bind(IReadOnlyList<ModuleDecl> modules, int index) =>
        EngineModules.BindForPropertyClaims(modules[index], modules);
}
