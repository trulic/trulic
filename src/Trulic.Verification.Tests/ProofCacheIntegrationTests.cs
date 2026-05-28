using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Trulic.Verification.Tests;

/// <summary>
/// End-to-end caching behaviour (#207): running <see cref="VerifyRunner"/>
/// with a cache root writes per-module cache files, a second run reuses them
/// (identical outcomes), editing a function's logic invalidates its cached
/// proof, and omitting the cache root writes nothing.
/// </summary>
public sealed class ProofCacheIntegrationTests : IDisposable
{
    private readonly string _tempDir;

    public ProofCacheIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "trulic-cacheint-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    private string[] WriteSource(string content)
    {
        var path = Path.Combine(_tempDir, "src.trulic");
        File.WriteAllText(path, content);
        return new[] { path };
    }

    private string CacheDir => Path.Combine(_tempDir, ".trulic", "proof-cache");

    private const string ProofSource = """
        module Test.Cache

        pure Double(n: Integer): Integer
          verify "concrete" { (3) == 6 }
          proof "double is plus self" forall (n) {
            (n) == n + n
          }
          conjecture "double sampled" forall (n) {
            (n) == n + n
          }
        {
          return n * 2;
        }
        """;

    [Fact]
    public void FirstRun_WritesCache_SecondRun_ReusesIt_WithIdenticalOutcomes()
    {
        var files = WriteSource(ProofSource);

        var first = VerifyRunner.RunFiles(files, cacheRoot: _tempDir);
        Assert.True(Directory.Exists(CacheDir));
        Assert.NotEmpty(Directory.GetFiles(CacheDir, "*.json"));

        var firstProof = Assert.Single(first.Results, r => r.EntryName.StartsWith("proof_", StringComparison.Ordinal));

        // Second run hits the cache: same outcome for the proof row.
        var second = VerifyRunner.RunFiles(files, cacheRoot: _tempDir);
        var secondProof = Assert.Single(second.Results, r => r.EntryName.StartsWith("proof_", StringComparison.Ordinal));

        Assert.Equal(firstProof.State, secondProof.State);
        Assert.Equal(firstProof.EntryName, secondProof.EntryName);
        Assert.Equal(VerificationState.Verified, secondProof.State);
    }

    [Fact]
    public void EditingFunctionLogic_InvalidatesCachedProof()
    {
        var files = WriteSource(ProofSource);
        var first = VerifyRunner.RunFiles(files, cacheRoot: _tempDir);
        var firstProof = Assert.Single(first.Results, r => r.EntryName.StartsWith("proof_", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, firstProof.State);

        // Break the implementation: Double now triples. The proof
        // `n == n + n` no longer holds, so the cache key changes (logic hash)
        // and the re-discharged proof fails instead of serving the stale pass.
        File.WriteAllText(files[0], ProofSource.Replace("return n * 2;", "return n * 3;"));

        var second = VerifyRunner.RunFiles(files, cacheRoot: _tempDir);
        var secondProof = Assert.Single(second.Results, r => r.EntryName.StartsWith("proof_", StringComparison.Ordinal));
        Assert.NotEqual(VerificationState.Verified, secondProof.State);
    }

    [Fact]
    public void NoCacheRoot_WritesNothing()
    {
        var files = WriteSource(ProofSource);
        _ = VerifyRunner.RunFiles(files);
        Assert.False(Directory.Exists(CacheDir));
    }
}
