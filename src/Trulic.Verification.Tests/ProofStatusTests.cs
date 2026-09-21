using System;
using System.IO;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// Tests for <see cref="ProofStatus"/> and <see cref="ProofClaimKeys"/> (#207):
/// status reconciliation (fresh / stale / never-discharged), the committable
/// sidecar, and the shared claim-key contract.
/// </summary>
public sealed class ProofStatusTests : IDisposable
{
    private readonly string _root;

    public ProofStatusTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "trulic-status-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    private const string Source = """
        module Test.S

        pure Double(n: Integer): Integer
          verify "concrete" { (3) == 6 }
          proof "double is plus self" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n + n
          }
          conjecture "double sampled" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n + n
          }
        {
          return n * 2;
        }
        """;

    private string[] Write(string content)
    {
        var path = Path.Combine(_root, "src.trulic");
        File.WriteAllText(path, content);
        return new[] { path };
    }

    private static (ModuleDecl Module, string Path) Module(string[] files) =>
        (TrulicParser.Parse(File.ReadAllText(files[0])), files[0]);

    [Fact]
    public void Compute_ReportsFreshCachedClaim()
    {
        var files = Write(Source);
        VerifyRunner.RunFiles(files, cacheRoot: _root);

        var (module, path) = Module(files);
        var rows = ProofStatus.Compute(_root, new[] { module }, new[] { path });

        var proof = Assert.Single(rows, r => r.EntryName.StartsWith("proof_", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.False(proof.IsStale);
    }

    [Fact]
    public void Compute_FlagsDriftedCacheAsStale_AndNewClaimAsUncached()
    {
        var files = Write(Source);
        VerifyRunner.RunFiles(files, cacheRoot: _root);

        // Change the implementation. The cached entry keyed on the old logic
        // is now stale; the current claim has a new key and is uncached.
        var changed = Source.Replace("return n * 2;", "return n * 3;");
        File.WriteAllText(files[0], changed);
        var (module, path) = Module(files);

        var rows = ProofStatus.Compute(_root, new[] { module }, new[] { path });
        var proofRows = rows.Where(r => r.EntryName.StartsWith("proof_", StringComparison.Ordinal)).ToList();

        Assert.Contains(proofRows, r => r.IsStale);
        Assert.Contains(proofRows, r => r.State is null && !r.IsStale);
    }

    [Fact]
    public void Compute_NoCache_ReportsAllClaimsAsUncached()
    {
        var files = Write(Source);
        var (module, path) = Module(files);

        var rows = ProofStatus.Compute(_root, new[] { module }, new[] { path });

        var proof = Assert.Single(rows, r => r.EntryName.StartsWith("proof_", StringComparison.Ordinal));
        Assert.Null(proof.State);
        Assert.False(proof.IsStale);
    }

    [Fact]
    public void ExportSidecar_WritesCachedClaims_AndReturnsCount()
    {
        var files = Write(Source);
        VerifyRunner.RunFiles(files, cacheRoot: _root);

        var outPath = Path.Combine(_root, "verify", "proof-status.json");
        var count = ProofStatus.ExportSidecar(_root, outPath);

        Assert.True(count >= 1);
        Assert.True(File.Exists(outPath));
        var json = File.ReadAllText(outPath);
        Assert.Contains("proof_Double_double_is_plus_self", json);
        Assert.Contains("Verified", json);
        Assert.Contains("claimHash", json);
    }

    [Fact]
    public void ExportSidecar_KeepsSameNamedClaimsFromDifferentModules()
    {
        // Two modules each define `Double` with identically-labelled proof
        // and conjecture blocks. Their EntryName (proof_Double_… /
        // conjecture_Double_…) is identical across modules; only the
        // module-qualified TargetFunction (Test.A.Double vs Test.B.Double)
        // differs. Keying the sidecar by EntryName alone would collapse the
        // four claims into two and undercount; the module-qualified key keeps
        // all four.
        var moduleA = Source.Replace("module Test.S", "module Test.A");
        var moduleB = Source.Replace("module Test.S", "module Test.B");

        var pathA = Path.Combine(_root, "a.trulic");
        var pathB = Path.Combine(_root, "b.trulic");
        File.WriteAllText(pathA, moduleA);
        File.WriteAllText(pathB, moduleB);

        VerifyRunner.RunFiles(new[] { pathA, pathB }, cacheRoot: _root);

        var outPath = Path.Combine(_root, "verify", "proof-status.json");
        var count = ProofStatus.ExportSidecar(_root, outPath);

        Assert.Equal(4, count);
        var json = File.ReadAllText(outPath);
        Assert.Contains("Test.A.Double", json);
        Assert.Contains("Test.B.Double", json);
    }

    /// <summary>
    /// #786: the sidecar reads the cache under the toolchain build's key but
    /// reports the release version, not that key.
    /// </summary>
    [Fact]
    public void ExportSidecar_ReadsUnderTheBuildKey_AndReportsTheReleaseVersion()
    {
        var cache = ProofCache.ForRoot(_root);
        cache.PutClaim("Test.S", 7UL, new CachedClaim("proof_Double_p", "S.trulic", 1, 1, VerificationState.Verified, null, "Test.S.Double"));
        cache.Flush();

        var outPath = Path.Combine(_root, "proof-status.json");
        var count = ProofStatus.ExportSidecar(_root, outPath);

        Assert.Equal(1, count);
        var reported = System.Text.Json.JsonDocument.Parse(File.ReadAllText(outPath))
            .RootElement.GetProperty("trulicVersion").GetString();
        Assert.Equal(TrulicVersion.Current, reported);
        Assert.NotEqual(TrulicVersion.ProofCacheKey, reported);
    }

    [Fact]
    public void ExportSidecar_EmptyCache_WritesEmptyClaims()
    {
        var outPath = Path.Combine(_root, "proof-status.json");
        var count = ProofStatus.ExportSidecar(_root, outPath, "1.0.0");

        Assert.Equal(0, count);
        Assert.True(File.Exists(outPath));
    }

    [Fact]
    public void ForSource_CurrentKeysMatchCacheKeys()
    {
        var files = Write(Source);
        VerifyRunner.RunFiles(files, cacheRoot: _root);

        var (module, path) = Module(files);
        var current = ProofClaimKeys.ForSource(new[] { module }, new[] { path });
        var cached = ProofCache.LoadAllEntries(_root);

        // Every cached claim's key is a current key (logic unchanged), proving
        // the dispatcher and status compute identical keys.
        foreach (var entry in cached)
            Assert.True(current.ContainsKey(entry.ClaimKey), $"cached key {entry.ClaimKey:x} not current");
    }

    [Fact]
    public void NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => ProofClaimKeys.ForSource(null!, Array.Empty<string>()));
        Assert.Throws<ArgumentNullException>(() => ProofClaimKeys.ForSource(Array.Empty<ModuleDecl>(), null!));
        Assert.Throws<ArgumentNullException>(() => ProofStatus.Compute(null!, Array.Empty<ModuleDecl>(), Array.Empty<string>()));
        Assert.Throws<ArgumentNullException>(() => ProofStatus.ExportSidecar(null!, "x.json", "1.0.0"));
        Assert.Throws<ArgumentNullException>(() => ProofStatus.ExportSidecar(_root, null!, "1.0.0"));
    }
}
