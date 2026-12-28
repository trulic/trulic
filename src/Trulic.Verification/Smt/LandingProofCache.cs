using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using Trulic.Compiler.Analysis;

namespace Trulic.Verification.Smt;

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

    internal ulong? KeyFor(string module, string targetFqn, LandingProofGenerator.Owed landing)
    {
        if (!_targetHashes.TryGetValue(targetFqn, out var target))
            return null;
        var identity = LogicHasher.XxHash64(Encoding.UTF8.GetBytes(
            $"{landing.Type.Name}|{landing.Ordinal}|{landing.InLambda}{(landing.Rebuilt ? "|rebuilt" : "")}{(landing.Hidden ? "|hidden" : "")}"));
        var key = LogicHasher.Combine(LogicHasher.Combine(target, LogicHasher.HirNodeHash(landing.BoundNode)), identity);
        lock (_gate)
        {
            if (!_current.TryGetValue(module, out var keys))
                _current[module] = keys = new HashSet<ulong>();
            keys.Add(key);
        }
        return key;
    }

    internal VerificationResult? TryGet(string module, ulong key)
    {
        lock (_gate)
        {
            if (!_cache.TryGetClaim(Store(module), key, out var claim))
                return null;
            VerificationWork.Current.Value?.Count("landingHit");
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
                Tier: VcTier.Fast,
                Help: claim.Help);
        }
    }

    internal void Put(string module, ulong key, VerificationResult result)
    {
        if (result.State is VerificationState.Unverified || result.Reason == VerificationFailureReason.OperationalResourceFailure)
            return;
        _pending.Enqueue((module, key, result));
    }

    public void Commit()
    {
        lock (_gate)
        {
            while (_pending.TryDequeue(out var put))
            {
                var r = put.Result;
                _cache.PutClaim(Store(put.Module), put.Key, new CachedClaim(
                    r.EntryName, r.SourceFile, r.Line, r.Column, r.State, r.Message, r.TargetFunction,
                    Reason: r.Reason, Help: r.Help));
            }
            foreach (var (module, keys) in _current)
                _cache.ReconcileModule(Store(module), keys);
        }
    }
}
