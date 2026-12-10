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

    /// <summary>The typed IR of <c>modules[index]</c> with its subject applications lowered for the property tiers,
    /// analyzed against <paramref name="modules"/>.</summary>
    internal static BoundModule Normalize(IReadOnlyList<ModuleDecl> modules, int index) =>
        EngineModules.Bind(SubjectApplicationLowerer.LowerModuleForProperties(modules[index]), modules);
}
