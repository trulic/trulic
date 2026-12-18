using System;
using System.Collections.Generic;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Hir;
using Trulic.Verification.Smt;
using Trulic.Compiler.Syntax;

namespace Trulic.Verification;

public static class ProofClaimKeys
{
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

    internal static (ulong Key, ulong Seed) For(
        string moduleName,
        BoundFunctionDecl subject,
        BoundForall block,
        IReadOnlyDictionary<string, ulong>? targetHashes)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var targetFunction = $"{moduleName}.{subject.Name}";
        var seed = LogicHasher.ClaimHash(ContextHash(targetFunction, targetHashes), block, subject, targetFunction, targetHashes);
        return (LogicHasher.WithExampleInputs(seed, subject, targetFunction, targetHashes), seed);
    }

    private static ulong ContextHash(string targetFunction, IReadOnlyDictionary<string, ulong>? targetHashes) =>
        targetHashes is not null && targetHashes.TryGetValue(targetFunction, out var h) ? h : 0UL;

    /// <summary>The typed IR of <c>modules[index]</c> as the property tiers read it, analyzed against
    /// <paramref name="modules"/>.</summary>
    internal static BoundModule Bind(IReadOnlyList<ParsedModule> modules, int index) =>
        EngineModules.BindForPropertyClaims(modules[index], modules);
}
