using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Testing.Platform.Extensions.Messages;
using Trulic.Runtime.Internal.Verification;
using Trulic.Testing.Internal;
using Trulic.Testing.Tests.Fixtures;
using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// A test node's identity is its history. The platform keeps a row's past runs
/// under its <c>TestNodeUid</c>, so the Uid has to hold still across runs, across
/// machines, and across every edit that does not rename the row (ADR-0025).
/// </summary>
public class TestNodeIdentityTests
{
    [Fact]
    public void Uid_Is_The_Target_Function_And_The_Entry_Name()
    {
        Assert.Equal(
            $"{ManifestFixture.Alpha}:{ManifestFixture.VerifiedName}",
            VerificationNodes.Uid(ManifestFixture.Alpha, ManifestFixture.VerifiedName));
    }

    [Fact]
    public void Uid_Falls_Back_To_The_Entry_Name_Without_A_Target_Function()
    {
        Assert.Equal("host_injected", VerificationNodes.Uid(string.Empty, "host_injected"));
    }

    [Fact]
    public void Uid_Separates_Same_Named_Rows_Of_Two_Modules()
    {
        var alpha = VerificationNodes.Uid(ManifestFixture.Alpha, ManifestFixture.SharedName);
        var beta = VerificationNodes.Uid(ManifestFixture.Beta, ManifestFixture.SharedName);

        Assert.NotEqual(alpha, beta);
    }

    [Fact]
    public async Task Two_Modules_Sharing_A_Row_Name_Produce_Two_Nodes()
    {
        var nodes = await FixtureNodesAsync();

        var shared = nodes
            .Where(node => node.Uid.Value.EndsWith($":{ManifestFixture.SharedName}", StringComparison.Ordinal))
            .Select(node => node.Uid.Value)
            .ToList();

        Assert.Equal(2, shared.Count);
        Assert.Equal(2, shared.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Uid_Does_Not_Change_When_The_Logic_Hash_Changes()
    {
        var before = Entry(logicHash: 1);
        var after = Entry(logicHash: ulong.MaxValue);

        Assert.Equal(
            VerificationNodes.Discovered(before, AppContext.BaseDirectory).Uid.Value,
            VerificationNodes.Discovered(after, AppContext.BaseDirectory).Uid.Value);
    }

    [Fact]
    public async Task Two_Runs_Of_The_Same_Manifest_Produce_The_Same_Uids()
    {
        var first = (await FixtureNodesAsync()).Select(node => node.Uid.Value).ToList();
        var second = (await FixtureNodesAsync()).Select(node => node.Uid.Value).ToList();

        Assert.NotEmpty(first);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task No_Uid_Carries_A_Path_Or_A_Directory_Separator()
    {
        var nodes = await FixtureNodesAsync();

        Assert.NotEmpty(nodes);
        foreach (var node in nodes)
        {
            Assert.DoesNotContain('/', node.Uid.Value);
            Assert.DoesNotContain('\\', node.Uid.Value);
            Assert.DoesNotContain(AppContext.BaseDirectory, node.Uid.Value, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Display_Name_Is_The_Block_Title()
    {
        Assert.Equal("Adds up", VerificationNodes.DisplayName("Adds up", ManifestFixture.VerifiedName));
    }

    [Fact]
    public void Display_Name_Carries_The_Case_Index_Of_A_Multi_Assertion_Block()
    {
        Assert.Equal(
            "Holds the bound (case 2)",
            VerificationNodes.DisplayName("Holds the bound", ManifestFixture.FailedName));
    }

    [Fact]
    public void Display_Name_Falls_Back_To_The_Entry_Name_Without_A_Block_Title()
    {
        Assert.Equal("host_injected", VerificationNodes.DisplayName(string.Empty, "host_injected"));
    }

    [Fact]
    public void Location_Uses_The_Recorded_Path_When_The_File_Is_Not_On_Disk()
    {
        var entry = Entry(logicHash: 0);

        var location = VerificationNodes
            .Discovered(entry, AppContext.BaseDirectory)
            .Properties.Single<TestFileLocationProperty>();

        Assert.Equal(ManifestFixture.SourceFile, location.FilePath);
        Assert.Equal(entry.Line, location.LineSpan.Start.Line);
        Assert.Equal(entry.Column, location.LineSpan.Start.Column);
    }

    [Fact]
    public void Location_Probes_Beside_The_Test_Assembly_When_The_Recorded_Path_Is_Gone()
    {
        var beside = System.IO.Path.Combine(AppContext.BaseDirectory, "Located.trulic");
        System.IO.File.WriteAllText(beside, "module Located\n");
        try
        {
            var resolved = SourceFileLocator.Resolve(
                "/build/agent/work/Located.trulic", AppContext.BaseDirectory);

            Assert.Equal(beside, resolved);
        }
        finally
        {
            System.IO.File.Delete(beside);
        }
    }

    private static VerifyEntry Entry(ulong logicHash) => new(
        ManifestFixture.VerifiedName, ManifestFixture.SourceFile, 11, 3, "Adds up",
        logicHash, _ => { }, ManifestFixture.Alpha);

    private static async Task<IReadOnlyList<TestNode>> FixtureNodesAsync()
    {
        var framework = new TrulicTestFramework(AppContext.BaseDirectory);
        await framework.CreateTestSessionAsync(MtpHarness.CreateSessionContext());
        var nodes = await MtpHarness.DiscoverAsync(framework);
        return nodes
            .Where(node => node.Uid.Value.StartsWith("Fixture.", StringComparison.Ordinal))
            .ToList();
    }
}
