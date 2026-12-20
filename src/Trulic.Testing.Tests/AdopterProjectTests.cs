using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// ADR-0025 promises the adopter writes no code: a project with one reference
/// to this package and one to the domain project becomes a test application.
/// That guarantee lives in MSBuild, where nothing else in this suite can see it,
/// so the fixture under <c>Adopter/</c> is built and run the way an adopter
/// builds and runs one.
/// <para>
/// The fixture references the framework's project rather than its package,
/// because a package built from this tree needs the whole dependency chain in a
/// local feed. <see cref="PackageLayoutTests"/> covers the layout that carries
/// the same files into a nupkg.
/// </para>
/// </summary>
[Collection(OutOfProcessBuilds.Name)]
public class AdopterProjectTests : IClassFixture<AdopterProjectTests.Fixture>
{
    private readonly Fixture _fixture;

    public AdopterProjectTests(Fixture fixture) => _fixture = fixture;

    [Fact]
    public void The_Adopter_Project_Holds_No_Source_File()
    {
        var sources = Directory
            .EnumerateFiles(_fixture.ProjectDirectory, "*.cs", SearchOption.TopDirectoryOnly)
            .ToList();

        Assert.True(sources.Count == 0,
            "the adopter's project must hold no source file; found: "
            + string.Join(", ", sources.Select(Path.GetFileName)));
    }

    [Fact]
    public void The_Build_Generates_The_Entry_Point()
    {
        Assert.True(_fixture.BuildSucceeded, _fixture.BuildLog);

        var generated = Directory
            .EnumerateFiles(
                Path.Combine(_fixture.ProjectDirectory, "obj"),
                "MicrosoftTestingPlatformEntryPoint.cs",
                SearchOption.AllDirectories)
            .FirstOrDefault();

        Assert.NotNull(generated);
        var text = File.ReadAllText(generated!);
        Assert.Contains("CreateBuilderAsync", text, StringComparison.Ordinal);
        Assert.Contains("Main(string[] args)", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_Build_Produces_An_Application()
    {
        Assert.True(_fixture.BuildSucceeded, _fixture.BuildLog);

        var runtimeConfig = Path.Combine(
            _fixture.OutputDirectory, "TrulicAdopter.runtimeconfig.json");
        Assert.True(File.Exists(runtimeConfig),
            $"expected an application runtime configuration at '{runtimeConfig}'");
    }

    [Fact]
    public void The_Application_Reports_The_Domain_Rows_And_Exits_Clean()
    {
        Assert.True(_fixture.BuildSucceeded, _fixture.BuildLog);

        var run = Fixture.RunApplication(_fixture.OutputDirectory);

        Assert.True(run.ExitCode == 0, run.Output);
        Assert.Contains("total: 3", run.Output, StringComparison.Ordinal);
        Assert.Contains("failed: 0", run.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// The safety property at process level. An application whose domain
    /// assembly is gone must not exit clean, because a clean exit with no rows
    /// is what a passing run looks like from CI (ADR-0025).
    /// </summary>
    [Fact]
    public void The_Application_Fails_When_The_Domain_Assembly_Is_Gone()
    {
        Assert.True(_fixture.BuildSucceeded, _fixture.BuildLog);

        var stripped = _fixture.CopyOutputWithoutDomainAssembly();
        try
        {
            var run = Fixture.RunApplication(stripped);

            // 10 is the platform's exit code for a test framework whose session failed.
            Assert.True(run.ExitCode == 10,
                "an application that found no verification manifest must exit 10; a run with no "
                + "rows in it is indistinguishable from a passing run:\n" + run.Output);
            var expected = SessionSafetyTests.ExpectedNoManifestMessage(
                Path.TrimEndingDirectorySeparator(stripped) + Path.DirectorySeparatorChar);
            Assert.Matches(Regex.Escape(expected) + @"\r?\n", run.Output);
        }
        finally
        {
            Directory.Delete(stripped, recursive: true);
        }
    }

    /// <summary>
    /// The execution core sits in every adopter's output because the framework
    /// depends on it, and it carries the toolchain's own dogfooded rows. Those
    /// rows are not the adopter's.
    /// </summary>
    [Fact]
    public void The_Application_Does_Not_Report_The_Toolchain_Rows()
    {
        Assert.True(_fixture.BuildSucceeded, _fixture.BuildLog);
        Assert.True(
            File.Exists(Path.Combine(_fixture.OutputDirectory, "Trulic.Verification.Execution.dll")),
            "the execution core must sit in the adopter's output, or this asserts nothing");

        var run = Fixture.RunApplication(_fixture.OutputDirectory);

        Assert.Contains("total: 3", run.Output, StringComparison.Ordinal);
    }

    public sealed class Fixture
    {
        public Fixture()
        {
            var configuration = DotnetCli.Configuration;
            ProjectDirectory = Path.Combine(
                Path.GetFullPath(DotnetCli.Recorded("TrulicAdopterFixtureDirectory")), "App");
            OutputDirectory = Path.Combine(ProjectDirectory, "bin", configuration, "net11.0");

            var build = DotnetCli.Run(
                $"build \"{Path.Combine(ProjectDirectory, "TrulicAdopter.csproj")}\" "
                + $"-c {configuration} --nologo",
                ProjectDirectory);
            BuildSucceeded = build.ExitCode == 0;
            BuildLog = build.Output;
        }

        public string ProjectDirectory { get; }

        public string OutputDirectory { get; }

        public bool BuildSucceeded { get; }

        public string BuildLog { get; }

        internal static ProcessRun RunApplication(string directory) =>
            DotnetCli.Run($"\"{Path.Combine(directory, "TrulicAdopter.dll")}\"", directory);

        public string CopyOutputWithoutDomainAssembly()
        {
            // Beside the build output, not under the temp folder: macOS reaches that through
            // a symbolic link, and the host reports the resolved path.
            var target = Path.Combine(
                ProjectDirectory, "bin", "no-domain-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(target);

            foreach (var file in Directory.EnumerateFiles(OutputDirectory))
            {
                var name = Path.GetFileName(file);
                if (name.StartsWith("Adopter.Domain", StringComparison.Ordinal)) continue;
                File.Copy(file, Path.Combine(target, name));
            }

            return target;
        }
    }
}
