using System.IO;
using Trulic.Compiler.Analysis;
using Trulic.Compiler.Config;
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
            """, collectProofEvidence: true);

        Assert.DoesNotContain(run.Diagnostics, d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var subjectRows = run.Results.Where(result =>
            string.Equals(result.TargetFunction, "Probe.RowLabelTiers.Sub", StringComparison.Ordinal)).ToList();
        Assert.Equal(6, subjectRows.Count);
        Assert.Equal(6, subjectRows.Count(result => result.State == VerificationState.Verified));
        var proofs = subjectRows.Where(result =>
            result.EntryName.StartsWith("forall_", StringComparison.Ordinal)).ToList();
        var concrete = subjectRows.Except(proofs).ToList();
        Assert.Equal(3, proofs.Count);
        Assert.Equal(3, concrete.Count);
        Assert.All(proofs, result =>
        {
            Assert.Null(result.Tier);
            Assert.Null(result.SampledCases);
            Assert.Null(result.Reason);
            Assert.Equal(ProofEvidenceAvailability.Available, result.ProofEvidence?.Availability);
            Assert.NotEmpty(result.ProofEvidence!.Obligations);
        });
        Assert.All(concrete, result =>
        {
            Assert.Null(result.Tier);
            Assert.Null(result.SampledCases);
            Assert.Null(result.ProofEvidence);
        });
    }

    [Fact]
    public void CapabilityTailRewrite_ReanalyzesAndExecutesCleanly_AndIsIdempotent()
    {
        const string source = """
            module Probe.RowLabelCapabilityFix

            contextual Sum(a: Integer, b: Integer): Integer using [Moment]
              verify "row" { (1, 2, "2026-01-01T00:00:00Z") == 3 }
            {
              return a + b;
            }
            """;

        var rewritten = Assert.Single(VerifyRowLabelRewriter.Rewrite([source]));
        Assert.Equal(3, rewritten.Applied);
        var second = Assert.Single(VerifyRowLabelRewriter.Rewrite([rewritten.Output]));
        Assert.Equal((rewritten.Output, 0), (second.Output, second.Applied));

        var run = Run(rewritten.Output);
        Assert.DoesNotContain(run.Diagnostics,
            diagnostic => diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var row = Assert.Single(run.Results, result =>
            result.TargetFunction == "Probe.RowLabelCapabilityFix.Sum"
            && !result.EntryName.StartsWith("forall_", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Verified, row.State);
        Assert.Null(row.SampledCases);
        Assert.Null(row.Reason);
    }

    [Fact]
    public void PositionalLabelledAndReorderedRows_HaveTheSameSamplerMetadata_AndABadTwinFails()
    {
        var run = Run("""
            module Probe.RowLabelSamplerTiers

            pure Half(value: Integer, marker: Integer): Rational
              verify "concrete" { (4, 100) == 2.0 }
              verify "sample positional" forall (value: Integer, marker: Integer, scope: SampleScope) where scope.Values == scope.Values {
                (value, marker) == value / 2.0
              }
              verify "sample labelled" forall (value: Integer, marker: Integer, scope: SampleScope) where scope.Values == scope.Values {
                (value: value, marker: marker) == value / 2.0
              }
              verify "sample reordered" forall (value: Integer, marker: Integer, scope: SampleScope) where scope.Values == scope.Values {
                (marker: marker, value: value) == value / 2.0
              }
              verify "sample bad positional" forall (value: Integer, marker: Integer, scope: SampleScope) where scope.Values == scope.Values {
                (marker, value) == value / 2.0
              }
            {
              return value / 2.0;
            }
            shape SampleScope { Values: List<Integer> }
            """);

        Assert.DoesNotContain(run.Diagnostics,
            d => d.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var sampled = run.Results.Where(result =>
            result.TargetFunction == "Probe.RowLabelSamplerTiers.Half"
            && result.EntryName.StartsWith("forall_", StringComparison.Ordinal)).ToList();
        Assert.Equal(4, sampled.Count);
        var successful = sampled.Where(result =>
            !result.EntryName.Contains("bad", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, successful.Count);
        Assert.All(successful, result =>
        {
            Assert.Equal(VerificationState.Verified, result.State);
            Assert.Null(result.Tier);
            Assert.Equal(200, result.SampledCases);
            Assert.Equal(VerificationFailureReason.EqualityInexpressible, result.Reason);
            Assert.Null(result.ProofEvidence);
            Assert.Contains("has no declared equality the SMT encoder can expand", result.Message,
                StringComparison.Ordinal);
        });
        var failed = Assert.Single(sampled, result =>
            result.EntryName.Contains("bad", StringComparison.Ordinal));
        Assert.Equal(VerificationState.Failed, failed.State);
        Assert.Null(failed.Tier);
        Assert.Equal(8, failed.SampledCases);
        Assert.Equal(VerificationFailureReason.ProofDisproven, failed.Reason);
        Assert.Null(failed.ProofEvidence);
        Assert.Contains("counter-example", failed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PositionalLabelledAndReorderedClaims_AreAllRefusedByTheSameUnsupportedOperation()
    {
        var run = Run("""
            module Probe.RowLabelRefusal

            pure Half(n: Decimal, note: String): Rational
              verify "concrete" { (10.0, "a") == 5.00 }
              verify "positional" forall (n: Decimal, note: String, scope: SampleScope) where scope.Values == scope.Values {
                (n, note) == n / 2.0 rounded HalfUp to 2
              }
              verify "labelled" forall (n: Decimal, note: String, scope: SampleScope) where scope.Values == scope.Values {
                (n: n, note: note) == n / 2.0 rounded HalfUp to 2
              }
              verify "reordered" forall (n: Decimal, note: String, scope: SampleScope) where scope.Values == scope.Values {
                (note: note, n: n) == n / 2.0 rounded HalfUp to 2
              }
            {
              return n / 2.0 rounded HalfUp to 2;
            }
            shape SampleScope { Values: List<Integer> }
            """);

        var subjectRows = run.Results.Where(result =>
            result.TargetFunction == "Probe.RowLabelRefusal.Half").ToList();
        Assert.Equal(4, subjectRows.Count);
        Assert.Equal(3, subjectRows.Count(result => result.State == VerificationState.Refused));
        Assert.Equal(1, subjectRows.Count(result => result.State == VerificationState.Verified));
        var refused = subjectRows.Where(result => result.State == VerificationState.Refused).ToList();
        Assert.All(refused, result =>
        {
            Assert.Null(result.Tier);
            Assert.Equal(0, result.SampledCases);
            Assert.Equal(VerificationFailureReason.EqualityInexpressible, result.Reason);
            Assert.Null(result.ProofEvidence);
            Assert.Equal(
                "equality at `List` is refused: type `List` has no declared equality the SMT encoder can expand (§3.7.5) — collections, envelopes, unions, traits and bare type parameters are opaque to the encoder, so the obligation is not discharged; "
                    + "the sampler did not answer either: binding `note` is `String`; raw String is not "
                    + "in the day-one generator set (#279)",
                result.Message);
        });
    }

    [Fact]
    public void CapabilityBearingClaims_AreRefusedInsteadOfDiscardingSafeOverflowOrFailingInputs()
    {
        var run = Run("""
            module Probe.CapabilityInputObligations

            contextual Identity(n: Integer): Integer using [Moment]
              verify "concrete" {
                (n: 0, Moment: "2026-01-01T00:00:00Z") == 0
              }
              verify "safe positional" forall (n: Integer, at: Instant, delta: Duration) {
                (n, at) == n
              }
              verify "safe labelled" forall (n: Integer, at: Instant, delta: Duration) {
                (n: n, Moment: at) == n
              }
              verify "safe reordered" forall (n: Integer, at: Instant, delta: Duration) {
                (Moment: at, n: n) == n
              }
              verify "overflow positional" forall (n: Integer, at: Instant, delta: Duration) {
                (n, at + delta) == n
              }
              verify "overflow labelled" forall (n: Integer, at: Instant, delta: Duration) {
                (n: n, Moment: at + delta) == n
              }
              verify "overflow reordered" forall (n: Integer, at: Instant, delta: Duration) {
                (Moment: at + delta, n: n) == n
              }
              verify "failing positional" forall (n: Integer, at: Instant, delta: Duration) {
                (n, at) == n + 1
              }
              verify "failing labelled" forall (n: Integer, at: Instant, delta: Duration) {
                (n: n, Moment: at) == n + 1
              }
              verify "failing reordered" forall (n: Integer, at: Instant, delta: Duration) {
                (Moment: at, n: n) == n + 1
              }
            { return n; }
            """);

        Assert.DoesNotContain(run.Diagnostics,
            diagnostic => diagnostic.Severity == Trulic.Compiler.Diagnostics.DiagnosticSeverity.Error);
        var subject = run.Results.Where(result =>
            result.TargetFunction == "Probe.CapabilityInputObligations.Identity").ToList();
        Assert.Equal(10, subject.Count);
        Assert.Equal(1, subject.Count(result => result.State == VerificationState.Verified));
        var claims = subject.Where(result =>
            result.EntryName.StartsWith("forall_", StringComparison.Ordinal)).ToList();
        Assert.Equal(9, claims.Count);
        Assert.Equal(9, claims.Count(result => result.State == VerificationState.Refused));
        Assert.All(claims, result =>
        {
            Assert.Null(result.Tier);
            Assert.Equal(0, result.SampledCases);
            Assert.Equal(VerificationFailureReason.RefusedOperator, result.Reason);
            Assert.Null(result.ProofEvidence);
            Assert.Contains("capability-bearing verify rows are not encoded", result.Message,
                StringComparison.Ordinal);
        });
    }

    private VerifyRun Run(string source, bool collectProofEvidence = false)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".trulic");
        File.WriteAllText(path, source);
        var config = collectProofEvidence
            ? new TrulicProjectConfig(
                new Dictionary<string, string>(),
                new Dictionary<string, ConfigSeverityOverride>(),
                Verify: new VerifyConfig(CollectProofEvidence: true))
            : null;
        return VerifyRunner.RunFiles([path], config: config);
    }
}
