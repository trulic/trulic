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

        if (targetHashes is not null)
        {
            var tokens = LogicHasher.NameTokens(block);
            foreach (var dependency in targetHashes
                .Where(kv => !string.Equals(kv.Key, targetFunction, StringComparison.Ordinal)
                    && tokens.Contains(SimpleName(kv.Key)))
                .OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                contextHash = LogicHasher.Combine(contextHash, dependency.Value);
            }
        }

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
        var result = new Dictionary<ulong, ClaimIdentity>();

        for (int i = 0; i < modules.Count; i++)
        {
            var module = UfcsRewriter.RewriteModule(modules[i]);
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

    // Mirror ProofConjectureDispatcher.Sanitize so reconstructed entry names
    // match the dispatcher's exactly.
    internal static string Sanitize(string name)
    {
        var sb = new System.Text.StringBuilder(name.Length);
        foreach (var c in name)
            sb.Append(char.IsLetterOrDigit(c) ? c : '_');
        return sb.ToString();
    }

    private static string SimpleName(string qualified)
    {
        var idx = qualified.LastIndexOf('.');
        return idx >= 0 ? qualified[(idx + 1)..] : qualified;
    }
}
