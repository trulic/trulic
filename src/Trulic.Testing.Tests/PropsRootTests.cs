using System;
using System.IO;
using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// The package props find the root <c>trulic.json</c> by walking up from the
/// project, and the walk stops at the top of the checkout as the CLI's does
/// (#922): a folder that holds a <c>.git</c> directory, or the <c>.git</c>
/// file of a worktree or a submodule. Only MSBuild evaluates the props, so
/// each case runs it out of process on a probe project that imports them.
/// </summary>
[Collection(OutOfProcessBuilds.Name)]
public sealed class PropsRootTests : IDisposable
{
    private readonly string _above = Path.Combine(Path.GetTempPath(), "trulic-props-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_above))
            Directory.Delete(_above, recursive: true);
    }

    /// <summary>
    /// The root folder the props settle on for a project in
    /// <c>checkout/proj</c>, with a <c>trulic.json</c> in the folder above the
    /// checkout.
    /// </summary>
    private string ConfigDirectoryWith(Action<string> markCheckout)
    {
        var checkout = Path.Combine(_above, "checkout");
        var project = Path.Combine(checkout, "proj");
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(_above, "trulic.json"), "{}");
        markCheckout(checkout);
        var props = Path.Combine(
            DotnetCli.Recorded("TrulicRepositoryRoot"), "src", "Trulic.SourceGenerator", "build", "Trulic.SourceGenerator.props");
        File.WriteAllText(Path.Combine(project, "Probe.proj"), $"""
            <Project>
              <Import Project="{props}" />
              <Target Name="Show">
                <Message Importance="high" Text="config=[$(_TrulicConfigDirectory)]" />
              </Target>
            </Project>
            """);

        var run = DotnetCli.Run("msbuild Probe.proj -nologo -t:Show", project);

        Assert.True(run.ExitCode == 0, run.Output);
        var start = run.Output.IndexOf("config=[", StringComparison.Ordinal);
        Assert.True(start >= 0, run.Output);
        var end = run.Output.IndexOf(']', start);
        return run.Output[(start + "config=[".Length)..end];
    }

    [Fact]
    public void With_No_Git_Marker_The_Walk_Reaches_The_Folder_Above()
    {
        Assert.Equal(_above, ConfigDirectoryWith(_ => { }).TrimEnd('/', '\\'));
    }

    [Fact]
    public void A_Git_Folder_Stops_The_Walk()
    {
        Assert.Equal("", ConfigDirectoryWith(checkout =>
        {
            Directory.CreateDirectory(Path.Combine(checkout, ".git"));
            File.WriteAllText(Path.Combine(checkout, ".git", "HEAD"), "ref: refs/heads/main\n");
        }));
    }

    [Fact]
    public void A_Git_File_Stops_The_Walk()
    {
        // A worktree or a submodule: .git is a file that points elsewhere.
        Assert.Equal("", ConfigDirectoryWith(checkout =>
            File.WriteAllText(Path.Combine(checkout, ".git"), "gitdir: /elsewhere/.git/worktrees/checkout\n")));
    }

    [Theory]
    [InlineData("Release", "", "true")]
    [InlineData("Debug", "", "")]
    [InlineData("Release", "false", "false")]
    public void ProductionEmit_DefaultsToTrueInRelease_AndRespectsExplicitOverride(
        string configuration, string explicitValue, string expected)
    {
        var project = Path.Combine(_above, "prod-emit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(project);
        var props = Path.Combine(
            DotnetCli.Recorded("TrulicRepositoryRoot"), "src", "Trulic.SourceGenerator", "build", "Trulic.SourceGenerator.props");
        File.WriteAllText(Path.Combine(project, "Probe.proj"), $"""
            <Project>
              <PropertyGroup>
                <Configuration>{configuration}</Configuration>
              </PropertyGroup>
              <Import Project="{props}" />
              <Target Name="Show">
                <Message Importance="high" Text="prod=[$(TrulicProductionEmit)]" />
              </Target>
            </Project>
            """);

        var extra = string.IsNullOrEmpty(explicitValue) ? "" : $" -p:TrulicProductionEmit={explicitValue}";
        var run = DotnetCli.Run($"msbuild Probe.proj -nologo -t:Show{extra}", project);

        Assert.True(run.ExitCode == 0, run.Output);
        var start = run.Output.IndexOf("prod=[", StringComparison.Ordinal);
        Assert.True(start >= 0, run.Output);
        var end = run.Output.IndexOf(']', start);
        Assert.Equal(expected, run.Output[(start + "prod=[".Length)..end]);
    }
}
