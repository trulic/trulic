using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.Testing.Platform.Extensions.Messages;
using Trulic.Runtime.Internal.Verification;
using Trulic.Testing.Internal;
using Trulic.Testing.Tests.Fixtures;
using Trulic.Verification;
using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// Test Explorer groups rows by the namespace and the type of
/// <c>TestMethodIdentifierProperty</c>. A node without that property gets
/// invented placeholder levels, so every node kind must carry one.
/// <para>
/// The shape is module → declaration → row. <c>TargetFunction</c> is
/// module-qualified, so its last dot separates the two.
/// </para>
/// </summary>
public class TestExplorerHierarchyTests
{
    private const string HostInjectedName = "host_injected";
    private const string ProblemSubject = "Contoso.Domain.dll";

    /// <summary>The namespace a row with no module of its own falls back to.</summary>
    private const string Framework = "Trulic.Testing";

    /// <summary>Every node kind, keyed by the factory that builds it.</summary>
    private static IReadOnlyDictionary<string, TestNode> Kinds { get; } =
        new Dictionary<string, TestNode>(StringComparer.Ordinal)
        {
            [nameof(VerificationNodes.Discovered)] =
                VerificationNodes.Discovered(Entry(ManifestFixture.Alpha), Base),
            [nameof(VerificationNodes.Executed)] =
                VerificationNodes.Executed(
                    Entry(ManifestFixture.Alpha), new VerificationResult(
                        ManifestFixture.VerifiedName, ManifestFixture.SourceFile, 11, 3,
                        VerificationState.Verified),
                    Base),
            [nameof(VerificationNodes.Undischarged)] =
                VerificationNodes.Undischarged(Descriptor(), Base),
            [nameof(VerificationNodes.Problem)] =
                VerificationNodes.Problem(new DiscoveryProblem(ProblemSubject, "unreadable")),
        };

    private static string Base => AppContext.BaseDirectory;

    [Theory]
    [InlineData(nameof(VerificationNodes.Discovered))]
    [InlineData(nameof(VerificationNodes.Executed))]
    public void A_Verify_Row_Groups_Under_Its_Module_And_Its_Declaration(string kind)
    {
        var identifier = Identifier(Kinds[kind]);

        Assert.Equal("Fixture.Alpha", identifier.Namespace);
        Assert.Equal("Compute", identifier.TypeName);
        Assert.Equal(ManifestFixture.VerifiedName, identifier.MethodName);
    }

    [Theory]
    [InlineData("Fixture.Alpha.Compute")]
    [InlineData("check:Fixture.Alpha.Compute")]
    public void OutcomeOwnerNamespace_DoesNotChangeTheDisplayModule(string target)
    {
        var node = VerificationNodes.Discovered(Entry(target), Base);
        var identifier = Identifier(node);
        Assert.Equal(("Fixture.Alpha", "Compute", ManifestFixture.VerifiedName),
            (identifier.Namespace, identifier.TypeName, identifier.MethodName));
        Assert.Equal(target + ":" + ManifestFixture.VerifiedName, node.Uid.Value);
    }

    [Fact]
    public void An_Undischarged_Claim_Groups_Under_Its_Module_And_Its_Declaration()
    {
        var identifier = Identifier(Kinds[nameof(VerificationNodes.Undischarged)]);

        Assert.Equal("Fixture.Alpha", identifier.Namespace);
        Assert.Equal("Compute", identifier.TypeName);
        Assert.Equal(ManifestFixture.FirstClaimName, identifier.MethodName);
    }

    [Fact]
    public void A_Discovery_Problem_Groups_Under_The_Framework()
    {
        var identifier = Identifier(Kinds[nameof(VerificationNodes.Problem)]);

        Assert.Equal(Framework, identifier.Namespace);
        Assert.Equal("Discovery", identifier.TypeName);
        Assert.Equal(ProblemSubject, identifier.MethodName);
    }

    [Fact]
    public void A_Row_Without_A_Target_Function_Groups_Under_The_Framework()
    {
        var node = VerificationNodes.Discovered(
            Entry(string.Empty, HostInjectedName), Base);

        var identifier = Identifier(node);
        Assert.Equal(Framework, identifier.Namespace);
        Assert.Equal("Untargeted", identifier.TypeName);
        Assert.Equal(HostInjectedName, identifier.MethodName);
    }

    [Fact]
    public void A_Target_Function_Without_A_Module_Keeps_Its_Declaration()
    {
        var node = VerificationNodes.Discovered(Entry("Total"), Base);

        var identifier = Identifier(node);
        Assert.Equal(Framework, identifier.Namespace);
        Assert.Equal("Total", identifier.TypeName);
    }

    /// <summary>
    /// The emitter always writes <c>{Module}.{Declaration}</c>, so these shapes
    /// reach the framework only from a host that builds an entry by hand. None
    /// of them may draw an empty level.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("Total")]
    [InlineData("Total.")]
    [InlineData(".Total")]
    public void No_Target_Function_Shape_Draws_An_Empty_Level(string targetFunction)
    {
        var identifier = Identifier(
            VerificationNodes.Discovered(Entry(targetFunction), Base));

        Assert.False(string.IsNullOrEmpty(identifier.Namespace), targetFunction);
        Assert.False(string.IsNullOrEmpty(identifier.TypeName), targetFunction);
    }

