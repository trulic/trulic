using System;
using System.Collections.Generic;
using System.Linq;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Ast;

namespace Trulic.Verification;

/// <summary>
/// Computes the discharge-cache key of a <c>proof</c> / <c>conjecture</c>
/// claim from the target function's transitive Logic Hash, the transitive
/// hashes of declarations referenced by the claim itself, and the block
/// content hash.
/// </summary>
public static class ProofClaimKeys
{
    /// <summary>The cache key for a single claim block on a function.</summary>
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

        // Fold in the declarations the claim block references. Those referenced
        // only from spec blocks are absent from the target's transitive Logic
        // Hash (which excludes them), so without this an edit to such a helper
        // would replay a stale result; declarations also used by the function
        // body are already in the target hash, so re-folding them is harmless.
        // Shared with the verify descriptor path so both resolve dependencies
        // the same way ComputeTargetHashes does.
        contextHash = LogicHasher.FoldReferencedDependencies(
            contextHash, block, targetFunction, targetHashes);

        return LogicHasher.Combine(contextHash, LogicHasher.NodeHash(block));
    }

    /// <summary>
    /// The ONE normalization a proof/conjecture claim is keyed on: lower the
    /// subject keyword <c>it</c> (ADR-0012), then lower UFCS against the
    /// module's import CLOSURE. <c>ProofConjectureDispatcher</c> calls this
    /// rather than spelling it, because a claim key computed from a
    /// differently-lowered tree reads as stale on every run.
    /// <para>
    /// The closure is not optional. A module-local rewrite starves the alias
    /// index and the variant domains, so a proof row over an imported alias or
    /// union lowers differently from the program the runtime executes; the
    /// scope substitutes the LOWERED module for its original so the two halves
    /// agree.
    /// </para>
    /// </summary>
    /// <param name="calleeEmits">
    /// The emitted-shape oracle over <paramref name="modules"/>, built ONCE by
    /// the caller's loop — `it`-lowering neither adds nor removes an
    /// <c>emit</c>, so the map is the same for every index, and letting the
    /// rewrite rebuild it per module is a whole-project inference in a
    /// per-module method (ProjectWideWorkPlacementTests).
    /// </param>
    internal static ModuleDecl Normalize(
        IReadOnlyList<ModuleDecl> modules,
        int index,
        IReadOnlyDictionary<(string Module, string Function), bool> calleeEmits)
    {
        var lowered = SubjectApplicationLowerer.LowerModuleForProperties(modules[index]);
        // One pass for both: the scope and the lookup over it are built by the
        // same walk, so this per-module method makes ONE traversal of the module
        // set rather than two. The first-wins rule stays the owner's — see
        // `BuildSubstitutedScope`, which sits beside `BuildModuleLookup` and is
        // pinned against it.
        var (scope, lookup) = UfcsRewriter.BuildSubstitutedScope(modules, index, lowered);
        return UfcsRewriter.RewriteModule(
            lowered,
            allModules: scope,
            moduleLookup: lookup,
            calleeEmits: calleeEmits);
    }
}
