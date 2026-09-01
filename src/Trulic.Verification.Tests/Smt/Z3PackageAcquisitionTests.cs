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
/// The acquisition of the Microsoft.Z3 package: <c>src/Z3Acquisition.targets</c>
/// fills a pinned local feed from the upstream release asset at restore time.
/// ADR-0031 says why the package does not come from nuget.org.
///
/// <para>A checksum gate nobody can make fail is the no-executable-counterpart
/// axis of <c>docs/testing/unfalsifiable-surface-taxonomy.md</c>, so the gate is
/// driven here against a package whose bytes are wrong, and against a package
/// whose bytes are right with the download made impossible.</para>
/// </summary>
public class Z3PackageAcquisitionTests : IClassFixture<Z3PackageAcquisitionTests.ProbeProject>
{
    private readonly ProbeProject _probe;

    public Z3PackageAcquisitionTests(ProbeProject probe) => _probe = probe;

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
    /// The mapping decides two things a source list alone does not: only the
    /// solver package may come off the local feed, and a restore that needs no
    /// solver never reads that feed — so the directory the acquisition makes is
    /// not a precondition of every other restore in the tree.
    /// </summary>
    [Fact]
    public void TheRootNuGetConfig_MapsOnlyTheSolverPackageToTheLocalFeed()
    {
        var mapped = XDocument.Load(RootNuGetConfig).Root!
            .Element("packageSourceMapping")!
            .Elements("packageSource")
            .Select(s => $"{(string?)s.Attribute("key")}="
                + string.Join(",", s.Elements("package")
                    .Select(p => (string?)p.Attribute("pattern"))))
            .ToArray();

        Assert.Equal(new[] { "z3-feed=Microsoft.Z3", "nuget.org=*" }, mapped);
    }

    /// <summary>
    /// The acquisition is imported by one project, so every other consumer
    /// depends on reaching it. A project that references the package and reaches
    /// no import site finds no feed to restore the pinned version from.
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

        Assert.True(
            unreached.Length == 0,
            "these reference Microsoft.Z3 and reach no import site: " + string.Join(", ", unreached));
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
    /// and one native library per pinned runtime identifier. The total and the
    /// per-identifier bounds are asserted rather than described, so the day
    /// either moves it fails. ADR-0002, ADR-0016 and ADR-0031 cite this test for
    /// them rather than carrying the numbers.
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

        var native = payload
            .Where(e => e.FullName.StartsWith("runtimes/", StringComparison.Ordinal))
            .Select(e => e.Length)
            .ToArray();

        Assert.Equal(159_286_784, native.Sum());
        Assert.Equal(18_313_728, native.Min());
        Assert.Equal(35_899_896, native.Max());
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
    /// Two acquisitions that share a staged path destroy each other: the loser's
    /// download deletes the path on failure, which takes the winner's file
    /// mid-write. Both then fail and the feed is left empty, so the staged name
    /// has to differ per invocation.
    /// </summary>
    [Fact]
    public void TheStagedPath_DiffersBetweenInvocations()
    {
        var first = Evaluate("Z3StagedPackagePath");
        var second = Evaluate("Z3StagedPackagePath");

        Assert.NotEqual(first, second);
        Assert.EndsWith(".download", first, StringComparison.Ordinal);
        Assert.Equal(
            Normalize(Evaluate("Z3FeedDirectory")),
            Normalize(Path.GetDirectoryName(first)!));
    }

    /// <summary>
    /// The pin is read with an item transform, which answers the empty string
    /// for a missing entry and for one carrying no version, and a joined pair
    /// for a duplicated one. Each builds a URL that cannot resolve, and that
    /// failure would arrive before the one central package management raises,
    /// hiding it.
    ///
    /// <para>The target driven here is <c>AcquireZ3Package</c>, not the one that
    /// resolves the pin, so the <c>DependsOnTargets</c> edge between them is
    /// asserted rather than assumed.</para>
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("""
        <ItemGroup>
          <PackageVersion Include="Microsoft.Z3" Version="" />
        </ItemGroup>
        """)]
    [InlineData("""
        <ItemGroup>
          <PackageVersion Include="Microsoft.Z3" Version="5.1.0" />
          <PackageVersion Include="Microsoft.Z3" Version="4.11.2" />
        </ItemGroup>
        """)]
    public void AVersionThatIsNotExactlyOne_StopsBeforeTheFetch(string packageVersions)
    {
        using var project = new TemporaryProject($"""
            <Project>
              {packageVersions}
              <Import Project="{AcquisitionTargets}" />
            </Project>
            """);

        var run = MSBuild($"\"{project.Path}\" -t:AcquireZ3Package -nologo");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("exactly one PackageVersion", run.Output, StringComparison.Ordinal);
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

    private string AcquiredPackage()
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
    private string Evaluate(string property)
    {
        var run = MSBuild(
            $"\"{_probe.Path}\" -getProperty:{property} -t:ResolveZ3PackagePin -nologo");
        Assert.Equal(0, run.ExitCode);
        return run.Output.Trim();
    }

    private ProcessRun Acquire(TemporaryFeed feed, string url) =>
        MSBuild($"\"{_probe.Path}\" -t:AcquireZ3Package -nologo "
            + $"-p:Z3FeedDirectory=\"{feed.Directory}\" -p:Z3PackageUrl={url}");

    private ProcessRun MSBuild(string arguments)
    {
        var info = new ProcessStartInfo(Muxer(), "msbuild " + arguments)
        {
            WorkingDirectory = Path.GetDirectoryName(_probe.Path)!,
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
    /// One per class, and it removes its directory when the class is done.
    /// </summary>
    public sealed class ProbeProject : IDisposable
    {
        private readonly string _directory;

        public ProbeProject()
        {
            _directory = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "trulic-z3-acquisition-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            Path = System.IO.Path.Combine(_directory, "acquisition.proj");
            File.WriteAllText(Path, $"""
                <Project>
                  <Import Project="{CentralPackagesProps}" />
                  <Import Project="{AcquisitionTargets}" />
                </Project>
                """);
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(_directory, recursive: true);
    }

    /// <summary>
    /// A one-off project written for a single test, where <c>ProbeProject</c>
    /// is the shared one every other test evaluates against.
    /// </summary>
    private sealed class TemporaryProject : IDisposable
    {
        private readonly string _directory;

        public TemporaryProject(string content)
        {
            _directory = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "trulic-z3-project-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(_directory);
            Path = System.IO.Path.Combine(_directory, "acquisition.proj");
            File.WriteAllText(Path, content);
        }

        public string Path { get; }

        public void Dispose() => System.IO.Directory.Delete(_directory, recursive: true);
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
