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
        return (LogicHasher.WithExampleInputs(seed, subject.Verify, block, targetFunction, targetHashes), seed);
    }

    /// <summary>The key and seed of a claim about a transition of <paramref name="host"/>. The block's examples supply
    /// inputs, so they enter the key and leave the seed alone.</summary>
    internal static (ulong Key, ulong Seed) For(
        string moduleName,
        string host,
        BoundTransitions transitions,
        BoundForall block,
        IReadOnlyDictionary<string, ulong>? targetHashes)
    {
        var seed = For(moduleName, host, block, targetHashes);
        return (LogicHasher.WithExampleInputs(seed, transitions.Verify, block, $"{moduleName}.{host}", targetHashes), seed);
    }

    private static ulong ContextHash(string targetFunction, IReadOnlyDictionary<string, ulong>? targetHashes) =>
        targetHashes is not null && targetHashes.TryGetValue(targetFunction, out var h) ? h : 0UL;

    /// <summary>The typed IR of <c>modules[index]</c> as the property tiers read it, analyzed against
    /// <paramref name="modules"/>.</summary>
    internal static BoundModule Bind(IReadOnlyList<ParsedModule> modules, int index) =>
        EngineModules.BindForPropertyClaims(modules[index], modules);

    /// <summary>As <see cref="Bind(IReadOnlyList{ParsedModule}, int)"/>, reusing <paramref name="analyses"/>.</summary>
    internal static BoundModule Bind(IReadOnlyList<ParsedModule> modules, int index, ModuleAnalysisSet analyses) =>
        EngineModules.BindForPropertyClaims(modules[index], analyses);
}
