using System.IO;
using Xunit;

namespace Trulic.Verification.Tests;

public sealed class VerifyRowLabelTierParityTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "trulic-row-label-tiers-" + Guid.NewGuid().ToString("N"));

    public VerifyRowLabelTierParityTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public void PositionalLabelledAndReorderedRows_HaveTheSameExecutionAndProofVerdicts()
    {
        var run = Run("""
            module Probe.RowLabelTiers

            pure Sub(left: Integer, right: Integer): Integer
              verify "positional" { (9, 2) == 7 }
              verify "labelled" { (left: 9, right: 2) == 7 }
              verify "reordered" { (right: 2, left: 9) == 7 }
              verify "proof positional" forall (left: Integer, right: Integer)
                where left >= -100 && left <= 100 && right >= -100 && right <= 100 {
                (left, right) == left - right
              }
              verify "proof labelled" forall (left: Integer, right: Integer)
                where left >= -100 && left <= 100 && right >= -100 && right <= 100 {
                (left: left, right: right) == left - right
              }
              verify "proof reordered" forall (left: Integer, right: Integer)
                where left >= -100 && left <= 100 && right >= -100 && right <= 100 {
                (right: right, left: left) == left - right
              }
            {
              return left - right;
            }
            """);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        Assert.True(run.Results.Count(result => result.State == VerificationState.Verified) == 6,
            string.Join("\n", run.Results.Select(result =>
                $"{result.EntryName}: {result.State} {result.Message}")));
        Assert.Equal(3, run.Results.Count(result =>
            result.EntryName.StartsWith("forall_", StringComparison.Ordinal)));
        Assert.Equal(3, run.Results.Count(result =>
            !result.EntryName.StartsWith("forall_", StringComparison.Ordinal)));
    }

    [Fact]
    public void PositionalLabelledAndReorderedClaims_AreAllRefusedByTheSameUnsupportedOperation()
    {
        var run = Run("""
            module Probe.RowLabelRefusal

            pure Half(n: Decimal, note: String): Decimal
              verify "concrete" { (10.0, "a") == 5.00 }
              verify "positional" forall (n: Decimal, note: String) {
                (n, note) == n / 2.0 rounded HalfUp to 2
              }
              verify "labelled" forall (n: Decimal, note: String) {
                (n: n, note: note) == n / 2.0 rounded HalfUp to 2
              }
              verify "reordered" forall (n: Decimal, note: String) {
                (note: note, n: n) == n / 2.0 rounded HalfUp to 2
              }
            {
              return n / 2.0 rounded HalfUp to 2;
            }
            """);

        Assert.Equal(3, run.Results.Count(result => result.State == VerificationState.Refused));
        Assert.Equal(1, run.Results.Count(result => result.State == VerificationState.Verified));
        Assert.Equal(4, run.Results.Count);
    }

    private VerifyRun Run(string source)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".trulic");
        File.WriteAllText(path, source);
        return VerifyRunner.RunFiles([path]);
    }
}
