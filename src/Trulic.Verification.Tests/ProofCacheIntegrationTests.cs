using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Config;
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
    public void EvidenceRequest_ReplacesCachedVerdictWithoutEvidence()
    {
        var files = WriteSource(ProofSource);
        var first = VerifyRunner.RunFiles(files, cacheRoot: _tempDir);
        Assert.Null(Assert.Single(first.Results, r =>
            r.EntryName.StartsWith("proof_", StringComparison.Ordinal)).ProofEvidence);

        var config = new TrulicProjectConfig(
            new Dictionary<string, string>(),
            new Dictionary<string, ConfigSeverityOverride>(),
            Verify: new VerifyConfig(CollectProofEvidence: true));
        var second = VerifyRunner.RunFiles(files, cacheRoot: _tempDir, config: config);
        var proof = Assert.Single(second.Results, r =>
            r.EntryName.StartsWith("proof_", StringComparison.Ordinal));

        Assert.Equal(VerificationState.Verified, proof.State);
        Assert.NotNull(proof.ProofEvidence);

        var third = VerifyRunner.RunFiles(files, cacheRoot: _tempDir, config: config);
        Assert.Equal(proof, Assert.Single(third.Results, r =>
            r.EntryName.StartsWith("proof_", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DefaultRequest_StripsCachedEvidenceAndMatchesColdDefault(bool vacuous)
    {
        var where = vacuous ? " where n > 0 && n < 0" : "";
        var source = $$"""
            module Test.CacheProjection

            pure Identity(n: Integer): Integer
              verify "identity" { (1) == 1 }
              proof "identity law" forall (n){{where}} {
                (n) == n
              }
            {
              return n;
            }
            """;
        var files = WriteSource(source);
        var config = new TrulicProjectConfig(
            new Dictionary<string, string>(),
            new Dictionary<string, ConfigSeverityOverride>(),
            Verify: new VerifyConfig(CollectProofEvidence: true));

        var optedIn = VerifyRunner.RunFiles(files, cacheRoot: _tempDir, config: config);
        Assert.NotNull(Assert.Single(optedIn.Results, r =>
            r.EntryName.StartsWith("proof_", StringComparison.Ordinal)).ProofEvidence);

        var cachedDefault = VerifyRunner.RunFiles(files, cacheRoot: _tempDir);
        var coldDefault = VerifyRunner.RunFiles(files);
        var cachedProof = Assert.Single(cachedDefault.Results, r =>
            r.EntryName.StartsWith("proof_", StringComparison.Ordinal));
        var coldProof = Assert.Single(coldDefault.Results, r =>
            r.EntryName.StartsWith("proof_", StringComparison.Ordinal));

        Assert.Equal(coldProof, cachedProof);
        Assert.Equal(VerificationState.Verified, cachedProof.State);
        Assert.Null(cachedProof.Message);
        Assert.Null(cachedProof.ProofEvidence);
        Assert.DoesNotContain(cachedDefault.Diagnostics, d => d.Code == "TRULIC3018");
    }

    [Fact]
    public void EvidenceRequest_AfterLineShift_RegeneratesEvidenceLocations()
    {
        const string source = """
            module Test.EvidenceLocation

            pure Identity(n: Integer): Integer
              verify "identity" { (1) == 1 }
              proof "contradictory" forall (n) where n > 0 && n < 0 {
                (n) == n
              }
            {
              return n;
            }
            """;
        var files = WriteSource(source);
        var config = new TrulicProjectConfig(
            new Dictionary<string, string>(),
            new Dictionary<string, ConfigSeverityOverride>(),
            Verify: new VerifyConfig(CollectProofEvidence: true));

        var first = VerifyRunner.RunFiles(files, cacheRoot: _tempDir, config: config);
        var firstProof = Assert.Single(first.Results, r =>
            r.EntryName.StartsWith("proof_", StringComparison.Ordinal));
        var firstObligation = Assert.Single(firstProof.ProofEvidence!.Obligations);
        var firstAssumption = Assert.Single(firstObligation.CoreAssumptions);

        const int shift = 3;
        File.WriteAllText(files[0], new string('\n', shift) + source);

        var second = VerifyRunner.RunFiles(files, cacheRoot: _tempDir, config: config);
        var secondProof = Assert.Single(second.Results, r =>
            r.EntryName.StartsWith("proof_", StringComparison.Ordinal));
        var secondObligation = Assert.Single(secondProof.ProofEvidence!.Obligations);
        var secondAssumption = Assert.Single(secondObligation.CoreAssumptions);

        Assert.Equal(firstProof.Line + shift, secondProof.Line);
        Assert.Equal(firstObligation.Line + shift, secondObligation.Line);
        Assert.Equal(firstAssumption.Line + shift, secondAssumption.Line);
        Assert.Equal(firstObligation.Column, secondObligation.Column);
        Assert.Equal(firstAssumption.Column, secondAssumption.Column);
    }

    [Fact]
    public void EvidenceRequest_AfterNestedLocationShift_RegeneratesWithUnchangedProofAnchor()
    {
        const string source = """
            module Test.NestedEvidenceLocation

            pure Identity(n: Integer): Integer
              verify "identity" { (1) == 1 }
              proof "contradictory" forall (n) where n > 0 && n < 0 {
                (n) == n
              }
            {
              return n;
            }
            """;
        var files = WriteSource(source);
        var config = new TrulicProjectConfig(
            new Dictionary<string, string>(),
            new Dictionary<string, ConfigSeverityOverride>(),
            Verify: new VerifyConfig(CollectProofEvidence: true));

        var first = VerifyRunner.RunFiles(files, cacheRoot: _tempDir, config: config);
        var firstProof = Assert.Single(first.Results, r =>
            r.EntryName.StartsWith("proof_", StringComparison.Ordinal));
        var firstAssumption = Assert.Single(
            Assert.Single(firstProof.ProofEvidence!.Obligations).CoreAssumptions);

        File.WriteAllText(files[0], source.Replace("where n > 0", "where   n > 0"));

        var second = VerifyRunner.RunFiles(files, cacheRoot: _tempDir, config: config);
        var secondProof = Assert.Single(second.Results, r =>
            r.EntryName.StartsWith("proof_", StringComparison.Ordinal));
        var secondAssumption = Assert.Single(
            Assert.Single(secondProof.ProofEvidence!.Obligations).CoreAssumptions);

        Assert.Equal(firstProof.Line, secondProof.Line);
        Assert.Equal(firstProof.Column, secondProof.Column);
        Assert.Equal(firstAssumption.Line, secondAssumption.Line);
        Assert.Equal(firstAssumption.Column + 2, secondAssumption.Column);
    }

    [Fact]
    public void EditingFunctionLogic_InvalidatesCachedProof()
    {
        var files = WriteSource(ProofSource);
        var first = VerifyRunner.RunFiles(files, cacheRoot: _tempDir);
        var firstProof = Assert.Single(first.Results, r => r.EntryName.StartsWith("proof_", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, firstProof.State);

        // Break the implementation: Double now triples except at the one
        // input its verify row pins, so the row still passes and the proof
        // still runs (Q48 skips the proofs of a function whose row failed).
        // The proof `n == n + n` no longer holds, so the cache key changes
        // (logic hash) and the re-discharged proof fails instead of serving
        // the stale pass.
        File.WriteAllText(files[0], ProofSource.Replace(
            "return n * 2;", "return if (n == 3) { 6 } else { n * 3 };"));

        var second = VerifyRunner.RunFiles(files, cacheRoot: _tempDir);
        var secondProof = Assert.Single(second.Results, r => r.EntryName.StartsWith("proof_", StringComparison.Ordinal));
        Assert.NotEqual(VerificationState.Verified, secondProof.State);
    }

    [Fact]
    public void EditingHelperReferencedOnlyByClaim_InvalidatesCachedProofAndConjecture()
    {
        const string source = """
            module Test.ClaimHelper

            pure Spec(n: Integer): Integer
              verify "concrete" { (3) == 6 }
            {
              return n + n;
            }

            pure Double(n: Integer): Integer
              verify "concrete" { (3) == 6 }
              proof "matches spec" forall (n) where n >= -1000000000 && n <= 1000000000 {
                (n) == Spec(n)
              }
              conjecture "matches spec sampled" forall (n) where n >= -1000000000 && n <= 1000000000 {
                (n) == Spec(n)
              }
            {
              return n * 2;
            }
            """;
        var files = WriteSource(source);
        var first = VerifyRunner.RunFiles(files, cacheRoot: _tempDir);
        Assert.Equal(VerificationState.Verified, Assert.Single(first.Results, r => r.EntryName.StartsWith("proof_", StringComparison.Ordinal)).State);
        Assert.Equal(VerificationState.Verified, Assert.Single(first.Results, r => r.EntryName.StartsWith("conjecture_", StringComparison.Ordinal)).State);

        File.WriteAllText(files[0], source.Replace("return n + n;", "return n + n + 1;"));

        var second = VerifyRunner.RunFiles(files, cacheRoot: _tempDir);
        Assert.NotEqual(VerificationState.Verified, Assert.Single(second.Results, r => r.EntryName.StartsWith("proof_", StringComparison.Ordinal)).State);
        Assert.NotEqual(VerificationState.Verified, Assert.Single(second.Results, r => r.EntryName.StartsWith("conjecture_", StringComparison.Ordinal)).State);
    }

    [Fact]
    public void NoCacheRoot_WritesNothing()
    {
        var files = WriteSource(ProofSource);
        _ = VerifyRunner.RunFiles(files);
        Assert.False(Directory.Exists(CacheDir));
    }

    [Fact]
    public void DischargeRun_PrunesPhantomStaleEntry_LeftByAnotherProcess()
    {
        // A prior process left a superseded entry (a since-renamed / drifted
        // claim under a key no longer in the source) whose identity PutClaim's
        // per-write prune never revisits, so LoadAllEntries would list it
        // forever (#427). A later discharge run reconciles the module
        // against its live claims and clears it — cross-process.
        var files = WriteSource(ProofSource);
        _ = VerifyRunner.RunFiles(files, cacheRoot: _tempDir);

        // Simulate the other process: inject a phantom entry into Test.Cache's
        // on-disk file under a key that no current claim maps to.
        const ulong phantomKey = 0xDEADBEEFUL;
        var injector = ProofCache.ForRoot(_tempDir);
        injector.PutClaim("Test.Cache", phantomKey,
            new CachedClaim("proof_Double_deleted", files[0], 1, 1, VerificationState.Verified, null, "Test.Cache.Double"));
        injector.Flush();
        Assert.Contains(ProofCache.LoadAllEntries(_tempDir), e => e.ClaimKey == phantomKey);

        // A second discharge run reconciles and persists the prune.
        _ = VerifyRunner.RunFiles(files, cacheRoot: _tempDir);

        Assert.DoesNotContain(ProofCache.LoadAllEntries(_tempDir), e => e.ClaimKey == phantomKey);
    }

    [Fact]
    public void CacheHit_AfterLineShift_ReportsCurrentLocation_NotCachedOne()
    {
        // The Logic Hash strips source locations, so prepending blank lines
        // leaves the cache key unchanged: the second run is a genuine cache
        // hit. The reported row must carry the *current* (shifted) line, not
        // the one stored when the entry was written — otherwise diagnostics
        // would point at a stale location after an unrelated edit above.
        var files = WriteSource(ProofSource);

        var first = VerifyRunner.RunFiles(files, cacheRoot: _tempDir);
        var firstProof = Assert.Single(first.Results, r => r.EntryName.StartsWith("proof_", StringComparison.Ordinal));
        var firstConjecture = Assert.Single(first.Results, r => r.EntryName.StartsWith("conjecture_", StringComparison.Ordinal));

        const int shift = 5;
        File.WriteAllText(files[0], new string('\n', shift) + ProofSource);

        var second = VerifyRunner.RunFiles(files, cacheRoot: _tempDir);
        var secondProof = Assert.Single(second.Results, r => r.EntryName.StartsWith("proof_", StringComparison.Ordinal));
        var secondConjecture = Assert.Single(second.Results, r => r.EntryName.StartsWith("conjecture_", StringComparison.Ordinal));

        // Same cached outcome, but the location tracks the live AST.
        Assert.Equal(firstProof.State, secondProof.State);
        Assert.Equal(firstConjecture.State, secondConjecture.State);
        Assert.Equal(firstProof.Line + shift, secondProof.Line);
        Assert.Equal(firstConjecture.Line + shift, secondConjecture.Line);
        Assert.Equal(files[0], secondProof.SourceFile);
    }
}
