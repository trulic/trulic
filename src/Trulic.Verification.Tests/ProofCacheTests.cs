using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Tests for <see cref="ProofCache"/> (#207): per-module function-attached
/// entries keyed by claim hash, version-axis invalidation, persistence
/// round-trips, and corruption resilience.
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

    /// <summary>
    /// #786: the release version alone does not key the cache. A prover build
    /// that wrote its entries under the bare release version (the pre-#786 key,
    /// and what a build with different toolchain bytes would still share) must
    /// not be replayed by the current build.
    /// </summary>
    [Fact]
    public void ReleaseVersionAlone_DoesNotKeyTheCache()
    {
        var otherBuild = ProofCache.ForRoot(_root, TrulicVersion.Current);
        otherBuild.PutClaim("M", 42UL, Claim("forall_M_p", VerificationState.Refused));
        otherBuild.Flush();

        Assert.False(ProofCache.ForRoot(_root).TryGetClaim("M", 42UL, out _));
        Assert.Empty(ProofCache.LoadAllEntries(_root));
    }

    /// <summary>
    /// #786: the cache-key axis is the release version plus the fingerprint of
    /// the assemblies that decide a claim, and the current build reads what it
    /// wrote under that key. This pins the key's shape only; the population is
    /// pinned by <see cref="ToolchainAssemblies_AreTheProverClosure"/>, the hash
    /// properties by <see cref="ToolchainFingerprint_IgnoresOrder_AndTracksEveryMember"/>,
    /// and that two prover builds produce two fingerprints is a hand check
    /// (two builds cannot share one test process).
    /// </summary>
    [Fact]
    public void ProofCacheKey_IsReleaseVersionPlusToolchainFingerprint()
    {
        var expected = TrulicVersion.BaseVersion(TrulicVersion.Current) + "+" + TrulicVersion.ToolchainFingerprint(
            TrulicVersion.ToolchainAssemblies().Select(TrulicVersion.AssemblyFingerprint));
        Assert.Equal(expected, TrulicVersion.ProofCacheKey);

        var write = ProofCache.ForRoot(_root);
        write.PutClaim("M", 42UL, Claim("forall_M_p"));
        write.Flush();

        Assert.True(ProofCache.ForRoot(_root).TryGetClaim("M", 42UL, out _));
        Assert.Single(ProofCache.LoadAllEntries(_root));
    }

    [Theory]
    [InlineData("0.1.0-alpha.0.1625", "0.1.0")]
    [InlineData("0.1.0-alpha.0.1626", "0.1.0")]
    [InlineData("1.2.3", "1.2.3")]
    public void BaseVersion_StripsPrereleaseHeight(string input, string expected)
    {
        Assert.Equal(expected, TrulicVersion.BaseVersion(input));
    }

    /// <summary>
    /// #786: the fingerprint population is every assembly whose code decides a
    /// claim — the binder and logic hash, the runtime the sampler executes
    /// against, the policy module, the encoder, and the solver binding — and
    /// the loaded numeric implementations that execute exact conversions.
    /// </summary>
    [Fact]
    public void ToolchainAssemblies_AreTheProverClosure()
    {
        var names = TrulicVersion.ToolchainAssemblies().Select(a => a.GetName().Name).ToList();
        Assert.Equal(
            ["Microsoft.Z3", "System.Private.CoreLib", "System.Runtime.Numerics", "Trulic.Compiler", "Trulic.Runtime", "Trulic.Verification", "Trulic.Verification.Execution"],
            names);
    }

    [Theory]
    [InlineData(typeof(decimal))]
    [InlineData(typeof(System.Numerics.BigInteger))]
    public void ToolchainAssemblies_IncludeTheLoadedNumericImplementation(Type numericType)
    {
        Assert.Contains(numericType.Assembly, TrulicVersion.ToolchainAssemblies());
    }

    [Fact]
    public void ToolchainFingerprint_IgnoresOrder_AndTracksEveryMember()
    {
        const ulong a = 0x1111_2222_3333_4444UL;
        const ulong b = 0x5555_6666_7777_8888UL;
        const ulong c = 0x9999_aaaa_bbbb_ccccUL;

        var fingerprint = TrulicVersion.ToolchainFingerprint([a, b, c]);
        Assert.Matches("^[0-9a-f]{16}$", fingerprint);
        Assert.Equal(fingerprint, TrulicVersion.ToolchainFingerprint([c, a, b]));
        Assert.NotEqual(fingerprint, TrulicVersion.ToolchainFingerprint([a, b, 0xdddd_eeee_ffff_0000UL]));
        Assert.NotEqual(fingerprint, TrulicVersion.ToolchainFingerprint([a, b]));
    }

    [Fact]
    public void AssemblyContentHash_IgnoresVersionAndVcsStamps()
    {
        var a = CompileToMemory("""
            using System.Reflection;
            [assembly: AssemblyVersion("0.1.0.0")]
            [assembly: AssemblyFileVersion("0.1.0.10")]
            [assembly: AssemblyInformationalVersion("0.1.0-alpha.0.1625+aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
            [assembly: AssemblyMetadata("RepositoryUrl", "https://example.invalid/a")]
            public static class Probe
            {
                public const int Limit = 42;
                public static int Eval() => "hello".Length + Limit + new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }[0];
            }
            """, deterministic: false);
        var b = CompileToMemory("""
            using System.Reflection;
            [assembly: AssemblyVersion("0.1.0.0")]
            [assembly: AssemblyFileVersion("0.1.0.99")]
            [assembly: AssemblyInformationalVersion("0.1.0-alpha.0.9999+bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb")]
            [assembly: AssemblyMetadata("RepositoryUrl", "https://example.invalid/b")]
            public static class Probe
            {
                public const int Limit = 42;
                public static int Eval() => "hello".Length + Limit + new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }[0];
            }
            """, deterministic: false);

        Assert.NotEqual(a.ToArray(), b.ToArray());
        Assert.Equal(TrulicVersion.AssemblyContentHash(a), TrulicVersion.AssemblyContentHash(b));
    }

    [Fact]
    public void AssemblyContentHash_ChangesOnSemanticEdits()
    {
        const string baseline = """
            using System;
            public static class Probe
            {
                public const int Limit = 42;
                [Obsolete("v1")]
                public static int Eval()
                {
                    ReadOnlySpan<byte> data = [1, 2, 3, 4, 5, 6, 7, 8];
                    return "hello".Length + Limit + data[0];
                }
            }
            """;
        var baseHash = TrulicVersion.AssemblyContentHash(CompileToMemory(baseline, resourceText: "res-v1"));

        var ilChanged = TrulicVersion.AssemblyContentHash(CompileToMemory(baseline.Replace("data[0]", "data[1]"), resourceText: "res-v1"));
        var stringChanged = TrulicVersion.AssemblyContentHash(CompileToMemory(baseline.Replace("\"hello\"", "\"world\""), resourceText: "res-v1"));
        var constChanged = TrulicVersion.AssemblyContentHash(CompileToMemory(baseline.Replace("Limit = 42", "Limit = 43"), resourceText: "res-v1"));
        var attrChanged = TrulicVersion.AssemblyContentHash(CompileToMemory(baseline.Replace("[Obsolete(\"v1\")]", "[Obsolete(\"v2\")]"), resourceText: "res-v1"));
        var rvaChanged = TrulicVersion.AssemblyContentHash(CompileToMemory(baseline.Replace("[1, 2, 3, 4, 5, 6, 7, 8]", "[1, 2, 3, 4, 5, 6, 7, 9]"), resourceText: "res-v1"));
        var resourceChanged = TrulicVersion.AssemblyContentHash(CompileToMemory(baseline, resourceText: "res-v2"));

        Assert.NotEqual(baseHash, ilChanged);
        Assert.NotEqual(baseHash, stringChanged);
        Assert.NotEqual(baseHash, constChanged);
        Assert.NotEqual(baseHash, attrChanged);
        Assert.NotEqual(baseHash, rvaChanged);
        Assert.NotEqual(baseHash, resourceChanged);
    }

    private static MemoryStream CompileToMemory(string source, bool deterministic = true, string? resourceText = null)
    {
        var refs = new[] { typeof(object).Assembly.Location, typeof(ReadOnlySpan<byte>).Assembly.Location }
            .Distinct(StringComparer.Ordinal)
            .Select(p => MetadataReference.CreateFromFile(p));
        var compilation = CSharpCompilation.Create(
            "Trulic.Probe",
            [CSharpSyntaxTree.ParseText(source)],
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, deterministic: deterministic));
        var pe = new MemoryStream();
        ResourceDescription[]? resources = resourceText is null
            ? null
            : [new ResourceDescription("Probe.txt", () => new MemoryStream(Encoding.UTF8.GetBytes(resourceText)), isPublic: true)];
        var emit = compilation.Emit(pe, manifestResources: resources);
        Assert.True(emit.Success, string.Join('\n', emit.Diagnostics));
        pe.Position = 0;
        return pe;
    }

    [Fact]
    public void PutThenGet_Hits_InSameInstance()
    {
        var cache = ProofCache.ForRoot(_root, "1.0.0");
        cache.PutClaim("M", 42UL, Claim("forall_M_p"));

        Assert.True(cache.TryGetClaim("M", 42UL, out var got));
        Assert.Equal("forall_M_p", got.EntryName);
    }

    [Fact]
    public void Get_Misses_ForUnknownKey()
    {
        var cache = ProofCache.ForRoot(_root, "1.0.0");
        cache.PutClaim("M", 42UL, Claim("forall_M_p"));

        Assert.False(cache.TryGetClaim("M", 99UL, out _));
        Assert.False(cache.TryGetClaim("Other", 42UL, out _));
    }

    [Fact]
    public void Claims_PersistAcrossFlushAndReopen()
    {
        var write = ProofCache.ForRoot(_root, "1.0.0");
        write.PutClaim("M", 7UL, Claim("forall_M_p", VerificationState.Refused));
        write.Flush();

        var read = ProofCache.ForRoot(_root, "1.0.0");
        Assert.True(read.TryGetClaim("M", 7UL, out var got));
        Assert.Equal(VerificationState.Refused, got.State);
    }

    [Fact]
    public void ExternTaintReason_PersistsAcrossFlushAndReopen()
    {
        // The extern-taint reason rides on the cached claim, so a cache hit
        // reports TRULIC3013 like a fresh discharge does.
        var write = ProofCache.ForRoot(_root, "1.0.0");
        write.PutClaim("M", 9UL, Claim("forall_M_p", VerificationState.Unverified)
            with { Reason = VerificationFailureReason.ExternTaint });
        write.Flush();

        var read = ProofCache.ForRoot(_root, "1.0.0");
        Assert.True(read.TryGetClaim("M", 9UL, out var got));
        Assert.Equal(VerificationState.Unverified, got.State);
        Assert.Equal(VerificationFailureReason.ExternTaint, got.Reason);
    }

    [Fact]
    public void VersionMismatch_InvalidatesClaims()
    {
        var v1 = ProofCache.ForRoot(_root, "1.0.0");
        v1.PutClaim("M", 7UL, Claim("forall_M_p"));
        v1.Flush();

        var v2 = ProofCache.ForRoot(_root, "2.0.0");
        Assert.False(v2.TryGetClaim("M", 7UL, out _));

        // Writing under the new version replaces the stale file rather than
        // merging the old entry.
        v2.PutClaim("M", 8UL, Claim("forall_M_q"));
        v2.Flush();
        var reopened = ProofCache.ForRoot(_root, "2.0.0");
        Assert.False(reopened.TryGetClaim("M", 7UL, out _));
        Assert.True(reopened.TryGetClaim("M", 8UL, out _));
    }

    [Fact]
    public void LoadAllClaims_ReturnsSortedEntries_RespectingVersion()
    {
        var cache = ProofCache.ForRoot(_root, "1.0.0");
        cache.PutClaim("M", 1UL, new CachedClaim("forall_b", "b.trulic", 2, 1, VerificationState.Verified, null, "M.B"));
        cache.PutClaim("M", 2UL, new CachedClaim("forall_a", "a.trulic", 1, 1, VerificationState.Failed, "bad", "M.A"));
        cache.Flush();

        var all = ProofCache.LoadAllEntries(_root, "1.0.0");
        Assert.Equal(2, all.Count);
        // Sorted by source file then line: a.trulic before b.trulic.
        Assert.Equal("forall_a", all[0].Claim.EntryName);

        // A different version sees nothing.
        Assert.Empty(ProofCache.LoadAllEntries(_root, "9.9.9"));
    }

    [Fact]
    public void LoadAllClaims_EmptyWhenNoCacheDir()
    {
        var fresh = Path.Combine(_root, "nope");
        Assert.Empty(ProofCache.LoadAllEntries(fresh, "1.0.0"));
    }

    [Fact]
    public void CorruptCacheFile_TreatedAsEmpty()
    {
        var dir = Path.Combine(_root, ".trulic", "proof-cache");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "M.json"), "{ this is not valid json ");

        var cache = ProofCache.ForRoot(_root, "1.0.0");
        Assert.False(cache.TryGetClaim("M", 7UL, out _));
        Assert.Empty(ProofCache.LoadAllEntries(_root, "1.0.0"));
    }

    [Fact]
    public void NullEntries_TreatedAsEmpty_NoThrow()
    {
        // A hand-edited / partially-written file with a null `entries` (or a
        // null claim value) must be treated as an empty cache, never an NRE.
        var dir = Path.Combine(_root, ".trulic", "proof-cache");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "M.json"), """{ "version": "1.0.0", "entries": null }""");
        File.WriteAllText(Path.Combine(dir, "N.json"), """{ "version": "1.0.0", "entries": { "000000000000002a": null } }""");

        var cache = ProofCache.ForRoot(_root, "1.0.0");
        Assert.False(cache.TryGetClaim("M", 7UL, out _));
        Assert.False(cache.TryGetClaim("N", 42UL, out _));
        Assert.Empty(ProofCache.LoadAllEntries(_root, "1.0.0"));

        // Writing into a file that deserialized with a null entries map still
        // works (the map was coalesced to empty).
        cache.PutClaim("M", 7UL, Claim("forall_M_p"));
        Assert.True(cache.TryGetClaim("M", 7UL, out _));
    }

    [Fact]
    public void PutClaim_PrunesPriorEntryForSameIdentity_OnLogicDrift()
    {
        var cache = ProofCache.ForRoot(_root, "1.0.0");
        // Same identity (EntryName + TargetFunction), different logic hash.
        cache.PutClaim("M", 10UL, Claim("forall_M_p"));
        cache.PutClaim("M", 20UL, Claim("forall_M_p"));
        cache.Flush();

        // The drifted (old-hash) entry is gone; only the latest survives, so
        // LoadAllEntries won't list it forever.
        var all = ProofCache.LoadAllEntries(_root, "1.0.0");
        var entry = Assert.Single(all);
        Assert.Equal(20UL, entry.ClaimKey);
        Assert.False(cache.TryGetClaim("M", 10UL, out _));
        Assert.True(cache.TryGetClaim("M", 20UL, out _));
    }

    [Fact]
    public void PutClaim_KeepsDistinctIdentities()
    {
        var cache = ProofCache.ForRoot(_root, "1.0.0");
        // Different EntryName: not superseded, both retained.
        cache.PutClaim("M", 10UL, Claim("forall_M_p"));
        cache.PutClaim("M", 20UL, Claim("forall_M_q"));

        Assert.True(cache.TryGetClaim("M", 10UL, out _));
        Assert.True(cache.TryGetClaim("M", 20UL, out _));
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
        cache.PutClaim("A/B", 5UL, Claim("forall_AB"));
        cache.Flush();

        var reopen = ProofCache.ForRoot(_root, "1.0.0");
        Assert.True(reopen.TryGetClaim("A/B", 5UL, out _));
    }

    [Fact]
    public void NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => ProofCache.ForRoot(null!, "1.0.0"));
        Assert.Throws<ArgumentNullException>(() => ProofCache.ForRoot(_root, null!));
        Assert.Throws<ArgumentNullException>(() => ProofCache.LoadAllEntries(null!, "1.0.0"));

        var cache = ProofCache.ForRoot(_root, "1.0.0");
        Assert.Throws<ArgumentNullException>(() => cache.PutClaim("M", 1UL, null!));
        Assert.Throws<ArgumentNullException>(() => cache.ReconcileModule(null!, new HashSet<ulong>()));
        Assert.Throws<ArgumentNullException>(() => cache.ReconcileModule("M", null!));
    }

    // ----- #482: collision-free cache file names -----

    [Fact]
    public void ModuleNames_CollidingUnderSanitization_DoNotShareOneCacheFile()
    {
        // "A/B" (path separator sanitized to '_') and the literal "A_B" produce
        // the same readable prefix; before the hash suffix they mapped to one
        // `.json` path and the second Flush silently discarded the first
        // module's entries every run (#482).
        var cache = ProofCache.ForRoot(_root, "1.0.0");
        cache.PutClaim("A/B", 1UL, Claim("forall_slash"));
        cache.PutClaim("A_B", 2UL, Claim("forall_underscore"));
        cache.Flush();

        var reopen = ProofCache.ForRoot(_root, "1.0.0");
        Assert.True(reopen.TryGetClaim("A/B", 1UL, out var slash));
        Assert.Equal("forall_slash", slash.EntryName);
        Assert.True(reopen.TryGetClaim("A_B", 2UL, out var underscore));
        Assert.Equal("forall_underscore", underscore.EntryName);

        var files = Directory.GetFiles(Path.Combine(_root, ".trulic", "proof-cache"), "*.json");
        Assert.Equal(2, files.Length);
    }

    [Fact]
    public void Flush_PurgesLegacyNamedOrphanFiles()
    {
        // A cache written before the collision-free naming change uses
        // `<sanitized>.json` with no hash suffix. Left in place it would be read
        // by LoadAllEntries forever (a reintroduced #427 phantom), so the next
        // flush purges it while keeping current-scheme files.
        var dir = Path.Combine(_root, ".trulic", "proof-cache");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Legacy.json"),
            """{ "version": "1.0.0", "entries": {} }""");

        var cache = ProofCache.ForRoot(_root, "1.0.0");
        cache.PutClaim("Fresh", 1UL, Claim("forall_fresh"));
        cache.Flush();

        var names = Directory.GetFiles(dir, "*.json").Select(Path.GetFileName).ToList();
        Assert.DoesNotContain("Legacy.json", names);
        Assert.Contains(names, f => f!.StartsWith("Fresh-", StringComparison.Ordinal));
    }

    [Fact]
    public void ModuleNames_DifferingOnlyInCase_DoNotShareOneCacheFile()
    {
        // On a case-insensitive filesystem "Orders" and "orders" collide under
        // the old scheme; the case-sensitive hash suffix keeps them distinct.
        var cache = ProofCache.ForRoot(_root, "1.0.0");
        cache.PutClaim("Orders", 1UL, Claim("forall_upper"));
        cache.PutClaim("orders", 2UL, Claim("forall_lower"));
        cache.Flush();

        var reopen = ProofCache.ForRoot(_root, "1.0.0");
        Assert.True(reopen.TryGetClaim("Orders", 1UL, out var upper));
        Assert.Equal("forall_upper", upper.EntryName);
        Assert.True(reopen.TryGetClaim("orders", 2UL, out var lower));
        Assert.Equal("forall_lower", lower.EntryName);
    }

    // ----- #427: cross-process superseded-entry pruning -----

    [Fact]
    public void ReconcileModule_DropsEntriesNotInCurrentKeys_AndPersistsAcrossProcesses()
    {
        var write = ProofCache.ForRoot(_root, "1.0.0");
        write.PutClaim("M", 10UL, Claim("forall_M_p")); // superseded (renamed away)
        write.PutClaim("M", 20UL, Claim("forall_M_q")); // stale (logic drifted)
        write.PutClaim("M", 30UL, Claim("forall_M_r")); // current
        write.Flush();

        // A separate process opens the same on-disk cache and reconciles M
        // against the only claim that still exists.
        var other = ProofCache.ForRoot(_root, "1.0.0");
        other.ReconcileModule("M", new HashSet<ulong> { 30UL });
        other.Flush();

        // A third reader now sees just the live
        // entry — the phantom stale entries cleared cross-process.
        var seen = ProofCache.LoadAllEntries(_root, "1.0.0");
        var only = Assert.Single(seen);
        Assert.Equal(30UL, only.ClaimKey);
        Assert.Equal("forall_M_r", only.Claim.EntryName);
    }

    [Fact]
    public void ReconcileModule_KeepsEntriesWhoseKeyIsStillCurrent()
    {
        var write = ProofCache.ForRoot(_root, "1.0.0");
        write.PutClaim("M", 10UL, Claim("forall_M_p"));
        write.PutClaim("M", 20UL, Claim("forall_M_q"));
        write.Flush();

        var other = ProofCache.ForRoot(_root, "1.0.0");
        other.ReconcileModule("M", new HashSet<ulong> { 10UL, 20UL });
        other.Flush();

        Assert.Equal(2, ProofCache.LoadAllEntries(_root, "1.0.0").Count);
    }

    [Fact]
    public void ReconcileModule_EmptyCurrentKeys_ClearsDeletedModuleClaims()
    {
        var write = ProofCache.ForRoot(_root, "1.0.0");
        write.PutClaim("M", 10UL, Claim("forall_M_p"));
        write.Flush();

        var other = ProofCache.ForRoot(_root, "1.0.0");
        other.ReconcileModule("M", new HashSet<ulong>());
        other.Flush();

        Assert.Empty(ProofCache.LoadAllEntries(_root, "1.0.0"));
    }

    [Fact]
    public void ReconcileModule_DifferentVersionFile_IsLeftUntouched()
    {
        var v1 = ProofCache.ForRoot(_root, "1.0.0");
        v1.PutClaim("M", 10UL, Claim("forall_M_p"));
        v1.Flush();

        // A newer-version instance reconciling against no current keys must not
        // rewrite the old-version file (its entries are already ignored on read
        // and cleared on the next same-version write).
        var v2 = ProofCache.ForRoot(_root, "2.0.0");
        v2.ReconcileModule("M", new HashSet<ulong>());
        v2.Flush();

        // The original file still deserializes under its own version.
        Assert.Single(ProofCache.LoadAllEntries(_root, "1.0.0"));
    }
}
