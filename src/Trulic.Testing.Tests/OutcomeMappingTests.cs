using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Testing.Platform.Extensions.Messages;
using Trulic.Testing.Internal;
using Trulic.Testing.Tests.Fixtures;
using Trulic.Verification;
using Xunit;
using PolicyFunctions = Trulic.Verification.VerificationPolicy.VerificationPolicyFunctions;

namespace Trulic.Testing.Tests;

/// <summary>
/// The four-state outcome model maps onto the platform without loss, and the
/// mapping is the verified <c>TestNodeOutcome</c> of
/// <c>VerificationPolicy.trulic</c> — not a switch written here beside it.
/// </summary>
public class OutcomeMappingTests
{
    /// <summary>
    /// The platform's state type for each outcome word the policy can return.
    /// One side of every assertion below is read from the policy, the other
    /// from the framework, so neither can drift into agreement with itself.
    /// </summary>
    private static readonly Dictionary<string, Type> PlatformStates = new(StringComparer.Ordinal)
    {
        ["Passed"] = typeof(PassedTestNodeStateProperty),
        ["Failed"] = typeof(FailedTestNodeStateProperty),
        ["Error"] = typeof(ErrorTestNodeStateProperty),
        ["Skipped"] = typeof(SkippedTestNodeStateProperty),
    };

    [Theory]
    [InlineData(VerificationState.Verified, typeof(PassedTestNodeStateProperty))]
    [InlineData(VerificationState.Failed, typeof(FailedTestNodeStateProperty))]
    [InlineData(VerificationState.Unverified, typeof(ErrorTestNodeStateProperty))]
    [InlineData(VerificationState.Refused, typeof(SkippedTestNodeStateProperty))]
    public void Each_State_Maps_To_Its_Platform_Property(VerificationState state, Type expected)
    {
        Assert.IsType(expected, VerificationNodes.StateProperty(state, "why"));
    }

    [Fact]
    public void Every_State_Takes_The_Platform_Property_The_Policy_Names()
    {
        foreach (var state in Enum.GetValues<VerificationState>())
        {
            var word = PolicyFunctions.TestNodeOutcome(state.ToPolicy());

            Assert.True(PlatformStates.TryGetValue(word, out var expected),
                $"VerificationPolicy.TestNodeOutcome returned '{word}' for {state}, "
                + "which this framework has no test node state for");
            Assert.IsType(expected, VerificationNodes.StateProperty(state, "why"));
        }
    }

    [Fact]
    public void The_Four_States_Take_Four_Distinct_Platform_Properties()
    {
        var produced = Enum.GetValues<VerificationState>()
            .Select(state => VerificationNodes.StateProperty(state, "why").GetType())
            .ToList();

        Assert.Equal(4, produced.Count);
        Assert.Equal(4, produced.Distinct().Count());
    }

    [Fact]
    public void The_Explanation_Reaches_The_Platform_Property()
    {
        foreach (var state in Enum.GetValues<VerificationState>())
        {
            Assert.Equal("why", VerificationNodes.StateProperty(state, "why").Explanation);
        }
    }

    [Fact]
    public async Task The_Fixture_Rows_Land_In_The_Expected_State_Counts()
    {
        var nodes = await FixtureRunAsync();

        Assert.Equal(3, Count<PassedTestNodeStateProperty>(nodes));
        Assert.Equal(1, Count<FailedTestNodeStateProperty>(nodes));
        Assert.Equal(1, Count<ErrorTestNodeStateProperty>(nodes));
        // One refused verify row plus the two undischarged claims (ADR-0024).
        Assert.Equal(3, Count<SkippedTestNodeStateProperty>(nodes));
        Assert.Equal(8, nodes.Count);
    }

    [Fact]
    public async Task A_Failed_Row_Renders_Its_Location_Expectation_And_Trace()
    {
        var explanation = await ExplanationAsync(ManifestFixture.FailedName);

        Assert.Contains(ManifestFixture.SourceFile, explanation, StringComparison.Ordinal);
        Assert.Contains("18,3", explanation, StringComparison.Ordinal);
        Assert.Contains("Holds the bound", explanation, StringComparison.Ordinal);
        Assert.Contains(ManifestFixture.FailedExpected, explanation, StringComparison.Ordinal);
        Assert.Contains(ManifestFixture.FailedActual, explanation, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Failed_Row_Carries_No_Synthesized_Exception()
    {
        var nodes = await FixtureRunAsync();
        var failed = nodes
            .Select(node => node.Properties.SingleOrDefault<FailedTestNodeStateProperty>())
            .Single(property => property is not null)!;

        Assert.Null(failed.Exception);
    }

    /// <summary>
    /// The value-level trace only exists because the executor re-runs a failed
    /// entry with capture on. <c>RunSingle</c> skips that re-run, so a trace in
    /// the rendered failure is the evidence the framework goes through
    /// <c>VerificationExecutor.Run</c> (#344, ADR-0025).
    /// </summary>
    [Fact]
    public async Task A_Failed_Row_Carries_The_Value_Level_Trace()
    {
        var explanation = await ExplanationAsync(ManifestFixture.FailedName);

        Assert.Contains(
            $"{ManifestFixture.TracedBinding} = {ManifestFixture.TracedValue}",
            explanation,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_Unverified_Row_Carries_The_Real_Stack()
    {
        var explanation = await ExplanationAsync(ManifestFixture.UnverifiedName);

        Assert.Contains(ManifestFixture.DefectMessage, explanation, StringComparison.Ordinal);
        Assert.Contains(nameof(InvalidOperationException), explanation, StringComparison.Ordinal);
        Assert.Contains(" at ", explanation, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Verified_Row_Explains_Nothing()
    {
        Assert.Equal(string.Empty, await ExplanationAsync(ManifestFixture.VerifiedName));
    }

    private static int Count<TState>(IEnumerable<TestNode> nodes)
        where TState : TestNodeStateProperty =>
        nodes.Count(node => node.Properties.SingleOrDefault<TState>() is not null);

    private static async Task<string> ExplanationAsync(string entryName)
    {
        var node = (await FixtureRunAsync())
            .Single(n => n.Uid.Value == $"{ManifestFixture.Alpha}:{entryName}");
        return node.Properties.Single<TestNodeStateProperty>().Explanation ?? string.Empty;
    }

    private static async Task<IReadOnlyList<TestNode>> FixtureRunAsync()
    {
        var framework = new TrulicTestFramework(AppContext.BaseDirectory);
        await framework.CreateTestSessionAsync(MtpHarness.CreateSessionContext());
        var nodes = await MtpHarness.RunAsync(framework);
        return nodes
            .Where(node => node.Uid.Value.StartsWith("Fixture.", StringComparison.Ordinal))
            .ToList();
    }
}
