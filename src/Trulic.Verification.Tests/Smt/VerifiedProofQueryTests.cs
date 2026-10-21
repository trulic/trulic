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
              proof "proved" forall (n) where n >= -1000 && n <= 1000 { (n) == n }
            { return n; }

            pure FalseClaim(n: Integer): Integer
              verify "concrete" { (1) == 1 }
              proof "false" forall (n) where n >= -1000 && n <= 1000 { (n) == n + 1 }
            { return n; }

            pure Increment(n: Integer): Integer
              verify "defined sample" { (1) == 2 }
              proof "goal holds but addition can overflow" forall (n) { (n) == n + 1 }
            { return n + 1; }

            pure Rounded(n: Decimal): Decimal
              verify "rounded" { (2.0) == 1.00 }
              proof "refused" forall (n) { (n) == n / 2.0 rounded HalfUp to 2 }
            { return n / 2.0 rounded HalfUp to 2; }
            """);
        var queries = new List<VerifiedProofQuery>();

        var run = VerifyRunner.RunWithProofQueries(
            Directory.GetFiles(_directory, "*.trulic"), config: null, configDirectory: null,
            queries.Add, CancellationToken.None);

        var proofs = run.Results
            .Where(result => result.EntryName.StartsWith("proof_", StringComparison.Ordinal))
            .ToDictionary(result => result.EntryName, StringComparer.Ordinal);
        Assert.True(proofs.Count == 4,
            $"expected 4 proof results, got {proofs.Count}:\n"
            + string.Join("\n", run.Diagnostics.Select(diagnostic =>
                $"{diagnostic.Code}: {diagnostic.Message}")));
        Assert.Equal(VerificationState.Verified, proofs["proof_Identity_proved"].State);
        Assert.Equal(VerificationState.Failed, proofs["proof_FalseClaim_false"].State);
        var defect = proofs["proof_Increment_goal_holds_but_addition_can_overflow"];
        Assert.Equal(VerificationState.Refused, defect.State);
        Assert.Equal(VerificationFailureReason.DefectFreedomUnproven, defect.Reason);
        Assert.Equal(VerificationState.Refused, proofs["proof_Rounded_refused"].State);

        var query = Assert.Single(queries);
        Assert.Equal("Test.QueryCapture", query.ModuleName);
        Assert.Equal("Identity", query.FunctionName);
        Assert.Equal("proved", query.ProofName);
        Assert.NotEqual(0UL, query.ClaimKey);
        Assert.Contains("(assert", query.SmtQuery, StringComparison.Ordinal);
    }
}