    /// <summary>
    /// The namespace and the type name are the two levels Test Explorer draws.
    /// An empty one of either brings back the placeholder level this property
    /// removes.
    /// </summary>
    [Fact]
    public void Every_Node_Kind_Carries_A_Non_Empty_Namespace_And_Type_Name()
    {
        var factories = typeof(VerificationNodes)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => method.ReturnType == typeof(TestNode))
            .Select(method => method.Name)
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(factories, Kinds.Keys.ToHashSet(StringComparer.Ordinal));

        foreach (var (kind, node) in Kinds)
        {
            var identifier = Identifier(node);
            Assert.False(string.IsNullOrEmpty(identifier.Namespace), kind);
            Assert.False(string.IsNullOrEmpty(identifier.TypeName), kind);
            Assert.False(string.IsNullOrEmpty(identifier.MethodName), kind);
        }
    }

    /// <summary>
    /// The platform renders <c>location.method</c> as
    /// <c>{MethodName}({ParameterTypeFullNames})</c> and drops the parentheses
    /// only for an empty array. A Trulic row takes no parameters, so the array
    /// stays empty and the rendered method is the row's identifier alone.
    /// </summary>
    [Fact]
    public void A_Row_Declares_No_Parameters_And_No_Generic_Arity()
    {
        foreach (var identifier in Kinds.Values.Select(Identifier))
        {
            Assert.Empty(identifier.ParameterTypeFullNames);
            Assert.Equal(0, identifier.MethodArity);
            Assert.Equal(string.Empty, identifier.AssemblyFullName);
            Assert.Equal(string.Empty, identifier.ReturnTypeFullName);
        }
    }

    /// <summary>
    /// The two properties are complementary, not alternative: the platform
    /// serializes the file location to <c>location.file</c> and
    /// <c>location.line-start</c>, and the method identifier to
    /// <c>location.type</c> and <c>location.method</c>. Navigation reads the
    /// first pair, so the grouping must not displace it.
    /// </summary>
    [Fact]
    public void A_Navigable_Row_Keeps_Its_File_Location_Beside_Its_Identifier()
    {
        var node = Kinds[nameof(VerificationNodes.Executed)];

        var location = node.Properties.Single<TestFileLocationProperty>();
        Assert.Equal(ManifestFixture.SourceFile, location.FilePath);
        Assert.Equal(11, location.LineSpan.Start.Line);
        Assert.Equal("Compute", Identifier(node).TypeName);
    }

    [Fact]
    public async Task Every_Published_Node_Carries_A_Method_Identifier()
    {
        var framework = new TrulicTestFramework(Base);
        await framework.CreateTestSessionAsync(MtpHarness.CreateSessionContext());

        var nodes = await MtpHarness.RunAsync(framework);

        Assert.NotEmpty(nodes);
        foreach (var node in nodes)
        {
            var identifier = Identifier(node);
            Assert.False(string.IsNullOrEmpty(identifier.Namespace), node.Uid.Value);
            Assert.False(string.IsNullOrEmpty(identifier.TypeName), node.Uid.Value);
        }
    }

    [Fact]
    public async Task TreeNodeFilter_SelectsOnlyMatchingRowsForRunAndDiscover()
    {
        var framework = new TrulicTestFramework(Base);
        await framework.CreateTestSessionAsync(MtpHarness.CreateSessionContext());
#pragma warning disable TPEXP
        var filter = MtpHarness.TreeFilter($"/*/Fixture.Alpha/Compute/{ManifestFixture.VerifiedName}");
#pragma warning restore TPEXP

        var runNodes = await MtpHarness.RunAsync(framework, filter);
        var discoveredNodes = await MtpHarness.DiscoverAsync(framework, filter);

        var runEntries = runNodes.Where(n => !n.Uid.Value.StartsWith("trulic-discovery:", StringComparison.Ordinal)).ToList();
        var discoveredEntries = discoveredNodes.Where(n => !n.Uid.Value.StartsWith("trulic-discovery:", StringComparison.Ordinal)).ToList();

        var runNode = Assert.Single(runEntries);
        var discoveredNode = Assert.Single(discoveredEntries);
        Assert.Equal($"{ManifestFixture.Alpha}:{ManifestFixture.VerifiedName}", runNode.Uid.Value);
        Assert.Equal(runNode.Uid.Value, discoveredNode.Uid.Value);
    }

    private static TestMethodIdentifierProperty Identifier(TestNode node) =>
        node.Properties.Single<TestMethodIdentifierProperty>();

    private static VerifyEntry Entry(
        string targetFunction, string name = ManifestFixture.VerifiedName) =>
        new(name, ManifestFixture.SourceFile, 11, 3, "Adds up", 0xC0FFEE,
            context => context.Pass(), targetFunction);

    private static ClaimDescriptor Descriptor() => new(
        ManifestFixture.FirstClaimName, ManifestFixture.SourceFile, 36, 3,
        "Never overflows", ClaimKind.Forall, ManifestFixture.Alpha);
}
