using Trulic.Verification.Smt;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

public sealed class VerifiedProofQueryTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "trulic-proof-query-" + Guid.NewGuid().ToString("N"));

    public VerifiedProofQueryTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    [Fact]
    public void QueryCapture_RequiresAProvedGoalAndDefectFreedom()
    {
        File.WriteAllText(Path.Combine(_directory, "Module.trulic"), """
            module Test.QueryCapture

            pure Identity(n: Integer): Integer
              verify "identity" { (1) == 1 }
              verify "proved" forall (n) where n >= -1000 && n <= 1000 { (n) == n }
            { return n; }

            pure FalseClaim(n: Integer): Integer
              verify "concrete" { (1) == 1 }
              verify "false" forall (n) where n >= -1000 && n <= 1000 { (n) == n + 1 }
            { return n; }

            pure Increment(n: Integer): Integer
              verify "defined sample" { (1) == 2 }
              verify "goal holds but addition can overflow" forall (n) { (n) == n + 1 }
            { return n + 1; }

            pure Rounded(n: Decimal): Rational
              verify "rounded" { (2.0) == 1.00 }
              verify "refused" forall (n) { (n) == n / 2.0 rounded HalfUp to 2 }
            { return n / 2.0 rounded HalfUp to 2; }
            """);
        var queries = new List<VerifiedProofQuery>();

        var run = VerifyRunner.RunWithProofQueries(
            Directory.GetFiles(_directory, "*.trulic"), config: null, configDirectory: null,
            queries.Add, CancellationToken.None);

        var proofs = run.Results
            .Where(result => result.EntryName.StartsWith("forall_", StringComparison.Ordinal))
            .ToDictionary(result => result.EntryName, StringComparer.Ordinal);
        Assert.True(proofs.Count == 4,
            $"expected 4 proof results, got {proofs.Count}:\n"
            + string.Join("\n", run.Diagnostics.Select(diagnostic =>
                $"{diagnostic.Code}: {diagnostic.Message}")));
        Assert.Equal(VerificationState.Verified, proofs["forall_Identity_proved"].State);
        Assert.Equal(VerificationState.Failed, proofs["forall_FalseClaim_false"].State);
        var defect = proofs["forall_Increment_goal_holds_but_addition_can_overflow"];
        // Z3 refuses both of the last two (defect-freedom unproven; a rounded
        // division), so the sampler answers them (#922). It reaches the
        // overflow in the first, and holds the second. Neither is proven, so
        // neither may hand out a verified query.
        Assert.Equal(VerificationState.Failed, defect.State);
        Assert.NotNull(defect.SampledCases);
        Assert.Contains("arithmetic overflow", defect.Message, StringComparison.Ordinal);
        var sampled = proofs["forall_Rounded_refused"];
        Assert.Equal(VerificationState.Verified, sampled.State);
        Assert.Null(sampled.SampledCases);

        Assert.Equal(2, queries.Count);
        var query = Assert.Single(queries, query => query.FunctionName == "Identity");
        Assert.Equal("Test.QueryCapture", query.ModuleName);
        Assert.Equal("Identity", query.FunctionName);
        Assert.Equal("proved", query.ProofName);
        Assert.NotEqual(0UL, query.ClaimKey);
        Assert.Contains("(assert", query.SmtQuery, StringComparison.Ordinal);
    }
}
