using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Testing.Platform.Extensions.Messages;
using Trulic.Testing.Tests.Fixtures;
using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// The property ADR-0025 calls the reason discovery must fail loudly. A domain
/// assembly bound to a different <c>Trulic.Runtime</c>, a missing project
/// reference, or a renamed output directory each leave the framework with no
/// rows. Reporting zero rows and exiting clean would then read as a passing
/// run, and every verify assertion in the product would stop being checked
/// with nothing on screen to say so.
/// </summary>
public class SessionSafetyTests : IDisposable
{
    private readonly string _emptyDirectory = Path.Combine(
        Path.GetTempPath(), "trulic-testing-" + Guid.NewGuid().ToString("N"));

    public SessionSafetyTests() => Directory.CreateDirectory(_emptyDirectory);

    public void Dispose()
    {
        if (Directory.Exists(_emptyDirectory)) Directory.Delete(_emptyDirectory, recursive: true);
        GC.SuppressFinalize(this);
    }

    [Fact]
    public async Task Session_Fails_When_No_Assembly_Carries_A_Manifest()
    {
        var framework = new TrulicTestFramework(_emptyDirectory);

        var result = await framework.CreateTestSessionAsync(MtpHarness.CreateSessionContext());

        Assert.False(result.IsSuccess,
            "a session that found no verification manifest must fail: reporting zero rows "
            + "and exiting clean is indistinguishable from a passing run");
        Assert.Equal(ExpectedNoManifestMessage(_emptyDirectory), result.ErrorMessage);
    }

    /// <summary>
    /// The framework cannot tell a missing domain reference from a production
    /// build of the domain, so the message gives the fix for each.
    /// </summary>
    internal static string ExpectedNoManifestMessage(string directory) =>
        $"No assembly in '{directory}' carries a Trulic verification manifest, so this session "
        + "has no rows to report. Check two causes. A missing reference: add a ProjectReference "
        + "to the domain project that holds the .trulic modules. A production build: the domain "
        + "project omits the manifest when TrulicProductionEmit is true, the default in Release. "
        + "For a verification run, rebuild with -c Debug, or with -p:TrulicProductionEmit=false.";

    [Fact]
    public async Task Session_That_Found_Nothing_Reports_No_Row_At_All()
    {
        var framework = new TrulicTestFramework(_emptyDirectory);
        await framework.CreateTestSessionAsync(MtpHarness.CreateSessionContext());

        var nodes = await MtpHarness.RunAsync(framework);

        Assert.Empty(nodes);
    }

    [Fact]
    public async Task Session_Succeeds_When_A_Domain_Assembly_Is_Present()
    {
        var framework = new TrulicTestFramework(AppContext.BaseDirectory);

        var result = await framework.CreateTestSessionAsync(MtpHarness.CreateSessionContext());

        Assert.True(result.IsSuccess, result.ErrorMessage);
    }

    [Fact]
    public async Task Unreadable_Manifest_Becomes_An_Error_Node()
    {
        var framework = new TrulicTestFramework(AppContext.BaseDirectory);
        await framework.CreateTestSessionAsync(MtpHarness.CreateSessionContext());

        var nodes = await MtpHarness.RunAsync(framework);

        var errors = nodes
            .Where(node => node.Properties.SingleOrDefault<ErrorTestNodeStateProperty>() is not null)
            .ToList();
        var foreign = Assert.Single(
            errors, node => node.Uid.Value.Contains("Foreign", StringComparison.Ordinal));
        var explanation = foreign.Properties.Single<ErrorTestNodeStateProperty>().Explanation;
        Assert.Contains("Trulic.Runtime", explanation, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unreadable_Manifest_Is_Reported_During_Discovery_Too()
    {
        var framework = new TrulicTestFramework(AppContext.BaseDirectory);
        await framework.CreateTestSessionAsync(MtpHarness.CreateSessionContext());

        var nodes = await MtpHarness.DiscoverAsync(framework);

        Assert.Contains(nodes, node =>
            node.Properties.SingleOrDefault<ErrorTestNodeStateProperty>() is not null);
    }

    [Fact]
    public async Task Missing_Probe_Directory_Becomes_An_Error_Node()
    {
        var missing = Path.Combine(_emptyDirectory, "not-a-directory");
        var framework = new TrulicTestFramework(missing);
        await framework.CreateTestSessionAsync(MtpHarness.CreateSessionContext());

        var nodes = await MtpHarness.RunAsync(framework);

        var node = Assert.Single(nodes);
        Assert.NotNull(node.Properties.SingleOrDefault<ErrorTestNodeStateProperty>());
        Assert.Contains(missing, node.Uid.Value, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fixture_Rows_Are_Reported_When_A_Manifest_Is_Present()
    {
        var framework = new TrulicTestFramework(AppContext.BaseDirectory);
        await framework.CreateTestSessionAsync(MtpHarness.CreateSessionContext());

        var nodes = await MtpHarness.RunAsync(framework);

        Assert.Contains(nodes, node =>
            node.Uid.Value == $"{ManifestFixture.Alpha}:{ManifestFixture.VerifiedName}");
    }
}
