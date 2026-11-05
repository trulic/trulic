using System;
using System.IO;
using Trulic.Testing.Internal;
using Xunit;

namespace Trulic.Testing.Tests;

/// <summary>
/// <c>SourceFileLocator.Resolve</c> runs for every row, from
/// <c>VerificationNodes.Locate</c>, and its input is arbitrary text out of
/// another machine's manifest. An exception there takes discovery down for the
/// whole session, so the method must be total: it either finds a path that
/// exists, or hands back what the manifest recorded.
/// <para>
/// An invalid path must not reach the filesystem probe. The injected probe
/// distinguishes that boundary without contacting the host a UNC path names;
/// the real-file cases protect filename fallback across platform separators.
/// </para>
/// </summary>
public class SourceFileLocatorTests
{
    [Theory]
    [InlineData(@"\\server\share\bad:directory\Module.trulic")]
    [InlineData(@"C:\bad:directory\Module.trulic")]
    [InlineData(@"\\?\C:\bad:directory\Module.trulic")]
    [InlineData(@"\\?\UNC\server\share\bad:directory\Module.trulic")]
    [InlineData(@"\??\C:\bad:directory\Module.trulic")]
    [InlineData("//?/C:/bad:directory/Module.trulic")]
    [InlineData(@"\\?\Volume{local}\bad:directory\Module.trulic")]
    [InlineData("//?/Volume{local}/bad:directory/Module.trulic")]
    public void InvalidDirectoryColon_DoesNotReachTheProbe(string source)
    {
        if (!OperatingSystem.IsWindows()) return;
        var probes = new System.Collections.Generic.List<string>();
        Assert.Equal(source, SourceFileLocator.Resolve(source, string.Empty, path =>
        {
            probes.Add(path);
            return true;
        }));
        Assert.Empty(probes);
    }

    [Theory]
    [InlineData(@"C:\build\Module.trulic", false)]
    [InlineData(@"C:Module.trulic", false)]
    [InlineData(@"\\?\C:\build\Module.trulic", false)]
    [InlineData(@"\\?\UNC\server\share\Module.trulic", true)]
    [InlineData(@"\\.\C:\build\Module.trulic", false)]
    [InlineData(@"C:\build\Module.trulic:stream", false)]
    [InlineData(@"\\?\C:\build\Module.trulic:stream:$DATA", false)]
    [InlineData(@"\??\C:\build\Module.trulic:stream", false)]
    [InlineData("//?/C:/build/Module.trulic:stream", false)]
    [InlineData(@"\\?\Volume{local}\build\Module.trulic", false)]
    [InlineData("//?/Volume{local}/build/Module.trulic", false)]
    public void ValidWindowsPath_PreservesRecordedPathPriority(string source, bool remote)
    {
        if (!OperatingSystem.IsWindows()) return;
        var probes = new System.Collections.Generic.List<string>();
        var expected = remote ? Path.Combine(@"C:\fallback", "Module.trulic") : source;
        Assert.Equal(expected, SourceFileLocator.Resolve(source, @"C:\fallback", path =>
        {
            probes.Add(path);
            return true;
        }));
        Assert.Equal(new[] { expected }, probes);
    }

