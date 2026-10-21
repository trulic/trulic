using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Trulic.Compiler.Ast;
using Trulic.Compiler.Syntax;
using Trulic.Verification;
using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// Parallel discharge (#1014) must not change claim order, verdicts, or
/// cache write-back: degree 4 matches degree 1 on the same fixture, a
/// warm cache still hits, and a non-positive bound is refused.
/// </summary>
public sealed class ProofConjectureDispatcherParallelTests : IDisposable
{
    private readonly string _dir;

    public ProofConjectureDispatcherParallelTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "trulic-disp-par-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* best-effort */ }
        catch (UnauthorizedAccessException) { /* best-effort */ }
    }

    private const string Source = """
        module Test.ParallelProofs

        pure Double(n: Integer): Integer
          verify "double" { (2) == 4 }
          verify "p1" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n + n
          }
          verify "p2" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n + n
          }
          verify "sampled identity" forall (n) where n >= -10 && n <= 10 {
            (n) == n
          }
        {
          return n * 2;
        }

        pure Triple(n: Integer): Integer
          verify "triple" { (2) == 6 }
          verify "times three" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n + n + n
          }
        {
          return n * 3;
        }

        pure Wrong(n: Integer): Integer
          verify "still doubles" { (2) == 4 }
          verify "off by one" forall (n) where n >= -1000000000 && n <= 1000000000 {
            (n) == n + n + 1
          }
        {
          return n * 2;
        }
        """;

    [Fact]
    public void Run_DegreeFour_MatchesSequential_OrderAndVerdicts()
    {
        var module = Parse(Source);
        var paths = new[] { "p.trulic" };
        var sequential = ProofConjectureDispatcher.Run(
            [module], paths, cache: null, targetHashes: null, maxParallelSmt: 1);
        var parallel = ProofConjectureDispatcher.Run(
            [module], paths, cache: null, targetHashes: null, maxParallelSmt: 4);

        Assert.Equal(5, sequential.Results.Count);
        Assert.Equal(sequential.Results.Select(NormalizeResultForParity), parallel.Results.Select(NormalizeResultForParity));
        Assert.Equal(sequential.Diagnostics, parallel.Diagnostics);
        Assert.Equal(VerificationState.Failed, sequential.Results.Single(r => r.EntryName.Contains("off", StringComparison.Ordinal)).State);
    }

    [Fact]
    public void Run_RejectsNonPositiveBound()
    {
        var module = Parse(Source);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ProofConjectureDispatcher.Run([module], ["p.trulic"], maxParallelSmt: 0));
    }

    [Fact]
    public void Run_ParallelMissWriteBack_MatchesSequentialCache()
    {
        var module = Parse(Source);
        var paths = new[] { "p.trulic" };
        var hashes = Trulic.Compiler.Analysis.LogicHasher.ComputeTargetHashes([module]);

        var sequentialDir = Path.Combine(_dir, "seq");
        var parallelDir = Path.Combine(_dir, "par");
        Directory.CreateDirectory(sequentialDir);
        Directory.CreateDirectory(parallelDir);

        var sequentialCache = ProofCache.ForRoot(sequentialDir);
        var sequential = ProofConjectureDispatcher.Run(
            [module], paths, sequentialCache, hashes, maxParallelSmt: 1);
        sequentialCache.Flush();

        var parallelCache = ProofCache.ForRoot(parallelDir);
        var parallel = ProofConjectureDispatcher.Run(
            [module], paths, parallelCache, hashes, maxParallelSmt: 4);
        parallelCache.Flush();

        Assert.Equal(sequential.Results.Select(NormalizeResultForParity), parallel.Results.Select(NormalizeResultForParity));
        Assert.Equal(sequential.Diagnostics, parallel.Diagnostics);

        var seqEntries = ProofCache.LoadAllEntries(sequentialDir)
            .OrderBy(e => e.Claim.EntryName, StringComparer.Ordinal)
            .Select(e => $"{e.ClaimKey:x16}|{e.Claim.EntryName}|{e.Claim.State}")
            .ToList();
        var parEntries = ProofCache.LoadAllEntries(parallelDir)
            .OrderBy(e => e.Claim.EntryName, StringComparer.Ordinal)
            .Select(e => $"{e.ClaimKey:x16}|{e.Claim.EntryName}|{e.Claim.State}")
            .ToList();
        Assert.Equal(seqEntries, parEntries);
        Assert.NotEmpty(seqEntries);

        var warm = ProofCache.ForRoot(parallelDir);
        var hit = ProofConjectureDispatcher.Run(
            [module], paths, warm, hashes, maxParallelSmt: 4);
        Assert.Equal(parallel.Results.Select(NormalizeResultForParity), hit.Results.Select(NormalizeResultForParity));
        Assert.Equal(parallel.Diagnostics, hit.Diagnostics);
    }

    [Fact]
    public void Run_AlreadyCancelled_ThrowsWithoutResults_AtDegreeFour()
    {
        var module = Parse(Source);
        using var cts = new System.Threading.CancellationTokenSource();
        cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            ProofConjectureDispatcher.Run(
                [module], ["p.trulic"], maxParallelSmt: 4, cancellationToken: cts.Token));
    }

    private static ModuleDecl Parse(string source)
    {
        var (module, diagnostics) = TrulicParser.TryParse(source);
        Assert.NotNull(module);
        Assert.DoesNotContain(diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var analysis = Trulic.Compiler.Analysis.SemanticAnalyzer.Analyze([module!]);
        Assert.DoesNotContain(analysis.Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        return module!;
    }

    private static VerificationResult NormalizeResultForParity(VerificationResult row) =>
        row with { Witness = null };
}
