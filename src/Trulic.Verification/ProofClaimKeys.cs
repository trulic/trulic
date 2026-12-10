using System;
using System.Collections.Generic;
using System.Linq;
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
        var contextHash = targetHashes is not null
            && targetHashes.TryGetValue(targetFunction, out var h)
            ? h : 0UL;

        contextHash = LogicHasher.FoldReferencedDependencies(
            contextHash, block, targetFunction, targetHashes);

        return LogicHasher.Combine(contextHash, LogicHasher.NodeHash(block));
    }

    /// <summary>The typed IR of <c>modules[index]</c> with its subject applications lowered for the property tiers
    /// and normalized for the SMT engine (<see cref="NormalizedModules"/>), analyzed against <paramref name="modules"/>.</summary>
    internal static BoundModule Normalize(
        IReadOnlyList<ModuleDecl> modules,
        int index,
        IReadOnlyDictionary<(string Module, string Function), bool> calleeEmits)
    {
        var lowered = SubjectApplicationLowerer.LowerModuleForProperties(modules[index]);
        return NormalizedModules.Bind(NormalizedModules.RewriteInPlaceOf(modules, index, lowered, calleeEmits), modules);
    }
}
