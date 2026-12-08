using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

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

    internal static ModuleDecl Normalize(
        IReadOnlyList<ModuleDecl> modules,
        int index,
        IReadOnlyDictionary<(string Module, string Function), bool> calleeEmits)
    {
        var lowered = SubjectApplicationLowerer.LowerModuleForProperties(modules[index]);
        var (scope, lookup) = UfcsRewriter.BuildSubstitutedScope(modules, index, lowered);
        return UfcsRewriter.RewriteModule(
            lowered,
            allModules: scope,
            moduleLookup: lookup,
            calleeEmits: calleeEmits);
    }
}
