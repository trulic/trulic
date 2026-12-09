using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Testing.Platform.Extensions.Messages;
using Trulic.Runtime.Internal.Verification;
using Trulic.Testing.Internal;
using Trulic.Testing.Tests.Fixtures;
using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// A <c>verify … forall</c> claim needs the solver, or the sampler when Z3
/// refuses, and the manifest carries neither. The tier is shown as a stated refusal, never as an absence
/// (ADR-0024).
/// </summary>
public class UndischargedClaimTests
{
    [Fact]
    public void A_Claim_Descriptor_Becomes_A_Skipped_Node_Naming_The_Command()
    {
        var descriptor = new ClaimDescriptor(
            "forall_Compute_Never_overflows", ManifestFixture.SourceFile, 36, 3,
            "Never overflows", ClaimKind.Forall, ManifestFixture.Alpha);

        var node = VerificationNodes.Undischarged(descriptor, AppContext.BaseDirectory);

        var skipped = node.Properties.Single<SkippedTestNodeStateProperty>();
        Assert.Contains("`trulic compile`", skipped.Explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Claim_Node_Names_Its_Tier()
    {
        var explanation = VerificationNodes
            .Undischarged(Descriptor(), AppContext.BaseDirectory)
            .Properties.Single<SkippedTestNodeStateProperty>().Explanation;

        Assert.Contains("forall claim", explanation, StringComparison.Ordinal);
        Assert.Contains("the solver or the sampler", explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Claim_Node_Is_Navigable()
    {
        var node = VerificationNodes.Undischarged(
            Descriptor(), AppContext.BaseDirectory);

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

        foreach (var name in new[] { ManifestFixture.FirstClaimName, ManifestFixture.SecondClaimName })
        {
            var node = Assert.Single(
                nodes, n => n.Uid.Value == $"{ManifestFixture.Alpha}:{name}");
            Assert.Contains(
                "`trulic compile`",
                node.Properties.Single<SkippedTestNodeStateProperty>().Explanation,
                StringComparison.Ordinal);
        }
    }

    private static ClaimDescriptor Descriptor() => new(
        ManifestFixture.FirstClaimName,
        ManifestFixture.SourceFile, 36, 3, "Never overflows", ClaimKind.Forall, ManifestFixture.Alpha);
}
