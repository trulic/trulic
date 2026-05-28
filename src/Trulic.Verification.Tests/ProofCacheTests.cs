using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Tests for <see cref="ProofCache"/> (#207): per-module function-attached
/// entries keyed by claim hash, the whole-tree-keyed module-VC store,
/// version-axis invalidation, persistence round-trips, and corruption
/// resilience.
/// </summary>
public sealed class ProofCacheTests : IDisposable
{
    private readonly string _root;

    public ProofCacheTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "trulic-cache-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private static CachedClaim Claim(string name, VerificationState state = VerificationState.Verified) =>
        new(name, "M.trulic", 1, 1, state, null, "M.Fn");

    [Fact]
    public void Version_IsNonEmpty()
    {
        Assert.False(string.IsNullOrEmpty(TrulicVersion.Current));
    }

    [Fact]
    public void PutThenGet_Hits_InSameInstance()
    {
        var cache = ProofCache.ForRoot(_root, "1.0.0");
        cache.PutClaim("M", 42UL, Claim("proof_M_p"));

        Assert.True(cache.TryGetClaim("M", 42UL, out var got));
        Assert.Equal("proof_M_p", got.EntryName);
    }

    [Fact]
    public void Get_Misses_ForUnknownKey()
    {
        var cache = ProofCache.ForRoot(_root, "1.0.0");
        cache.PutClaim("M", 42UL, Claim("proof_M_p"));

        Assert.False(cache.TryGetClaim("M", 99UL, out _));
        Assert.False(cache.TryGetClaim("Other", 42UL, out _));
    }

    [Fact]
    public void Claims_PersistAcrossFlushAndReopen()
    {
        var write = ProofCache.ForRoot(_root, "1.0.0");
        write.PutClaim("M", 7UL, Claim("proof_M_p", VerificationState.Refused));
        write.Flush();

        var read = ProofCache.ForRoot(_root, "1.0.0");
        Assert.True(read.TryGetClaim("M", 7UL, out var got));
        Assert.Equal(VerificationState.Refused, got.State);
    }

    [Fact]
    public void VersionMismatch_InvalidatesClaims()
    {
        var v1 = ProofCache.ForRoot(_root, "1.0.0");
        v1.PutClaim("M", 7UL, Claim("proof_M_p"));
        v1.Flush();

        var v2 = ProofCache.ForRoot(_root, "2.0.0");
        Assert.False(v2.TryGetClaim("M", 7UL, out _));

        // Writing under the new version replaces the stale file rather than
        // merging the old entry.
        v2.PutClaim("M", 8UL, Claim("proof_M_q"));
        v2.Flush();
        var reopened = ProofCache.ForRoot(_root, "2.0.0");
        Assert.False(reopened.TryGetClaim("M", 7UL, out _));
        Assert.True(reopened.TryGetClaim("M", 8UL, out _));
    }

    [Fact]
    public void ModuleVcs_HitOnMatchingTreeHash_MissOnChange()
    {
        var cache = ProofCache.ForRoot(_root, "1.0.0");
        cache.PutModuleVcs(0xABCUL, new[] { Claim("vc_M_Check") });
        cache.Flush();

        var reopen = ProofCache.ForRoot(_root, "1.0.0");
        Assert.True(reopen.TryGetModuleVcs(0xABCUL, out var hits));
        Assert.Single(hits);
        Assert.False(reopen.TryGetModuleVcs(0xDEFUL, out var misses));
        Assert.Empty(misses);
    }

    [Fact]
    public void LoadAllClaims_ReturnsSortedEntries_RespectingVersion()
    {
        var cache = ProofCache.ForRoot(_root, "1.0.0");
        cache.PutClaim("M", 1UL, new CachedClaim("proof_b", "b.trulic", 2, 1, VerificationState.Verified, null, "M.B"));
        cache.PutClaim("M", 2UL, new CachedClaim("proof_a", "a.trulic", 1, 1, VerificationState.Failed, "bad", "M.A"));
        cache.PutModuleVcs(0x1UL, new[] { new CachedClaim("vc_M_Check", "z.trulic", 9, 1, VerificationState.Verified, null, "M.C") });
        cache.Flush();

        var all = ProofCache.LoadAllClaims(_root, "1.0.0");
        Assert.Equal(3, all.Count);
        // Sorted by source file then line: a.trulic before b.trulic.
        Assert.Equal("proof_a", all[0].EntryName);

        // A different version sees nothing.
        Assert.Empty(ProofCache.LoadAllClaims(_root, "9.9.9"));
    }

    [Fact]
    public void LoadAllClaims_EmptyWhenNoCacheDir()
    {
        var fresh = Path.Combine(_root, "nope");
        Assert.Empty(ProofCache.LoadAllClaims(fresh, "1.0.0"));
    }

    [Fact]
    public void CorruptCacheFile_TreatedAsEmpty()
    {
        var dir = Path.Combine(_root, ".trulic", "proof-cache");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "M.json"), "{ this is not valid json ");

        var cache = ProofCache.ForRoot(_root, "1.0.0");
        Assert.False(cache.TryGetClaim("M", 7UL, out _));
        Assert.Empty(ProofCache.LoadAllClaims(_root, "1.0.0"));
    }

    [Fact]
    public void Flush_IsNoOp_WhenNothingDirty()
    {
        var cache = ProofCache.ForRoot(_root, "1.0.0");
        cache.Flush();
        Assert.False(Directory.Exists(cache.CacheDirectory));
    }

    [Fact]
    public void ModuleNameWithSeparators_IsSanitizedAndRoundTrips()
    {
        var cache = ProofCache.ForRoot(_root, "1.0.0");
        cache.PutClaim("A/B", 5UL, Claim("proof_AB"));
        cache.Flush();

        var reopen = ProofCache.ForRoot(_root, "1.0.0");
        Assert.True(reopen.TryGetClaim("A/B", 5UL, out _));
    }

    [Fact]
    public void NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => ProofCache.ForRoot(null!, "1.0.0"));
        Assert.Throws<ArgumentNullException>(() => ProofCache.ForRoot(_root, null!));
        Assert.Throws<ArgumentNullException>(() => ProofCache.LoadAllClaims(null!, "1.0.0"));

        var cache = ProofCache.ForRoot(_root, "1.0.0");
        Assert.Throws<ArgumentNullException>(() => cache.PutClaim("M", 1UL, null!));
        Assert.Throws<ArgumentNullException>(() => cache.PutModuleVcs(1UL, null!));
    }
}
