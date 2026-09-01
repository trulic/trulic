using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Xml.Linq;
using Xunit;

namespace Trulic.Verification.Tests.Smt;

/// <summary>
/// The acquisition of the Microsoft.Z3 package. nuget.org stops at 4.12.2, so
/// the solver tier takes its package from the upstream release asset through a
/// pinned local feed that <c>src/Z3Acquisition.targets</c> fills at restore
/// time.
///
/// <para>A checksum gate nobody can make fail is the no-executable-counterpart
/// axis of <c>docs/testing/unfalsifiable-surface-taxonomy.md</c>, so the gate is
/// driven here against a package whose bytes are wrong, and against a package
/// whose bytes are right with the download made impossible.</para>
/// </summary>
public class Z3PackageAcquisitionTests
{
    /// <summary>
    /// A source no fetch can reach, so an acquisition that reaches for the
    /// network reports it.
    /// </summary>
    private const string UnreachableSource = "https://z3.invalid/unreachable.nupkg";

    private static string RepositoryRoot => Path.GetFullPath(Recorded("TrulicRepositoryRoot"));

    private static string AcquisitionTargets =>
        Path.Combine(RepositoryRoot, "src", "Z3Acquisition.targets");

    private static string CentralPackagesProps =>
        Path.Combine(RepositoryRoot, "src", "Directory.Packages.props");

    private static string RootNuGetConfig => Path.Combine(RepositoryRoot, "nuget.config");

    /// <summary>
    /// The Microsoft.Z3 version central package management resolves, read from
    /// the props file itself rather than from the acquisition it drives.
    /// </summary>
    private static string CentrallyManagedZ3Version =>
        XDocument.Load(CentralPackagesProps)
            .Descendants("PackageVersion")
            .Single(e => (string?)e.Attribute("Include") == "Microsoft.Z3")
            .Attribute("Version")!.Value;

    [Fact]
    public void TheAcquisition_TakesItsVersionFromCentralPackageManagement()
    {
        var evaluated = Evaluate("Z3PackageVersion");

        Assert.Equal(CentrallyManagedZ3Version, evaluated);
    }

    [Fact]
    public void TheAcquisition_AddressesTheUpstreamReleaseAssetForThatVersion()
    {
        var version = CentrallyManagedZ3Version;

        Assert.Equal(
            $"https://github.com/Z3Prover/z3/releases/download/z3-{version}/Microsoft.Z3.{version}.nupkg",
            Evaluate("Z3PackageUrl"));
    }

    [Fact]
    public void TheAcquisition_WritesThePackageWhereTheRootNuGetConfigReadsIt()
    {
        var configured = XDocument.Load(RootNuGetConfig)
            .Root!.Element("packageSources")!
            .Elements("add")
            .Single(e => (string?)e.Attribute("key") == "z3-feed")
            .Attribute("value")!.Value;

        Assert.Equal(
            Normalize(Path.Combine(Path.GetDirectoryName(RootNuGetConfig)!, configured)),
            Normalize(Evaluate("Z3FeedDirectory")));
    }

    /// <summary>
    /// The whole source list, in order. A local feed appended to whatever a
    /// machine already configured is a different restore on every machine, so
    /// the clear and the two sources are one statement, not three.
    /// </summary>
    [Fact]
    public void TheRootNuGetConfig_ClearsEveryInheritedSourceAndNamesTwo()
    {
        var sources = XDocument.Load(RootNuGetConfig).Root!.Element("packageSources")!;

        var declared = sources.Elements()
            .Select(e => e.Name.LocalName == "clear"
                ? "clear"
                : $"{(string?)e.Attribute("key")}={(string?)e.Attribute("value")}")
            .ToArray();

        Assert.Equal(
            new[]
            {
                "clear",
                "z3-feed=artifacts/z3-feed",
                "nuget.org=https://api.nuget.org/v3/index.json",
            },
            declared);
    }

    /// <summary>
    /// The acquisition is imported by one project, so every other consumer
    /// depends on reaching it. A project that references the package and reaches
    /// no import site restores against nuget.org, which stops at 4.12.2.
    /// </summary>
    [Fact]
    public void EveryProjectThatReferencesTheSolver_ReachesTheAcquisition()
    {
        var projects = Directory
            .GetFiles(Path.Combine(RepositoryRoot, "src"), "*.csproj", SearchOption.AllDirectories)
            .ToDictionary(path => path, XDocument.Load, StringComparer.Ordinal);

        var consumers = projects
            .Where(p => p.Value.Descendants("PackageReference")
                .Any(r => (string?)r.Attribute("Include") == "Microsoft.Z3"))
            .Select(p => p.Key)
            .ToArray();

        // The rule below is silent over an empty population, and the population
        // is what a refactor moves.
        Assert.NotEmpty(consumers);

        var unreached = consumers
            .Where(consumer => !Closure(consumer, projects).Any(p => Imports(projects[p])))
            .Select(Path.GetFileNameWithoutExtension)
            .ToArray();

        Assert.Empty(unreached);
    }

