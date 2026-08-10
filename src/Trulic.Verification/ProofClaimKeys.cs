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
/// Shared by the discharge dispatcher (which keys cache reads/writes) and
/// <c>compile proof status</c> (which re-derives the current keys from source
/// to detect drift) so the two can never compute keys differently.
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

    /// <summary>Identity of a claim as it appears in the cache / status table.</summary>
    public sealed record ClaimIdentity(string EntryName, string TargetFunction, string SourceFile, int Line);

    /// <summary>
    /// The current claim keys for every <c>proof</c> / <c>conjecture</c> in
    /// the module set, mapped to their identity. UFCS is lowered and target
    /// hashes are computed the same way the dispatcher does, so the keys match
    /// the cache's keys exactly.
    /// </summary>
    public static IReadOnlyDictionary<ulong, ClaimIdentity> ForSource(
        IReadOnlyList<ModuleDecl> modules,
        IReadOnlyList<string> modulePaths)
    {
        ArgumentNullException.ThrowIfNull(modules);
        ArgumentNullException.ThrowIfNull(modulePaths);

        var targetHashes = LogicHasher.ComputeTargetHashes(modules);
        // Once per project, not once per module (ProjectWideWorkPlacementTests).
        var calleeEmits = UfcsRewriter.BuildCalleeEmits(modules);
        var result = new Dictionary<ulong, ClaimIdentity>();

        for (int i = 0; i < modules.Count; i++)
        {
            // Normalize identically to the discharge dispatcher — lower the
            // subject keyword `it` (ADR-0012) before UFCS — so the claim key a
            // non-leading `it(...)` row is stored under during verify matches the
            // one `proof status` reconciles against (else a fresh claim reads as
            // stale/uncached).
            var module = Normalize(modules, i, calleeEmits);
            var sourceFile = i < modulePaths.Count ? modulePaths[i] : "";

            foreach (var fn in module.Declarations.OfType<FunctionDecl>())
            {
                foreach (var proof in fn.ProofBlocks)
                {
                    var key = For(module.Name, fn.Name, proof, targetHashes);
                    result[key] = new ClaimIdentity(
                        $"proof_{fn.Name}_{Sanitize(proof.Name)}",
                        $"{module.Name}.{fn.Name}", sourceFile, proof.Location.Line);
                }
                foreach (var conjecture in fn.ConjectureBlocks)
                {
                    var key = For(module.Name, fn.Name, conjecture, targetHashes);
                    result[key] = new ClaimIdentity(
                        $"conjecture_{fn.Name}_{Sanitize(conjecture.Name)}",
                        $"{module.Name}.{fn.Name}", sourceFile, conjecture.Location.Line);
                }
            }
        }

        return result;
    }

    /// <summary>
    /// The ONE normalization a proof/conjecture claim is keyed on: lower the
    /// subject keyword <c>it</c> (ADR-0012), then lower UFCS against the
    /// module's import CLOSURE. Both the key builder above and
    /// <c>ProofConjectureDispatcher</c> call this rather than each spelling it,
    /// because a claim key computed from a differently-lowered tree reads as
    /// stale on every run — "must match" enforced by construction instead of by
    /// comment.
    /// <para>
    /// The closure is not optional. A module-local rewrite starves the alias
    /// index and the variant domains, so a proof row over an imported alias or
    /// union lowers differently from the program the runtime executes (#638
    /// review G1, same class); the scope substitutes the LOWERED module for its
    /// original so the two halves agree.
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

    // Mirror ProofConjectureDispatcher.Sanitize so reconstructed entry names
    // match the dispatcher's exactly.
    internal static string Sanitize(string name)
    {
        var sb = new System.Text.StringBuilder(name.Length);
        foreach (var c in name)
            sb.Append(char.IsLetterOrDigit(c) ? c : '_');
        return sb.ToString();
    }
}
