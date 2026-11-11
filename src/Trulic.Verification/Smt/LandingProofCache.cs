using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using Trulic.Compiler.Analysis;

namespace Trulic.Verification.Smt;

/// <summary>
/// The landing proof gate's use of the per-function <see cref="ProofCache"/>
/// (#751). A landing's answer is keyed on its root's transitive Logic Hash
/// (which folds the function's callees and the types it names, so an edit to
/// an alias check moves the key) combined with the landing's own node, alias
/// and ordinal. Answers are stored under the pseudo-module
/// <c>&lt;Module&gt;.landings</c>, so they never collide with the module's
/// forall claims.
/// <para>
/// Lookups and key computation run while subjects are collected, on the
/// coordinating thread. Discharges may run in parallel, so they only queue
/// their answers; <see cref="Commit"/> writes the queue and prunes the keys
/// no landing asked for, on the coordinating thread, because
/// <see cref="ProofCache"/> is not thread-safe.
/// </para>
/// </summary>
public sealed class LandingProofCache
{
    private readonly ProofCache _cache;
    private readonly IReadOnlyDictionary<string, ulong> _targetHashes;
    private readonly ConcurrentQueue<(string Module, ulong Key, VerificationResult Result)> _pending = new();
    private readonly Dictionary<string, HashSet<ulong>> _current = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public LandingProofCache(ProofCache cache, IReadOnlyDictionary<string, ulong> targetHashes)
    {
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _targetHashes = targetHashes ?? throw new ArgumentNullException(nameof(targetHashes));
    }

    private static string Store(string module) => $"{module}.landings";

    /// <summary>The key of one landing, or null where the root has no Logic
    /// Hash (so the answer is never cached).</summary>
    internal ulong? KeyFor(string module, string targetFqn, LandingProofGenerator.Owed landing)
    {
        if (!_targetHashes.TryGetValue(targetFqn, out var target))
            return null;
        var identity = LogicHasher.XxHash64(Encoding.UTF8.GetBytes(
            $"{landing.Type.Name}|{landing.Ordinal}|{landing.InLambda}{(landing.Rebuilt ? "|rebuilt" : "")}"));
        var key = LogicHasher.Combine(LogicHasher.Combine(target, LogicHasher.NodeHash(landing.Node)), identity);
        lock (_gate)
        {
            if (!_current.TryGetValue(module, out var keys))
                _current[module] = keys = new HashSet<ulong>();
            keys.Add(key);
        }
        return key;
    }

    /// <summary>The cached answer for <paramref name="key"/>, or null.</summary>
    internal VerificationResult? TryGet(string module, ulong key)
    {
        lock (_gate)
        {
            if (!_cache.TryGetClaim(Store(module), key, out var claim))
                return null;
            return new VerificationResult(
                EntryName: claim.EntryName,
                SourceFile: claim.SourceFile,
                Line: claim.Line,
                Column: claim.Column,
                State: claim.State,
                Message: claim.Message,
                TargetFunction: claim.TargetFunction,
                Claim: ModuleVcClaim.AliasLanding,
                Reason: claim.Reason,
                Tier: VcTier.Fast);
        }
    }

    /// <summary>Queue an answer. A bounded or failed solver answer
    /// (<c>Unverified</c>) is not stored: a retry may close it.</summary>
    internal void Put(string module, ulong key, VerificationResult result)
    {
        if (result.State is VerificationState.Unverified || result.Reason == VerificationFailureReason.OperationalResourceFailure)
            return;
        _pending.Enqueue((module, key, result));
    }

    /// <summary>Write the queued answers and prune each collected module's
    /// entries to the landings it has now. Call on the coordinating thread
    /// after discharge, then <see cref="ProofCache.Flush"/>.</summary>
    public void Commit()
    {
        lock (_gate)
        {
            while (_pending.TryDequeue(out var put))
            {
                var r = put.Result;
                _cache.PutClaim(Store(put.Module), put.Key, new CachedClaim(
                    r.EntryName, r.SourceFile, r.Line, r.Column, r.State, r.Message, r.TargetFunction,
                    Reason: r.Reason));
            }
            foreach (var (module, keys) in _current)
                _cache.ReconcileModule(Store(module), keys);
        }
    }
}
