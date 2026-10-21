using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Testing.Platform.Extensions.Messages;
using Trulic.Runtime.Verification;
using Trulic.Testing.Internal;
using Trulic.Testing.Tests.Fixtures;
using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// A <c>proof</c> or a <c>conjecture</c> needs the solver, which the manifest
/// does not carry. The tier is shown as a stated refusal, never as an absence
/// (ADR-0024).
/// </summary>
public class UndischargedClaimTests
{
    [Theory]
    [InlineData(ClaimKind.Proof)]
    [InlineData(ClaimKind.Conjecture)]
    public void A_Claim_Descriptor_Becomes_A_Skipped_Node_Naming_The_Command(ClaimKind kind)
    {
        var descriptor = new ClaimDescriptor(
            "proof_Compute_Never_overflows", ManifestFixture.SourceFile, 36, 3,
            "Never overflows", kind, ManifestFixture.Alpha);

        var node = VerificationNodes.Undischarged(descriptor, AppContext.BaseDirectory);

        var skipped = node.Properties.Single<SkippedTestNodeStateProperty>();
        Assert.Contains("`trulic compile`", skipped.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Claim_Node_Names_Its_Tier()
    {
        var proof = VerificationNodes
            .Undischarged(Descriptor(ClaimKind.Proof), AppContext.BaseDirectory)
            .Properties.Single<SkippedTestNodeStateProperty>().Explanation;
        var conjecture = VerificationNodes
            .Undischarged(Descriptor(ClaimKind.Conjecture), AppContext.BaseDirectory)
            .Properties.Single<SkippedTestNodeStateProperty>().Explanation;

        Assert.Contains("proof", proof, StringComparison.Ordinal);
        Assert.Contains("conjecture", conjecture, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Claim_Node_Is_Navigable()
    {
        var node = VerificationNodes.Undischarged(
            Descriptor(ClaimKind.Proof), AppContext.BaseDirectory);

        var location = node.Properties.Single<TestFileLocationProperty>();
        Assert.Equal(ManifestFixture.SourceFile, location.FilePath);
        Assert.Equal(36, location.LineSpan.Start.Line);
    }

    [Fact]
    public async Task Both_Fixture_Claims_Reach_The_Message_Bus_As_Skipped_Rows()
    {
        var framework = new TrulicTestFramework(AppContext.BaseDirectory);
        await framework.CreateTestSessionAsync(MtpHarness.CreateSessionContext());

        var nodes = await MtpHarness.RunAsync(framework);

        foreach (var name in new[] { ManifestFixture.ProofName, ManifestFixture.ConjectureName })
        {
            var node = Assert.Single(
                nodes, n => n.Uid.Value == $"{ManifestFixture.Alpha}:{name}");
            Assert.Contains(
                "`trulic compile`",
                node.Properties.Single<SkippedTestNodeStateProperty>().Explanation,
                StringComparison.Ordinal);
        }
    }

    private static ClaimDescriptor Descriptor(ClaimKind kind) => new(
        kind == ClaimKind.Proof ? ManifestFixture.ProofName : ManifestFixture.ConjectureName,
        ManifestFixture.SourceFile, 36, 3, "Never overflows", kind, ManifestFixture.Alpha);
}