    private static bool Imports(XDocument project) =>
        project.Descendants("Import")
            .Any(i => ((string?)i.Attribute("Project"))?.EndsWith(
                "Z3Acquisition.targets", StringComparison.Ordinal) == true);

    /// <summary>
    /// A project and everything its project references reach, which is the set
    /// a restore of that project evaluates.
    /// </summary>
    private static HashSet<string> Closure(
        string project, Dictionary<string, XDocument> projects)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>([project]);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (!projects.ContainsKey(current) || !seen.Add(current)) continue;

            foreach (var reference in projects[current].Descendants("ProjectReference"))
            {
                var relative = ((string?)reference.Attribute("Include"))?.Replace('\\', '/');
                if (relative is null) continue;
                pending.Push(Path.GetFullPath(
                    Path.Combine(Path.GetDirectoryName(current)!, relative)));
            }
        }

        return seen;
    }

    [Fact]
    public void TheAcquiredPackage_CarriesThePinnedBytes()
    {
        var package = AcquiredPackage();

        Assert.Equal(Evaluate("Z3PackageSha256"), Sha256OfFile(package));
    }

    /// <summary>
    /// The payload ADR-0031 records: one managed assembly over netstandard2.0,
    /// and one native library per pinned runtime identifier. The byte total is
    /// asserted rather than described, so the day it moves it fails.
    /// </summary>
    [Fact]
    public void TheAcquiredPackage_CarriesOneManagedAssemblyAndSixNativeRuntimes()
    {
        using var archive = ZipFile.OpenRead(AcquiredPackage());

        var payload = archive.Entries
            .Where(e => e.FullName.StartsWith("lib/", StringComparison.Ordinal)
                || e.FullName.StartsWith("runtimes/", StringComparison.Ordinal))
            .OrderBy(e => e.FullName, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            new[]
            {
                "lib/netstandard2.0/Microsoft.Z3.dll",
                "lib/netstandard2.0/Microsoft.Z3.xml",
                "runtimes/linux-arm64/native/libz3.so",
                "runtimes/linux-x64/native/libz3.so",
                "runtimes/osx-arm64/native/libz3.dylib",
                "runtimes/osx-x64/native/libz3.dylib",
                "runtimes/win-arm64/native/libz3.dll",
                "runtimes/win-x64/native/libz3.dll",
            },
            payload.Select(e => e.FullName));

        Assert.Equal(
            159_286_784,
            payload.Where(e => e.FullName.StartsWith("runtimes/", StringComparison.Ordinal))
                .Sum(e => e.Length));
    }

    /// <summary>
    /// The gate driven red: a package whose bytes are not the pinned bytes
    /// stops the restore and leaves nothing behind for the next one to trust.
    /// </summary>
    [Fact]
    public void APackageThatIsNotThePinnedBytes_StopsTheRestoreAndIsRemoved()
    {
        using var feed = new TemporaryFeed();
        var planted = Encoding.UTF8.GetBytes("this is not the Microsoft.Z3 package");
        feed.Plant(planted);

        var run = Acquire(feed, UnreachableSource);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(Sha256OfBytes(planted), run.Output, StringComparison.Ordinal);
        Assert.Contains(Evaluate("Z3PackageSha256"), run.Output, StringComparison.Ordinal);
        Assert.False(File.Exists(feed.PackagePath));
    }

    /// <summary>
    /// The other direction of the same condition. Without this the idempotence
    /// test below passes for an acquisition that never fetches anything.
    /// </summary>
    [Fact]
    public void APackageMissingFromTheFeed_IsFetched()
    {
        using var feed = new TemporaryFeed();

        var run = Acquire(feed, UnreachableSource);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(UnreachableSource, run.Output, StringComparison.Ordinal);
    }

    /// <summary>
    /// Idempotence, stated so it can fail: the download is made impossible, so
    /// a second acquisition that reached for the network could not pass.
    /// </summary>
    [Fact]
    public void APackageAlreadyInTheFeed_IsNotFetchedAgain()
    {
        using var feed = new TemporaryFeed();
        File.Copy(AcquiredPackage(), feed.PackagePath);
        var before = Sha256OfFile(feed.PackagePath);

        var run = Acquire(feed, UnreachableSource);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(before, Sha256OfFile(feed.PackagePath));
    }

    private static string AcquiredPackage()
    {
        var path = Path.Combine(
            Evaluate("Z3FeedDirectory"),
            $"Microsoft.Z3.{CentrallyManagedZ3Version}.nupkg");
        Assert.True(File.Exists(path),
            $"the restore that built this suite must leave the package at '{path}'");
        return path;
    }

    private static string Normalize(string directory) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));

    private static string Sha256OfFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static string Sha256OfBytes(byte[] bytes) =>
        Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>
    /// A property as the acquisition itself evaluates it, read out of MSBuild
    /// rather than re-derived here — the file under test is the only place the
    /// pin is written down.
    /// </summary>
    /// <remarks>
    /// The runner below repeats Trulic.Testing.Tests' DotnetCli, which this
    /// project cannot reference. The two share the reasons for every line: a
    /// reused MSBuild node hangs on the redirected pipes, and reading one pipe
    /// to the end first deadlocks on the other.
    /// </remarks>
    private static string Evaluate(string property)
    {
        var run = MSBuild(
            $"\"{ProbeProject.Path}\" -getProperty:{property} -t:ResolveZ3PackagePin -nologo");
        Assert.Equal(0, run.ExitCode);
        return run.Output.Trim();
    }

    private static ProcessRun Acquire(TemporaryFeed feed, string url) =>
        MSBuild($"\"{ProbeProject.Path}\" -t:AcquireZ3Package -nologo "
            + $"-p:Z3FeedDirectory=\"{feed.Directory}\" -p:Z3PackageUrl={url}");

    private static ProcessRun MSBuild(string arguments)
    {
        var info = new ProcessStartInfo(Muxer(), "msbuild " + arguments)
        {
            WorkingDirectory = Path.GetDirectoryName(ProbeProject.Path)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        // The probe sits outside the solution on purpose, so an inherited
        // MSBuild environment would point it at this run's own build state.
        foreach (var name in new[]
        {
            "MSBuildSDKsPath", "MSBuildExtensionsPath", "MSBuildLoadMicrosoftTargetsReadOnly",
        })
        {
            info.Environment.Remove(name);
        }

        // A reused MSBuild node outlives the command and inherits the redirected
        // pipes, so reading to the end of the output never returns.
        info.Environment["MSBUILDDISABLENODEREUSE"] = "1";

        using var process = Process.Start(info)
            ?? throw new InvalidOperationException("could not start MSBuild");

        // Both pipes are read at the same time. Reading one to the end first
        // stops for good as soon as the child writes past the other pipe's
        // buffer.
        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();
        Task.WaitAll(standardOutput, standardError);
        process.WaitForExit();

        return new ProcessRun(process.ExitCode, standardOutput.Result + standardError.Result);
    }

    private static string Muxer()
    {
        var recorded = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrEmpty(recorded) && File.Exists(recorded)) return recorded;

        var host = Environment.ProcessPath;
        if (host is not null
            && Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return host;
        }

        return "dotnet";
    }

    private static string Recorded(string key)
    {
        var value = typeof(Z3PackageAcquisitionTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == key)
            ?.Value;
        Assert.False(string.IsNullOrEmpty(value), $"the test project must record {key}");
        return value!;
    }

    /// <summary>
    /// A project that imports the acquisition and nothing else, so a test drives
    /// the real targets file without dragging the toolchain's build state in.
    /// </summary>
    private static class ProbeProject
    {
        public static string Path { get; } = Write();

        private static string Write()
        {
            var directory = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "trulic-z3-acquisition-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            var path = System.IO.Path.Combine(directory, "acquisition.proj");
            File.WriteAllText(path, $"""
                <Project>
                  <Import Project="{CentralPackagesProps}" />
                  <Import Project="{AcquisitionTargets}" />
                </Project>
                """);
            return path;
        }
    }

    private sealed class TemporaryFeed : IDisposable
    {
        public TemporaryFeed()
        {
            Directory = Path.Combine(
                Path.GetTempPath(), "trulic-z3-feed-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(Directory);
            PackagePath = Path.Combine(
                Directory, $"Microsoft.Z3.{CentrallyManagedZ3Version}.nupkg");
        }

        public string Directory { get; }

        public string PackagePath { get; }

        public void Plant(byte[] bytes) => File.WriteAllBytes(PackagePath, bytes);

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }

    private sealed record ProcessRun(int ExitCode, string Output);
}