    public static TheoryData<string, bool, bool, bool> ProbePaths
    {
        get
        {
            var data = new TheoryData<string, bool, bool, bool>();
            foreach (var (prefix, remote) in new[]
            {
                ("relative/", false), (@"C:\local\", false), (@"\\server\share\", true),
                (@"\\?\C:\local\", false), (@"\\?\UNC\server\share\", true),
                (@"\??\C:\local\", false), (@"\??\UNC\server\share\", true),
                ("//?/C:/local/", false), ("//?/UNC/server/share/", true),
                (@"\\.\C:\local\", false), (@"\\?\Volume{local}\", false),
                ("//?/Volume{local}/", false),
            })
                foreach (var part in new[] { "ok", "\0", "<", ">", "\"", "|", "\u0001", "\u001f", "?", "*" })
                    foreach (var present in new[] { false, true })
                        data.Add(prefix + part + ".trulic", remote,
                            part == "\0" || OperatingSystem.IsWindows() && part != "ok", present);
            return data;
        }
    }

    [Theory]
    [MemberData(nameof(ProbePaths))]
    public void InvalidPathCharacters_DoNotReachTheFilesystemProbe(string source, bool remote, bool invalid, bool present)
    {
        var probes = new System.Collections.Generic.List<string>();
        var resolved = SourceFileLocator.Resolve(source, string.Empty, path =>
        {
            probes.Add(path);
            return present;
        });
        Assert.Equal(source, resolved);
        Assert.Equal(remote || invalid ? [] : new[] { source }, probes);
    }

    /// <summary>
    /// Recorded directory prefixes that no longer resolve on this machine, each
    /// carrying characters the old validation refused.
    /// <para>
    /// A RELATIVE prefix is the one that reaches <c>Path.Combine</c>: a rooted
    /// candidate is skipped before the probe, so a rooted NUL never exercises
    /// it. Both forms are here for that reason.
    /// </para>
    /// </summary>
    public static TheoryData<string> HostileDirectories => new()
    {
        "C:\\build<>\"|?*\\",
        "\\\\server\\share<>|\\",
        "build<>\"|?*/",
        "/build\0dir/",
        "build\0dir/",
        "a:b:c/",
        "build\u0001\u001f/",
    };

    /// <summary>
    /// The hostile characters sit in the directory the recorded path names,
    /// which no longer exists. The file name is clean and does exist beside the
    /// assembly, so a total <c>Resolve</c> still finds it â€” this is the
    /// assertion that would fail if a hostile character stopped the probe
    /// early, and it keeps the pins below from passing on a method that only
    /// ever returned its argument.
    /// </summary>
    [Theory]
    [MemberData(nameof(HostileDirectories))]
    public void A_Row_Recorded_Under_A_Hostile_Directory_Resolves_By_File_Name(string directory)
    {
        var fileName = "Located-" + Guid.NewGuid().ToString("N") + ".trulic";
        var beside = Path.Combine(AppContext.BaseDirectory, fileName);
        File.WriteAllText(beside, "module Located\n");
        try
        {
            var resolved = SourceFileLocator.Resolve(
                directory + fileName, AppContext.BaseDirectory);

            Assert.Equal(beside, resolved);
        }
        finally
        {
            File.Delete(beside);
        }
    }

    /// <summary>
    /// Nothing on this machine matches, so the recorded path comes back as it
    /// stands. A probed path that does not exist would be an invention.
    /// </summary>
    [Theory]
    [MemberData(nameof(HostileDirectories))]
    public void A_Hostile_Path_That_Resolves_Nowhere_Comes_Back_Unchanged(string directory)
    {
        var recorded = directory + "Missing-" + Guid.NewGuid().ToString("N") + ".trulic";

        Assert.Equal(recorded, SourceFileLocator.Resolve(recorded, AppContext.BaseDirectory));
    }

    /// <summary>
    /// The empty base directory is the case with no probe to make at all.
    /// </summary>
    [Theory]
    [MemberData(nameof(HostileDirectories))]
    public void A_Hostile_Path_With_No_Base_Directory_Comes_Back_Unchanged(string directory)
    {
        var recorded = directory + "Missing.trulic";

        Assert.Equal(recorded, SourceFileLocator.Resolve(recorded, string.Empty));
    }

    private static readonly string LocalBase = Path.Combine("local", "bin");

    /// <summary>
    /// Directory spellings that reach another machine on Windows. On Linux they
    /// are plain file names, so only the recorded probes below can show the
    /// remote lookup on every platform (#1315).
    /// </summary>
    public static TheoryData<string> RemoteDirectories => new()
    {
        @"\\server\share\",
        "//server/share/",
        @"\/server/share\",
        @"/\server\share/",
        @"\\?\UNC\server\share\",
        @"\\?\unc\server\share\",
        @"\\.\UNC\server\share\",
        "//?/UNC/server/share/",
        "//./unc/server/share/",
        @"\??\UNC\server\share\",
        @"\\?\GLOBALROOT\Device\Mup\server\share\",
        @"\\.\C:\..\UNC\server\share\",
        "//?/C:/../UNC/server/share/",
        @"\\.\Volume{0b5c1d2e-0000-0000-0000-100000000000}\..\UNC\server\share\",
        @"\\.\.\UNC\server\share\",
    };

    [Theory]
    [MemberData(nameof(RemoteDirectories))]
    public void A_Remote_Recorded_Path_Probes_Only_The_File_Name_Beside_The_Assembly(string directory)
    {
        var recorded = directory + "Rule.trulic";

        var (probes, resolved) = Record(recorded, LocalBase);

        Assert.Equal(new[] { Path.Combine(LocalBase, "Rule.trulic") }, probes);
        Assert.Equal(recorded, resolved);
    }

    [Theory]
    [MemberData(nameof(RemoteDirectories))]
    public void A_Remote_Base_Directory_Probes_Only_The_Recorded_Relative_Path(string directory)
    {
        var (probes, resolved) = Record("nested/Rule.trulic", directory + "bin");

        Assert.Equal(new[] { "nested/Rule.trulic" }, probes);
        Assert.Equal("nested/Rule.trulic", resolved);
    }

    /// <summary>
    /// Local spellings keep every probe in order: the recorded path, the
    /// recorded relative path beside the assembly, then the file name there.
    /// A rooted path skips the middle probe. The device rows name a drive or a
    /// volume, so they stay local.
    /// </summary>
    public static TheoryData<string, string[]> LocalPaths => new()
    {
        { "src/Rule.trulic", new[] { "src/Rule.trulic", Path.Combine(LocalBase, "src", "Rule.trulic"), Path.Combine(LocalBase, "Rule.trulic") } },
        { "/build/Rule.trulic", new[] { "/build/Rule.trulic", Path.Combine(LocalBase, "Rule.trulic") } },
        { @"\\?\C:\src\Rule.trulic", new[] { @"\\?\C:\src\Rule.trulic", Path.Combine(LocalBase, "Rule.trulic") } },
        { @"\\.\c:\src\Rule.trulic", new[] { @"\\.\c:\src\Rule.trulic", Path.Combine(LocalBase, "Rule.trulic") } },
        { "//?/C:/src/Rule.trulic", new[] { "//?/C:/src/Rule.trulic", Path.Combine(LocalBase, "Rule.trulic") } },
        { @"\??\C:\src\Rule.trulic", new[] { @"\??\C:\src\Rule.trulic", Path.Combine(LocalBase, "Rule.trulic") } },
        { @"\\?\Volume{0b5c1d2e-0000-0000-0000-100000000000}\src\Rule.trulic", new[] { @"\\?\Volume{0b5c1d2e-0000-0000-0000-100000000000}\src\Rule.trulic", Path.Combine(LocalBase, "Rule.trulic") } },
        { "src/../Rule.trulic", new[] { "src/../Rule.trulic", Path.Combine(LocalBase, "src", "..", "Rule.trulic"), Path.Combine(LocalBase, "Rule.trulic") } },
    };

    [Theory]
    [MemberData(nameof(LocalPaths))]
    public void A_Local_Recorded_Path_Keeps_Every_Probe_In_Order(string recorded, string[] expected)
    {
        var (probes, resolved) = Record(recorded, LocalBase);

        Assert.Equal(expected, probes);
        Assert.Equal(recorded, resolved);
    }

    /// <summary>
    /// Windows normalizes a parent segment in a <c>\\.\</c> path, so a local
    /// device base can climb into the UNC device. Only the recorded relative
    /// path and the file name beside the base are probed.
    /// </summary>
    [Fact]
    public void A_Parent_Segment_Under_A_Device_Base_Is_Not_Probed()
    {
        var root = @"\\.\C:\work";

        var (probes, _) = Record("../../UNC/server/share/Rule.trulic", root);

        Assert.Equal(new[] { "../../UNC/server/share/Rule.trulic", Path.Combine(root, "Rule.trulic") }, probes);
    }

    /// <summary>
    /// The recorded path wins when it exists, and the file name beside the
    /// assembly is the last resort.
    /// </summary>
    [Fact]
    public void The_First_Existing_Probe_Is_The_Answer()
    {
        var calls = new List<string>();

        Assert.Equal("src/Rule.trulic", SourceFileLocator.Resolve(
            "src/Rule.trulic", LocalBase, path => { calls.Add(path); return true; }));
        Assert.Equal(new[] { "src/Rule.trulic" }, calls);

        var beside = Path.Combine(LocalBase, "Rule.trulic");
        Assert.Equal(beside, SourceFileLocator.Resolve(
            @"\\server\share\Rule.trulic", LocalBase, path => path == beside));
    }

    private static (List<string> Probes, string Resolved) Record(string recorded, string baseDirectory)
    {
        var probes = new List<string>();
        var resolved = SourceFileLocator.Resolve(recorded, baseDirectory, path =>
        {
            probes.Add(path);
            return false;
        });
        return (probes, resolved);
    }
}
