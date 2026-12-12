using System;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// The package props give the generator the files of the Trulic projects a project references (ADR-0050). Only
/// MSBuild evaluates the props, so each case runs the props' target out of process on a probe project.
/// </summary>
[Collection(OutOfProcessBuilds.Name)]
public sealed class PropsReferenceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "trulic-props-refs-" + Guid.NewGuid().ToString("N"));

    public PropsReferenceTests() => Directory.CreateDirectory(Path.Combine(_root, ".git"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private static string Props => Path.Combine(
        DotnetCli.Recorded("TrulicRepositoryRoot"), "src", "Trulic.SourceGenerator", "build", "Trulic.SourceGenerator.props");

    private void Write(string relative, string content)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    /// <summary>A probe project at <paramref name="relative"/>: it imports the props, runs their target and prints
    /// the AdditionalFiles and the direct references it passes to the generator.</summary>
    private void Probe(string relative, string properties = "", string references = "") =>
        Write(relative, $"""
            <Project>
              <PropertyGroup>{properties}</PropertyGroup>
              <ItemGroup>{references}</ItemGroup>
              <Import Project="{Props}" />
              <Target Name="Show" DependsOnTargets="_TrulicReferenceInputs">
                <PropertyGroup><IntermediateOutputPath>obj/</IntermediateOutputPath></PropertyGroup>
                <Message Importance="high" Text="files=[@(AdditionalFiles->'%(FullPath)')]" />
                <Message Importance="high" Text="direct=[$(TrulicProjectReferences)]" />
              </Target>
            </Project>
            """);

    private string Run(string relative)
    {
        var run = DotnetCli.Run($"msbuild \"{Path.GetFileName(relative)}\" -nologo -t:Show", Path.Combine(_root, Path.GetDirectoryName(relative)!));
        Assert.True(run.ExitCode == 0, run.Output);
        return run.Output;
    }

    [Fact]
    public void A_Project_That_Lists_Its_Own_Files_Gets_No_Other_File_Of_Its_Folder()
    {
        // The older layout: the trulic.json is above the project, which lists its sources itself.
        Write("trulic.json", "{}");
        Write("app/Unlisted.trulic", "module Unlisted\n");
        Probe("app/App.proj", "<EnableDefaultTrulicItems>false</EnableDefaultTrulicItems>");

        var output = Run("app/App.proj");

        Assert.DoesNotContain("Unlisted.trulic", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Project_Gets_The_Files_Of_Each_Trulic_Project_It_Reaches_And_Names_Its_Direct_References()
    {
        Write("core/trulic.json", "{}");
        Write("core/Money.trulic", "module Core.Money\n");
        Write("core/Core.proj", "<Project />");
        Write("lib/trulic.json", """{ "references": ["../core"] }""");
        Write("lib/Prices.trulic", "module Lib.Prices\n");
        Probe("lib/Lib.proj", references: """<ProjectReference Include="../core/Core.proj" />""");
        Write("plain/Plain.proj", "<Project />");
        Write("app/trulic.json", """{ "references": ["../lib"] }""");
        Probe("app/App.proj", references: """<ProjectReference Include="../lib/Lib.proj" /><ProjectReference Include="../plain/Plain.proj" />""");

        var output = Run("app/App.proj");

        // Core comes through Lib, which the probe asks for its own references. The temp folder may reach MSBuild
        // through a link (macOS), so the paths are matched by their ends.
        var separator = Path.DirectorySeparatorChar;
        Assert.Contains($"{separator}core{separator}Money.trulic", output, StringComparison.Ordinal);
        Assert.Contains($"{separator}lib{separator}Prices.trulic", output, StringComparison.Ordinal);
        Assert.Matches($@"direct=\[[^\]|]*{Regex.Escape($"{separator}lib{separator}")}\|[^\]|]*{Regex.Escape($"{separator}plain{separator}")}\]", output);
    }

    [Fact]
    public void A_Reference_Without_The_Props_Still_Brings_The_Sdks_Transitive_References()
    {
        Write("core/trulic.json", "{}");
        Write("core/Money.trulic", "module Core.Money\n");
        Write("core/Core.proj", "<Project />");
        // Lib does not import the props, so it cannot name what it reaches; the SDK's transitive list still does.
        Write("lib/trulic.json", """{ "references": ["../core"] }""");
        Write("lib/Lib.proj", """<Project><ItemGroup><ProjectReference Include="../core/Core.proj" /></ItemGroup></Project>""");
        Write("app/trulic.json", """{ "references": ["../lib"] }""");
        Probe("app/App.proj", references: """
            <ProjectReference Include="../lib/Lib.proj" />
            <ProjectReference Include="../core/Core.proj" />
            <_TransitiveProjectReferences Include="../core/Core.proj" />
            """);

        var output = Run("app/App.proj");

        var separator = Path.DirectorySeparatorChar;
        Assert.Contains($"{separator}core{separator}Money.trulic", output, StringComparison.Ordinal);
        Assert.Matches($@"direct=\[[^\]|]*{Regex.Escape($"{separator}lib{separator}")}\]", output);
    }
}
